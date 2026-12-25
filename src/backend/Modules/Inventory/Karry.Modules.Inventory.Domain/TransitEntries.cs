using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

/// <summary>
/// Goods of a transfer that got on the road (above zero) or off it (below): the other side of an entry of a store's
/// ledger, so that nothing appears or disappears between the two (ADR-0060 §1). Never changed. Tenant-owned (RLS).
/// </summary>
public sealed class TransitEntry : ITenantOwned
{
    private TransitEntry()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public StockTransferId TransferId { get; private set; }

    /// <summary>The place of the line in the transfer, the first being 0.</summary>
    public int Line { get; private set; }

    public StockItemId ItemId { get; private set; }

    public decimal Quantity { get; private set; }

    public string Unit { get; private set; } = null!;

    public decimal Value { get; private set; }

    public string Currency { get; private set; } = null!;

    public string? Lot { get; private set; }

    public string? Serial { get; private set; }

    public DateTimeOffset PostedAt { get; private set; }

    /// <summary>What left a store is on the road, and what entered one no longer is.</summary>
    public static TransitEntry Against(TimeProvider clock, StockTransfer transfer, int line, StockEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(entry);
        return new()
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()),
            TenantId = transfer.TenantId,
            TransferId = transfer.Id,
            Line = line,
            ItemId = entry.ItemId,
            Quantity = -entry.Quantity,
            Unit = entry.Unit,
            Value = -entry.Value,
            Currency = entry.Currency,
            Lot = entry.Lot,
            Serial = entry.Serial,
            PostedAt = entry.PostedAt,
        };
    }
}
