using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the person who verifies a replacement tells about it: the meters, the wear, the new part's serial number and why the old one came off.</summary>
public sealed record ReplacementInput
{
    public IReadOnlyList<MeterReadingInput>? Readings { get; init; }

    public string? SerialNumber { get; init; }

    public decimal? WearMm { get; init; }

    /// <summary><c>worn</c> (the default), <c>failure</c> or <c>preventive</c>.</summary>
    public string? Reason { get; init; }
}

/// <summary>The part taken off and the part put on, the same position, at the time the work was done.</summary>
public sealed partial class InstallationOperations
{
    private const string DefaultReason = "worn";

    /// <summary>
    /// Takes the old part off and puts the new one on, for a verified replacement (US-P4-MNT-09 AC2), without saving: the caller saves
    /// them with the work order, so either all of it happens or none. False when the old part was already taken off by hand, so there
    /// is nothing to apply; the work order is verified all the same.
    /// </summary>
    public async Task<Result<bool>> StageReplacementAsync(PartToReplace part, DateTimeOffset at, ReplacementInput? input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (await store.FindAsync(new InstallationId(part.InstallationId), cancellationToken).ConfigureAwait(false) is not { RemovedAt: null } old)
        {
            return false;
        }

        var machine = await registry.SeenAsync(old.AssetId, cancellationToken).ConfigureAwait(false);
        var readings = machine.IsSuccess ? await registry.ReadingsAsync(old.AssetId, input?.Readings, cancellationToken).ConfigureAwait(false) : machine.Error;
        if (!readings.IsSuccess)
        {
            return readings.Error;
        }

        var facts = new RemovalFacts { RemovedAt = at, Reason = input?.Reason?.Trim().ToLowerInvariant() ?? DefaultReason, WearMm = input?.WearMm, Readings = readings.Value };
        var removed = await TakeOffAsync(old, facts, cancellationToken).ConfigureAwait(false);
        if (!removed.IsSuccess || part.ComponentTypeId is not { } type)
        {
            return removed;
        }

        var fitting = new InstallInput { ComponentTypeId = type, Position = old.Part.Position, SerialNumber = input?.SerialNumber, InstalledAt = at, Readings = input?.Readings };
        return await PutOnAsync(machine.Value, fitting, old.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<bool>> TakeOffAsync(Installation old, RemovalFacts facts, CancellationToken cancellationToken)
    {
        var changes = await registry.ChangesAsync(old.Part.Readings, cancellationToken).ConfigureAwait(false);
        var removed = old.Remove(clock, facts, changes, caller.Subject);
        if (!removed.IsSuccess)
        {
            return removed.Error;
        }

        (await alerts.OfInstallationAsync(old.Id.Value, cancellationToken).ConfigureAwait(false))?.PartRemoved(new Doer(clock, caller.Subject));
        store.Stage(old);
        return true;
    }

    private async Task<Result<bool>> PutOnAsync(AssetSummary machine, InstallInput fitting, InstallationId leaving, CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(machine, fitting, leaving, cancellationToken).ConfigureAwait(false);
        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var fitted = planned.IsSuccess ? Installation.Fit(clock, company, planned.Value, caller.Subject) : planned.Error;
        if (!fitted.IsSuccess)
        {
            return fitted.Error;
        }

        store.Stage(fitted.Value);
        return true;
    }
}
