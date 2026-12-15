using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Monetary;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>
/// What a work order cost (US-P4-MNT-10 AC1): labour is the hours worked times the hourly rate; the parts and the external
/// services are amounts, until Phase 5 has a stock and purchase orders.
/// </summary>
public sealed record WorkCosts
{
    public required string Currency { get; init; }

    /// <summary>Per hour of labour; none means the labour is not priced.</summary>
    public decimal? LabourRate { get; init; }

    public required decimal PartsCost { get; init; }

    public required decimal ExternalCost { get; init; }
}

[EventType("maintenance.workorder_costed.v1")]
[AuditSubject("work_order", nameof(WorkOrderId), Site = nameof(SiteId))]
public sealed record WorkOrderCosted(Guid WorkOrderId, Guid SiteId, string Currency, string? Actor) : DomainEvent;

public sealed partial class WorkOrder
{
    private const decimal MaxAmount = 1_000_000_000m;

    public static readonly Error CostsInvalid = Error.Validation(
        "maintenance.workorder_costs_invalid", "Amounts are 0 or more, with at most three decimals, in a currency Karry knows.");

    public WorkCosts? Costs { get; private set; }

    /// <summary>Hours worked, all mechanics together.</summary>
    public decimal LabourHours => Labour.Sum(l => l.Hours);

    /// <summary>Hours times the rate; null while the labour is not priced.</summary>
    public decimal? LabourCost => Costs?.LabourRate is { } rate ? decimal.Round(LabourHours * rate, 3, MidpointRounding.AwayFromZero) : null;

    /// <summary>Labour, parts and external services together; null until costs are entered.</summary>
    public decimal? TotalCost => Costs is { } costs ? (LabourCost ?? 0m) + costs.PartsCost + costs.ExternalCost : null;

    /// <summary>Sets the costs, as often as needed, from the start of the work to the verification; false when nothing changes.</summary>
    public Result<bool> Cost(Doer by, WorkCosts costs)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(costs);
        if (Status is not (WorkOrderStatus.InProgress or WorkOrderStatus.Completed or WorkOrderStatus.Verified))
        {
            return StepRefused;
        }

        if (!Priced(costs))
        {
            return CostsInvalid;
        }

        var made = costs with { Currency = costs.Currency.Trim().ToUpperInvariant() };
        if (made == Costs)
        {
            return false;
        }

        Costs = made;
        Raise(new WorkOrderCosted(Id.Value, SiteId, made.Currency, by.Actor) { OccurredAt = by.Clock.GetUtcNow() });
        return true;
    }

    private static bool Priced(WorkCosts costs) =>
        Currency.SupportedCodes.Contains(costs.Currency.Trim().ToUpperInvariant())
        && Amount(costs.PartsCost) && Amount(costs.ExternalCost) && (costs.LabourRate is not { } rate || Amount(rate));

    private static bool Amount(decimal value) => value is >= 0 and <= MaxAmount && decimal.Round(value, 3) == value;
}
