using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A meter reading as given.</summary>
public sealed record MeterReadingInput(Guid? MeterId, decimal? Value);

/// <summary>A part put on a machine, as given (US-P4-MNT-02 AC1). Without a time it is now; without lives, the catalogue's.</summary>
public sealed record InstallInput
{
    public Guid? ComponentTypeId { get; init; }

    public string? Position { get; init; }

    public string? SerialNumber { get; init; }

    public DateTimeOffset? InstalledAt { get; init; }

    public IReadOnlyList<MeterReadingInput>? Readings { get; init; }

    public IReadOnlyList<LifeInput>? RatedLives { get; init; }

    [Sensitive(MaintenancePermissions.CostField)]
    public decimal? CostAmount { get; init; }

    [Sensitive(MaintenancePermissions.CostField)]
    public string? CostCurrency { get; init; }

    public bool Estimated { get; init; }
}

/// <summary>A part taken off, as given (US-P4-MNT-02 AC2).</summary>
public sealed record RemoveInput
{
    public DateTimeOffset? RemovedAt { get; init; }

    public string? Reason { get; init; }

    public decimal? WearMm { get; init; }

    public IReadOnlyList<MeterReadingInput>? Readings { get; init; }
}

/// <summary>Persistence port of fitted parts (the caller's unit of work, RLS).</summary>
public interface IInstallationStore
{
    Task<Installation?> FindAsync(InstallationId id, CancellationToken cancellationToken);

    /// <summary>A machine's parts, removed ones included.</summary>
    Task<IReadOnlyList<Installation>> OfAssetAsync(Guid assetId, CancellationToken cancellationToken);

    /// <summary>The parts still on a machine: of one machine, or of every machine.</summary>
    Task<IReadOnlyList<Installation>> FittedAsync(Guid? assetId, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the position was taken or the record changed meanwhile.</summary>
    Task<bool> TrySaveAsync(Installation installation, CancellationToken cancellationToken);

    /// <summary>Has the unit of work keep a new or changed part without saving it: the caller's own save commits it with the rest.</summary>
    void Stage(Installation installation);
}

/// <summary>A fitted part and the machine it is on.</summary>
public sealed record PartOnMachine(Installation Installation, Guid? SiteId);

/// <summary>The parts fitted on a machine, newest first, its site, and whether the caller may enter costs there.</summary>
public sealed record MachineParts(Guid? SiteId, bool Priceable, IReadOnlyList<Installation> Installations);

/// <summary>US-P4-MNT-02: the parts on each machine, each change in the company's ledger.</summary>
public sealed partial class InstallationOperations(
    IInstallationStore store, FittingPlanner planner, MachineRegistry registry, ICallerAccess caller, ITenantContext tenant, TimeProvider clock, IAlertStore alerts)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.installation_not_found", "No such fitted part on your sites.");

    public async Task<Result<MachineParts>> ListAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var machine = await registry.SeenAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var parts = await store.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false);
        var site = registry.SiteOf(machine.Value);
        return new MachineParts(site, registry.MayPrice(site), [.. parts.OrderByDescending(p => p.Part.InstalledAt)]);
    }

    public async Task<Result<PartOnMachine>> InstallAsync(Guid assetId, InstallInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var machine = await registry.ManagedAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var part = await planner.PlanAsync(machine.Value, input, cancellationToken).ConfigureAwait(false);
        if (!part.IsSuccess)
        {
            return part.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var fitted = Installation.Fit(clock, company, part.Value, caller.Subject);
        if (!fitted.IsSuccess)
        {
            return fitted.Error;
        }

        // The unique index on occupied positions settles two fittings arriving at once.
        return await store.TrySaveAsync(fitted.Value, cancellationToken).ConfigureAwait(false)
            ? new PartOnMachine(fitted.Value, registry.SiteOf(machine.Value))
            : FittingPlanner.PositionTaken;
    }

    public async Task<Result<PartOnMachine>> RemoveAsync(InstallationId id, RemoveInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found;
        }

        var installation = found.Value.Installation;
        var readings = await registry.ReadingsAsync(installation.AssetId, input.Readings, cancellationToken).ConfigureAwait(false);
        if (!readings.IsSuccess)
        {
            return readings.Error;
        }

        var facts = Facts(input, readings.Value);
        var changes = await registry.ChangesAsync(installation.Part.Readings, cancellationToken).ConfigureAwait(false);
        var removed = installation.Remove(clock, facts, changes, caller.Subject);
        if (!removed.IsSuccess)
        {
            return removed.Error;
        }

        // The order of its replacement ends with it, in the same unit of work.
        (await alerts.OfInstallationAsync(installation.Id.Value, cancellationToken).ConfigureAwait(false))?.PartRemoved(new Doer(clock, caller.Subject));
        return await store.TrySaveAsync(installation, cancellationToken).ConfigureAwait(false) ? found : Installation.AlreadyRemoved;
    }

    /// <summary>A fitted part the caller may change; a machine out of sight hides its parts too.</summary>
    private async Task<Result<PartOnMachine>> ManagedAsync(InstallationId id, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } installation)
        {
            return NotFound;
        }

        var machine = await registry.ManagedAsync(installation.AssetId, cancellationToken).ConfigureAwait(false);
        if (machine.IsSuccess)
        {
            return new PartOnMachine(installation, registry.SiteOf(machine.Value));
        }

        return machine.Error.Code == MachineRegistry.NotFound.Code ? NotFound : machine.Error;
    }

    /// <summary>The removal as the domain reads it; without a time it is now.</summary>
    private RemovalFacts Facts(RemoveInput input, IReadOnlyList<MeterReading> readings) => new()
    {
        RemovedAt = input.RemovedAt ?? clock.GetUtcNow(),
        Reason = input.Reason?.Trim().ToLowerInvariant() ?? "",
        WearMm = input.WearMm,
        Readings = readings,
    };
}
