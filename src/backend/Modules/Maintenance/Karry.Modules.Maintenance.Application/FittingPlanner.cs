using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>From what was asked to a fitting that can be recorded on this machine, or why it cannot be (US-P4-MNT-02).</summary>
public sealed class FittingPlanner(IInstallationStore store, IComponentStore catalog, MachineRegistry registry, TimeProvider clock)
{
    public static readonly Error Disposed = Error.Conflict("maintenance.machine_disposed", "Nothing is fitted on a retired machine.");

    public static readonly Error PartUnknown = Error.Validation("maintenance.part_unknown", "Choose a part of the catalogue that is in use.");

    public static readonly Error PartNotForMachine = Error.Validation("maintenance.part_not_for_machine", "This part does not go on this type of machine.");

    public static readonly Error PositionTaken = Error.Conflict("maintenance.position_taken", "A part is already fitted there; remove it first.");

    public Task<Result<NewInstallation>> PlanAsync(AssetSummary machine, InstallInput input, CancellationToken cancellationToken) =>
        PlanAsync(machine, input, null, cancellationToken);

    /// <summary>As above, the position being free once the part <paramref name="leaving"/> is off it (a replacement takes one off and puts one on).</summary>
    public async Task<Result<NewInstallation>> PlanAsync(AssetSummary machine, InstallInput input, InstallationId? leaving, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(input);
        var type = await TypeForAsync(machine, input, leaving, cancellationToken).ConfigureAwait(false);
        if (!type.IsSuccess)
        {
            return type.Error;
        }

        var lives = RatedAt(type.Value.Sheet, input);
        if (!lives.IsSuccess)
        {
            return lives.Error;
        }

        var readings = await ReadingsForAsync(machine, input, lives.Value, cancellationToken).ConfigureAwait(false);
        if (!readings.IsSuccess)
        {
            return readings.Error;
        }

        var part = Described(input, readings.Value, lives.Value) with
        {
            AssetId = machine.AssetId,
            ComponentTypeId = type.Value.Id.Value,
            PartName = type.Value.Sheet.Name,
        };
        return new NewInstallation(part, Paid(input));
    }

    /// <summary>The catalogue's part, in use, made for this machine, on a free position.</summary>
    private async Task<Result<ComponentType>> TypeForAsync(AssetSummary machine, InstallInput input, InstallationId? leaving, CancellationToken cancellationToken)
    {
        if (machine.Disposed)
        {
            return Disposed;
        }

        var type = await catalog.FindAsync(new ComponentTypeId(input.ComponentTypeId ?? Guid.Empty), cancellationToken).ConfigureAwait(false);
        if (type is not { Status: ComponentStatus.Active })
        {
            return PartUnknown;
        }

        if (!type.Sheet.AssetTypes.Contains(machine.Type))
        {
            return PartNotForMachine;
        }

        return await OccupiedAsync(machine.AssetId, input, leaving, cancellationToken).ConfigureAwait(false) ? PositionTaken : type;
    }

    private async Task<bool> OccupiedAsync(Guid assetId, InstallInput input, InstallationId? leaving, CancellationToken cancellationToken)
    {
        var position = Installation.KeyOf(input.Position ?? "");
        var fitted = await store.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false);
        return fitted.Any(other => other.RemovedAt is null && other.Id != leaving && other.PositionKey == position);
    }

    /// <summary>The fitting's own rated lives, checked like a catalogue entry's; the catalogue's when it gives none.</summary>
    private static Result<IReadOnlyList<RatedLife>> RatedAt(ComponentSheet sheet, InstallInput input) =>
        input.RatedLives is { Count: > 0 } own ? ComponentRules.Lives(own) : Result.Success<IReadOnlyList<RatedLife>>(sheet.Lives);

    private async Task<Result<IReadOnlyList<MeterReading>>> ReadingsForAsync(
        AssetSummary machine, InstallInput input, IReadOnlyList<RatedLife> lives, CancellationToken cancellationToken)
    {
        var readings = await registry.ReadingsAsync(machine.AssetId, input.Readings, cancellationToken).ConfigureAwait(false);
        if (!readings.IsSuccess)
        {
            return readings.Error;
        }

        return await registry.UnreadAsync(machine.AssetId, lives, readings.Value, cancellationToken).ConfigureAwait(false) ? AchievedLife.ReadingMissing : readings;
    }

    /// <summary>The fitting's own words; the machine and the catalogue's part are added by the caller.</summary>
    private FittedPart Described(InstallInput input, IReadOnlyList<MeterReading> readings, IReadOnlyList<RatedLife> lives) => new()
    {
        AssetId = Guid.Empty,
        ComponentTypeId = Guid.Empty,
        PartName = "",
        Position = input.Position?.Trim() ?? "",
        SerialNumber = string.IsNullOrWhiteSpace(input.SerialNumber) ? null : input.SerialNumber.Trim(),
        InstalledAt = input.InstalledAt ?? clock.GetUtcNow(),
        Readings = readings,
        RatedLives = lives,
        Estimated = input.Estimated,
    };

    // A missing amount becomes one the domain refuses, so a half-given cost is never saved as none.
    private static PartCost? Paid(InstallInput input) =>
        input.CostAmount is null && input.CostCurrency is null ? null : new PartCost(input.CostAmount ?? -1, input.CostCurrency?.Trim().ToUpperInvariant() ?? "");
}
