using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>Who carries it, and when it should arrive.</summary>
public sealed record TransferHeader
{
    public const int NameMaxLength = 120;

    public const int NoteMaxLength = 500;

    public static readonly Error Invalid = Error.Validation(
        "inventory.transfer_header_invalid", "The carrier, the vehicle and the driver have at most 120 characters each, and the note 500.");

    public string? Carrier { get; init; }

    public string? Vehicle { get; init; }

    public string? Driver { get; init; }

    public string? Note { get; init; }

    public required DateOnly ExpectedOn { get; init; }

    /// <summary>Without blanks around the texts, an empty one being none; or why it cannot be kept.</summary>
    public Result<TransferHeader> Tidy()
    {
        var tidy = this with { Carrier = Text(Carrier), Vehicle = Text(Vehicle), Driver = Text(Driver), Note = Text(Note) };
        var fits = new[] { tidy.Carrier, tidy.Vehicle, tidy.Driver }.All(name => name is null or { Length: <= NameMaxLength });
        return fits && (tidy.Note is null or { Length: <= NoteMaxLength }) ? tidy : Invalid;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A line of a transfer; its value is known once it has left the sender (ADR-0060 §2).</summary>
public sealed record TransferLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required IssueLineInput Entered { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public decimal Value { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    /// <summary>The bin it is taken from; on arrival, the bin it is put in.</summary>
    public Guid? BinId { get; init; }

    /// <summary>A line as it is prepared: a quantity of the item, followed as the item is. Whether the store holds it is asked at dispatch.</summary>
    public static Result<TransferLine> Prepare(StockItem item, IssueLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        if (item.IsArchived)
        {
            return StockRules.ItemUnusable;
        }

        var batch = IssueRules.BatchOf(item.Sheet, input);
        if (!batch.IsSuccess)
        {
            return batch.Error;
        }

        var quantity = StockRules.BaseQuantity(item, input.Quantity, input.Pack);
        return quantity.IsSuccess
            ? new TransferLine
            {
                ItemId = item.Id.Value,
                ItemCode = item.Code,
                Entered = input,
                Quantity = quantity.Value,
                Unit = item.Sheet.Unit,
                Lot = batch.Value.Lot,
                Serials = batch.Value.Serials,
                BinId = input.BinId,
            }
            : quantity.Error;
    }

    /// <summary>A line as it left the sender, at what it was worth there.</summary>
    public static TransferLine Sent(IssueLine taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        return new()
        {
            ItemId = taken.ItemId,
            ItemCode = taken.ItemCode,
            Entered = taken.Entered,
            Quantity = taken.Quantity,
            Unit = taken.Unit,
            Value = taken.Value,
            Lot = taken.Lot,
            Serials = taken.Serials,
            BinId = taken.BinId,
        };
    }
}

/// <summary>Goods of a line of a transfer, with the place of the line in it, the first being 0.</summary>
public readonly record struct PlacedLine(int At, TransferLine Line);
