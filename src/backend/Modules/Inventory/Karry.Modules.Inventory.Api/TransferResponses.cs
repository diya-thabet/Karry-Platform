using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Authorization;

namespace Karry.Modules.Inventory.Api;

public sealed record StockTransferListResponse(IReadOnlyList<StockTransferResponse> Items);

public sealed record TransferDestinationListResponse(IReadOnlyList<TransferDestination> Items);

public sealed record StockTransferLineResponse : ISiteScoped
{
    /// <summary>The site the transfer is seen from: masking reads it on each object.</summary>
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    /// <summary>What it was worth when it left; none before that.</summary>
    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    /// <summary>The sender's bin it is taken from.</summary>
    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public required IReadOnlyList<string> Serials { get; init; }

    /// <summary>What was damaged when it arrived; none before that.</summary>
    public decimal? Damaged { get; init; }

    /// <summary>What was missing when it arrived; none before that.</summary>
    public decimal? Missing { get; init; }

    /// <summary>What of the damaged and the missing is not settled yet.</summary>
    public required decimal Open { get; init; }

    /// <summary>The pieces that are not settled yet, for an item followed by serial number.</summary>
    public required IReadOnlyList<string> OpenSerials { get; init; }

    internal static StockTransferLineResponse Of(StoreTransfer seen, int at)
    {
        var (transfer, line) = (seen.Transfer, seen.Transfer.Lines[at]);
        var (found, open) = (transfer.Arrival?.Lines[at], transfer.Open(at));
        return new()
        {
            SiteId = seen.SiteId,
            ItemId = line.ItemId,
            ItemCode = line.ItemCode,
            Quantity = line.Quantity,
            Unit = line.Unit,
            Value = transfer.DispatchedAt is null ? null : line.Value,
            BinId = line.BinId,
            Lot = line.Lot,
            Serials = line.Serials,
            Damaged = found?.Damaged,
            Missing = found?.Missing,
            Open = open?.Quantity ?? 0,
            OpenSerials = open?.Serials ?? [],
        };
    }
}

/// <summary>A difference that was settled.</summary>
public sealed record TransferSettlementResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    /// <summary>The line it was about, the first being 0; none for the extra goods.</summary>
    public int? Line { get; init; }

    /// <summary><c>arrived</c>, <c>returned</c>, <c>written-off</c> or <c>extra-closed</c>.</summary>
    public required string Outcome { get; init; }

    public required decimal Quantity { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public required IReadOnlyList<string> Serials { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset SettledAt { get; init; }

    public string? SettledBy { get; init; }

    internal static TransferSettlementResponse Of(Guid site, SettledDifference settled) => new()
    {
        SiteId = site,
        Line = settled.Line,
        Outcome = DifferenceRules.Code(settled.Outcome),
        Quantity = settled.Quantity,
        Value = settled.Line is null ? null : settled.Value,
        Serials = settled.Serials,
        Reason = settled.Reason,
        SettledAt = settled.SettledAt,
        SettledBy = settled.SettledBy,
    };
}

public sealed record StockTransferResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required string Number { get; init; }

    /// <summary><c>prepared</c>, <c>cancelled</c>, <c>dispatched</c>, <c>received</c>, or <c>disputed</c>: it arrived with differences that are not settled.</summary>
    public required string Status { get; init; }

    public required Guid FromWarehouseId { get; init; }

    public required string FromName { get; init; }

    public required Guid ToWarehouseId { get; init; }

    public required string ToName { get; init; }

    public string? Carrier { get; init; }

    public string? Vehicle { get; init; }

    public string? Driver { get; init; }

    public required DateOnly ExpectedOn { get; init; }

    public string? Note { get; init; }

    public required IReadOnlyList<StockTransferLineResponse> Lines { get; init; }

    /// <summary>What came and was not sent.</summary>
    public required IReadOnlyList<ExtraGoods> Extra { get; init; }

    public required IReadOnlyList<TransferSettlementResponse> Settlements { get; init; }

    public required string Currency { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required DateTimeOffset PreparedAt { get; init; }

    public string? PreparedBy { get; init; }

    public DateTimeOffset? DispatchedAt { get; init; }

    public string? DispatchedBy { get; init; }

    public DateTimeOffset? ReceivedAt { get; init; }

    public string? ReceivedBy { get; init; }

    public DateTimeOffset? CancelledAt { get; init; }

    public string? CancelledBy { get; init; }

    public static StockTransferResponse Of(StoreTransfer seen)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var transfer = seen.Transfer;
        return new()
        {
            SiteId = seen.SiteId,
            Id = transfer.Id.Value,
            Number = transfer.Number.ToString(),
            Status = transfer.Status.ToString().ToLowerInvariant(),
            FromWarehouseId = transfer.FromId.Value,
            FromName = seen.FromName,
            ToWarehouseId = transfer.ToId.Value,
            ToName = seen.ToName,
            Carrier = transfer.Header.Carrier,
            Vehicle = transfer.Header.Vehicle,
            Driver = transfer.Header.Driver,
            ExpectedOn = transfer.Header.ExpectedOn,
            Note = transfer.Header.Note,
            Lines = [.. transfer.Lines.Select((_, at) => StockTransferLineResponse.Of(seen, at))],
            Extra = transfer.Arrival?.Extra ?? [],
            Settlements = [.. transfer.Settlements.Select(one => TransferSettlementResponse.Of(seen.SiteId, one))],
            Currency = transfer.Currency,
            Total = transfer.Total,
            PreparedAt = transfer.PreparedAt,
            PreparedBy = transfer.PreparedBy,
            DispatchedAt = transfer.DispatchedAt,
            DispatchedBy = transfer.DispatchedBy,
            ReceivedAt = transfer.ReceivedAt,
            ReceivedBy = transfer.ReceivedBy,
            CancelledAt = transfer.CancelledAt,
            CancelledBy = transfer.CancelledBy,
        };
    }
}
