using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Persistence port of procurement alerts and the company's maintenance settings (RLS).</summary>
public interface IAlertStore
{
    Task<ProcurementAlert?> FindAsync(ProcurementAlertId id, CancellationToken cancellationToken);

    /// <summary>The alert of a fitted part, tracked: it is saved with the next save of the unit of work.</summary>
    Task<ProcurementAlert?> OfInstallationAsync(Guid installationId, CancellationToken cancellationToken);

    /// <summary>The fitted parts that already have their alert, finished ones included.</summary>
    Task<IReadOnlySet<Guid>> AlertedAsync(IReadOnlyCollection<Guid> installationIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProcurementAlert>> ListAsync(bool includeFinished, CancellationToken cancellationToken);

    /// <summary>The alerts still waiting for an order and never escalated, tracked.</summary>
    Task<IReadOnlyList<ProcurementAlert>> UnescalatedAsync(CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the part has its alert already or it changed meanwhile.</summary>
    Task<bool> TrySaveAsync(ProcurementAlert alert, CancellationToken cancellationToken);

    /// <summary>The company's settings, tracked; null before their first change.</summary>
    Task<MaintenanceSettings?> SettingsAsync(CancellationToken cancellationToken);

    Task<bool> TrySaveAsync(MaintenanceSettings settings, CancellationToken cancellationToken);
}

/// <summary>A step asked on an alert: <c>acknowledge</c>, <c>order</c>, <c>receive</c>, <c>close</c> or <c>dismiss</c>.</summary>
public sealed record AlertActionInput(string? Action, string? Reference, string? Reason);

public sealed record AlertStockInput(bool InStock);

public sealed record MaintenanceSettingsInput(int? BufferDays);

/// <summary>US-P4-MNT-12: the company's alerts, site by site, each step in its ledger.</summary>
public sealed class AlertOperations(IAlertStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.alert_not_found", "No such alert on your sites.");

    private Doer Me => new(clock, caller.Subject);

    /// <summary>The alerts of the caller's sites, the most urgent first.</summary>
    public async Task<IReadOnlyList<ProcurementAlert>> ListAsync(bool includeFinished, CancellationToken cancellationToken)
    {
        var seen = caller.Current.ScopeOf(MaintenancePermissions.AlertsRead);
        var all = await store.ListAsync(includeFinished, cancellationToken).ConfigureAwait(false);
        return [.. all.Where(a => seen.CoversSite(a.SiteId)).OrderBy(a => a.Figures.OrderBy).ThenBy(a => a.RaisedAt)];
    }

    public Task<Result<ProcurementAlert>> ActAsync(ProcurementAlertId id, AlertActionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var step = new AlertStep(input.Action?.Trim().ToLowerInvariant() ?? "", input.Reference, input.Reason);
        return ChangeAsync(id, alert => alert.Take(Me, step), cancellationToken);
    }

    public Task<Result<ProcurementAlert>> StockAsync(ProcurementAlertId id, AlertStockInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeAsync(id, alert => alert.Stock(Me, input.InStock), cancellationToken);
    }

    public async Task<int> BufferDaysAsync(CancellationToken cancellationToken) =>
        (await store.SettingsAsync(cancellationToken).ConfigureAwait(false))?.BufferDays ?? Procurement.DefaultBufferDays;

    public async Task<Result<int>> SaveSettingsAsync(MaintenanceSettingsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var settings = await store.SettingsAsync(cancellationToken).ConfigureAwait(false) ?? new MaintenanceSettings(company);
        var changed = settings.Buffer(clock, input.BufferDays ?? -1, caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        var saved = !changed.Value || await store.TrySaveAsync(settings, cancellationToken).ConfigureAwait(false);
        return saved ? settings.BufferDays : ProcurementAlert.StepRefused;
    }

    private async Task<Result<ProcurementAlert>> ChangeAsync(
        ProcurementAlertId id, Func<ProcurementAlert, Result<bool>> change, CancellationToken cancellationToken)
    {
        var alert = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (alert is null || !caller.Current.ScopeOf(MaintenancePermissions.AlertsRead).CoversSite(alert.SiteId))
        {
            return NotFound;
        }

        if (!caller.Current.ScopeOf(MaintenancePermissions.AlertsManage).CoversSite(alert.SiteId))
        {
            return MachineRegistry.SiteForbidden;
        }

        var changed = change(alert);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        var saved = !changed.Value || await store.TrySaveAsync(alert, cancellationToken).ConfigureAwait(false);
        return saved ? alert : ProcurementAlert.StepRefused;
    }
}
