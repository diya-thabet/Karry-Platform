using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The work orders' inputs as the domain reads them.</summary>
public static class WorkInputs
{
    public static WorkReport ToReport(this WorkReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new WorkReport
        {
            DoneTasks = input.DoneTasks ?? [],
            Labour = [.. (input.Labour ?? []).Select(l => new LabourLine(l.Mechanic ?? "", l.Hours ?? 0))],
            Parts = [.. (input.Parts ?? []).Select(p => new PartLine(p.Name ?? "", p.Quantity ?? 0))],
        };
    }

    public static WorkCosts ToCosts(this WorkCostsInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new WorkCosts
        {
            Currency = input.Currency ?? "",
            LabourRate = input.LabourRate,
            PartsCost = input.PartsCost ?? 0m,
            ExternalCost = input.ExternalCost ?? 0m,
        };
    }
}

public sealed partial class WorkOrderOperations
{
    /// <summary>
    /// Verifying a replacement also takes the old part off the machine and puts the new one on, at the time the work was done
    /// (US-P4-MNT-09 AC2). It is staged here and saved with the verification, so the machine and the work order never disagree.
    /// </summary>
    private async Task<Error?> ReplacementRefusalAsync(WorkOrderId id, WorkStepInput input, CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (order is not { Status: WorkOrderStatus.Completed, Replacement: { } part } || access.Refused(order, "verify") is not null)
        {
            return null;
        }

        var staged = await installations.StageReplacementAsync(part, order.CompletedAt ?? order.ChangedAt, input.Replacement, cancellationToken).ConfigureAwait(false);
        return staged.IsSuccess ? null : staged.Error;
    }
}
