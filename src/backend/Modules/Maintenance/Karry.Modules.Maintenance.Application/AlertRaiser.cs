using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A fitted part looked at for an alert: where it is, its catalogue entry, what it has left.</summary>
public sealed record Looked(Installation Installation, AssetSummary Machine, RemainingLife Life);

/// <summary>
/// Raises the alerts that are due in the current company (MNT-12 AC1): no signed-in person is involved, so no site is
/// filtered here; who may see an alert is decided when it is read.
/// </summary>
public sealed class AlertRaiser(
    IInstallationStore installations, IAlertStore alerts, IComponentStore catalog, IAssetDirectory machines, LifeForecaster forecaster,
    ITenantContext tenant, TimeProvider clock)
{
    /// <summary>The name the ledger gives an alert nobody asked for.</summary>
    public const string Actor = "karry";

    /// <summary>Looks at one machine's parts, or every machine's; how many alerts were raised.</summary>
    public async Task<int> RunAsync(Guid? assetId, CancellationToken cancellationToken)
    {
        var fitted = await installations.FittedAsync(assetId, cancellationToken).ConfigureAwait(false);
        var alerted = await alerts.AlertedAsync([.. fitted.Select(i => i.Id.Value)], cancellationToken).ConfigureAwait(false);
        var waiting = fitted.Where(i => !alerted.Contains(i.Id.Value)).ToList();
        if (waiting.Count == 0)
        {
            return 0;
        }

        var buffer = (await alerts.SettingsAsync(cancellationToken).ConfigureAwait(false))?.BufferDays ?? Procurement.DefaultBufferDays;
        var types = (await catalog.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false)).ToDictionary(t => t.Id.Value, t => t.Sheet);
        var raised = 0;
        foreach (var looked in await LookAsync(waiting, cancellationToken).ConfigureAwait(false))
        {
            if (Due(looked, types[looked.Installation.Part.ComponentTypeId], buffer) is { } figures)
            {
                var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
                var alert = ProcurementAlert.Raise(new Doer(clock, Actor), company, (looked.Installation.Id.Value, figures));

                // The unique index on the fitted part settles a run and a fitting arriving at once.
                raised += await alerts.TrySaveAsync(alert, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
        }

        return raised;
    }

    /// <summary>Tells the managers of the alerts whose order date has passed; how many, each once.</summary>
    public async Task<int> EscalateAsync(CancellationToken cancellationToken)
    {
        var waiting = await alerts.UnescalatedAsync(cancellationToken).ConfigureAwait(false);
        var escalated = 0;
        foreach (var alert in waiting.Where(a => a.Escalate(new Doer(clock, Actor))))
        {
            escalated += await alerts.TrySaveAsync(alert, cancellationToken).ConfigureAwait(false) ? 1 : 0;
        }

        return escalated;
    }

    /// <summary>The remaining life of each waiting part, machine by machine; a retired machine needs no new part.</summary>
    private async Task<IReadOnlyList<Looked>> LookAsync(IReadOnlyList<Installation> waiting, CancellationToken cancellationToken)
    {
        var ids = waiting.Select(i => i.AssetId).Distinct().ToList();
        var found = await machines.FindManyAsync(ids, cancellationToken).ConfigureAwait(false);
        var looked = new List<Looked>();
        foreach (var machine in found.Where(m => !m.Disposed))
        {
            var parts = new MachineParts(machine.SiteAt(clock.GetUtcNow()), Priceable: false, [.. waiting.Where(i => i.AssetId == machine.AssetId)]);
            var lives = await forecaster.OfAsync(machine.AssetId, parts, cancellationToken).ConfigureAwait(false);
            looked.AddRange(parts.Installations.Select(i => new Looked(i, machine, lives[i.Id])));
        }

        return looked;
    }

    /// <summary>The figures of the alert, when this part is due.</summary>
    private AlertFigures? Due(Looked looked, ComponentSheet sheet, int buffer)
    {
        if (looked.Life.Limiting is not { Days: { } days } limiting)
        {
            return null;
        }

        var supply = new Supply { DaysLeft = days, LeadTimeDays = sheet.LeadTimeDays ?? 0, BufferDays = buffer };
        var now = clock.GetUtcNow();
        return supply.Due && looked.Machine.SiteAt(now) is { } site
            ? Figures(looked, sheet, supply) with
            {
                SiteId = site,
                Unit = limiting.Input.Unit,
                Estimated = limiting.Input.Estimated,
                OrderBy = supply.OrderBy(DateOnly.FromDateTime(now.UtcDateTime)),
            }
            : null;
    }

    /// <summary>What the part and its catalogue entry say; the site, the rating and the date are the caller's.</summary>
    private static AlertFigures Figures(Looked looked, ComponentSheet sheet, Supply supply) => new()
    {
        AssetId = looked.Machine.AssetId,
        AssetCode = looked.Machine.Code,
        SiteId = Guid.Empty,
        PartName = looked.Installation.Part.PartName,
        Position = looked.Installation.Part.Position,
        DaysLeft = supply.DaysLeft,
        Unit = "",
        Estimated = false,
        LeadTimeDays = sheet.LeadTimeDays,
        BufferDays = supply.BufferDays,
        OrderBy = default,
        Supplier = sheet.Supplier,
        PartNumbers = [.. (sheet.PartNumbers ?? []).Select(n => n.Number)],
        Formula = RemainingLife.Formula,
    };
}

/// <summary>What one run over every company did.</summary>
public sealed record AlertRun(int Raised, int Failed);

/// <summary>The nightly look at every company whose plan has maintenance, one unit of work each.</summary>
public sealed partial class RaiseProcurementAlerts(IServiceScopeFactory scopes, ILogger<RaiseProcurementAlerts> logger)
{
    public async Task<AlertRun> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var (raised, failed) = (0, 0);
        foreach (var tenant in tenants)
        {
            try
            {
                raised += await OfAsync(tenant, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogFailed(logger, ex, tenant.Value);
            }
        }

        return new AlertRun(raised, failed);
    }

    private async Task<int> OfAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var plan = await scope.ServiceProvider.GetRequiredService<IEntitlementResolver>().ResolveAsync(tenant, cancellationToken).ConfigureAwait(false);
        if (!plan.Features.Contains(Features.Maintenance))
        {
            return 0;
        }

        var raiser = scope.ServiceProvider.GetRequiredService<AlertRaiser>();
        var raised = await raiser.RunAsync(null, cancellationToken).ConfigureAwait(false);
        await raiser.EscalateAsync(cancellationToken).ConfigureAwait(false);
        return raised;
    }

    [LoggerMessage(EventId = 7601, Level = LogLevel.Error, Message = "Raising the procurement alerts of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
