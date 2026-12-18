using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>Which lot, or which pieces by serial number, a line brought (ADR-0057 §11).</summary>
public sealed record Batch
{
    public const int MaxLength = 60;

    public string? Lot { get; private init; }

    public IReadOnlyList<string> Serials { get; private init; } = [];

    public static readonly Error LotInvalid = Error.Validation("inventory.receipt_lot_invalid", "Give a lot number, of at most 60 characters, for items followed by lot and for no other.");

    public static readonly Error SerialsInvalid = Error.Validation(
        "inventory.receipt_serials_invalid", "For items followed by serial number give one number per piece, each once, without a pack; for other items give none.");

    /// <summary>A lot or serial number as it is kept: without the blanks around it, in capitals.</summary>
    public static string Tidy(string? number) => (number ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>What the line says of its lot or serial numbers, checked against how the item is followed.</summary>
    public static Result<Batch> Of(ItemSheet item, ReceiptLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        var batch = new Batch { Lot = input.Lot is null ? null : Tidy(input.Lot), Serials = [.. (input.Serials ?? []).Select(Tidy)] };
        if (!LotFits(item, batch))
        {
            return LotInvalid;
        }

        return SerialsFit(item, batch, input) ? batch : SerialsInvalid;
    }

    private static bool LotFits(ItemSheet item, Batch batch) => item.Tracking == "lot" ? Numbered(batch.Lot) : batch.Lot is null;

    private static bool SerialsFit(ItemSheet item, Batch batch, ReceiptLineInput input)
    {
        var serials = batch.Serials;
        if (item.Tracking != "serial")
        {
            return serials.Count == 0;
        }

        var onePerPiece = string.IsNullOrWhiteSpace(input.Pack) && serials.Count == input.Quantity;
        return onePerPiece && serials.All(Numbered) && serials.Distinct(StringComparer.Ordinal).Count() == serials.Count;
    }

    private static bool Numbered(string? number) => number is { Length: > 0 and <= MaxLength };
}
