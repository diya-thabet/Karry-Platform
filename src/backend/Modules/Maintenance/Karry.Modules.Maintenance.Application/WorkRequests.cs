using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A request made good: the machine on the caller's sites and in service, the part to replace fitted on it.</summary>
public sealed class WorkRequests(IAssetDirectory machines, IInstallationStore installations, WorkOrderAccess access)
{
    public static readonly Error PartUnknown =
        Error.Validation("maintenance.workorder_part_unknown", "The part to replace is not fitted on this machine.");

    public static readonly Error TypeInvalid = Error.Validation(
        "maintenance.workorder_type_invalid", "The type is preventive, corrective, inspection or replacement; the priority low, normal, high or urgent.");

    public async Task<Result<WorkRequest>> ReadAsync(RequestWorkInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Kinds(input) is not { } kinds)
        {
            return TypeInvalid;
        }

        var machine = await access.MachineAsync(machines, input.AssetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var replacement = await ReplacementAsync(input, machine.Value.AssetId, cancellationToken).ConfigureAwait(false);
        return replacement.IsSuccess ? Made(input, kinds, (machine.Value, replacement.Value)) : replacement.Error;
    }

    /// <summary>Why no work may start on the machine now, or null when it may.</summary>
    public async Task<Error?> MachineRefusalAsync(Guid assetId, CancellationToken cancellationToken) =>
        await machines.FindAsync(assetId, cancellationToken).ConfigureAwait(false) is { Disposed: true } ? WorkOrderOperations.MachineRetired : null;

    private static (WorkOrderType Type, WorkOrderPriority Priority)? Kinds(RequestWorkInput input) =>
        Enum.TryParse<WorkOrderType>(input.Type, ignoreCase: true, out var type) && Enum.IsDefined(type)
        && Enum.TryParse<WorkOrderPriority>(input.Priority ?? "normal", ignoreCase: true, out var priority) && Enum.IsDefined(priority)
            ? (type, priority)
            : null;

    private WorkRequest Made(RequestWorkInput input, (WorkOrderType Type, WorkOrderPriority Priority) kinds, (AssetSummary Machine, PartToReplace? Part) where) => new()
    {
        AssetId = where.Machine.AssetId,
        AssetCode = where.Machine.Code,
        SiteId = access.SiteOf(where.Machine)!.Value,
        Type = kinds.Type,
        Priority = kinds.Priority,
        Description = input.Description?.Trim() ?? "",
        DowntimeRequired = input.DowntimeRequired,
        Tasks = [.. (input.Tasks ?? []).Select(t => t.Trim())],
        Replacement = where.Part,
    };

    private async Task<Result<PartToReplace?>> ReplacementAsync(RequestWorkInput input, Guid assetId, CancellationToken cancellationToken)
    {
        if (input.ReplacesInstallationId is not { } id)
        {
            return Result.Success<PartToReplace?>(null);
        }

        var fitted = await installations.FindAsync(new InstallationId(id), cancellationToken).ConfigureAwait(false);
        return fitted is { RemovedAt: null } && fitted.AssetId == assetId
            ? Result.Success<PartToReplace?>(new PartToReplace(id, input.ComponentTypeId))
            : PartUnknown;
    }
}
