using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>
/// What parts issued from a store to a work order, or to a machine, cost (US-P5-INV-05 AC3): one row for each issue,
/// kept as Inventory told of it and never changed. Its id is the issue's, so telling twice changes nothing. Parts that
/// came back unused are a row of their own, below zero.
/// Tenant-owned (RLS).
/// </summary>
public sealed class PartIssue : ITenantOwned
{
    private PartIssue()
    {
    }

    /// <summary>The id of the issue in Inventory.</summary>
    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    /// <summary>The work order it went to; none when it went to the machine directly.</summary>
    public Guid? WorkOrderId { get; private set; }

    public Guid AssetId { get; private set; }

    public string Currency { get; private set; } = null!;

    public decimal Amount { get; private set; }

    public DateTimeOffset IssuedAt { get; private set; }

    public static PartIssue Of(TenantId tenant, Guid issueId, (Guid? WorkOrderId, Guid AssetId) target, (string Currency, decimal Amount, DateTimeOffset At) cost) => new()
    {
        Id = issueId,
        TenantId = tenant,
        WorkOrderId = target.WorkOrderId,
        AssetId = target.AssetId,
        Currency = cost.Currency,
        Amount = cost.Amount,
        IssuedAt = cost.At,
    };
}
