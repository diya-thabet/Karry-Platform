using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

public sealed record DueWindowInput(int? Days, int? SharePercent);

/// <summary>When a preventive task counts as due soon, as the company set it (US-P4-MNT-07 AC2).</summary>
public sealed class PlanWindows(IAlertStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public async Task<DueWindow> CurrentAsync(CancellationToken cancellationToken) =>
        (await store.SettingsAsync(cancellationToken).ConfigureAwait(false))?.Window ?? DueWindow.Default;

    public async Task<Result<DueWindow>> SaveAsync(DueWindowInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var settings = await store.SettingsAsync(cancellationToken).ConfigureAwait(false) ?? new MaintenanceSettings(company);
        var changed = settings.SetWindow(clock, new DueWindow(input.Days ?? -1, input.SharePercent ?? -1), caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        var saved = !changed.Value || await store.TrySaveAsync(settings, cancellationToken).ConfigureAwait(false);
        return saved ? settings.Window : ProcurementAlert.StepRefused;
    }
}
