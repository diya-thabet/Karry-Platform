using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>What was found of a line when it arrived: what is damaged or missing, the rest being good (ADR-0060 §6).</summary>
public sealed record ArrivedLineInput
{
    /// <summary>Its place in the transfer, the first being 0.</summary>
    public int Line { get; init; }

    /// <summary>The bin what is good is put in; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }

    public decimal Damaged { get; init; }

    public decimal Missing { get; init; }

    /// <summary>For an item followed by serial number: which pieces are damaged.</summary>
    public IReadOnlyList<string>? DamagedSerials { get; init; }

    /// <summary>For an item followed by serial number: which pieces are missing.</summary>
    public IReadOnlyList<string>? MissingSerials { get; init; }
}

/// <summary>Something that came and was not sent: written down as it was found, in the stock of no one.</summary>
public sealed record ExtraGoods
{
    public const int MaxLength = 200;

    public const int MaxCount = 100;

    public string? What { get; init; }

    public decimal Quantity { get; init; }

    /// <summary>What was found, without blanks around it; or why it cannot be kept.</summary>
    public static Result<IReadOnlyList<ExtraGoods>> Tidy(IReadOnlyList<ExtraGoods>? found)
    {
        var tidy = (found ?? []).Select(one => one with { What = one.What?.Trim() }).ToList();
        return tidy.Count <= MaxCount && tidy.All(one => one.What is { Length: > 0 and <= MaxLength } && StockRules.IsQuantity(one.Quantity)) ? tidy : DifferenceRules.ExtraInvalid;
    }
}

/// <summary>What was found when a transfer arrived.</summary>
public sealed record TransferArrival
{
    public required IReadOnlyList<ArrivedLineInput> Lines { get; init; }

    public IReadOnlyList<ExtraGoods> Extra { get; init; } = [];

    public bool Differs => Extra.Count > 0 || Lines.Any(line => line.Damaged + line.Missing > 0);
}

/// <summary>What is good, damaged and missing of a line add up to what was sent.</summary>
public static class ArrivalRules
{
    public static ArrivedLineInput Tidy(ArrivedLineInput found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return found with { DamagedSerials = Named(found.DamagedSerials), MissingSerials = Named(found.MissingSerials) };
    }

    public static bool AddsUp(TransferLine sent, ArrivedLineInput found)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(found);
        return IsPart(found.Damaged) && IsPart(found.Missing) && found.Damaged + found.Missing <= sent.Quantity && NamesPieces(sent, Tidy(found));
    }

    /// <summary>What is good of a line, with its share of the value, in the bin it is put in.</summary>
    public static TransferLine Good(TransferLine sent, ArrivedLineInput found)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(found);
        var quantity = sent.Quantity - found.Damaged - found.Missing;
        return sent with
        {
            Quantity = quantity,
            Value = StockRules.Share(quantity, (sent.Quantity, sent.Value)),
            Serials = [.. sent.Serials.Except(Named(found.DamagedSerials).Concat(Named(found.MissingSerials)), StringComparer.Ordinal)],
            BinId = found.BinId,
        };
    }

    /// <summary>For an item followed by serial number, every piece damaged or missing is one of the line and is named once; for others none is.</summary>
    private static bool NamesPieces(TransferLine sent, ArrivedLineInput found)
    {
        var (damaged, missing) = (found.DamagedSerials!, found.MissingSerials!);
        if (sent.Serials.Count == 0)
        {
            return damaged.Count + missing.Count == 0;
        }

        IReadOnlyList<string> all = [.. damaged, .. missing];
        return damaged.Count == found.Damaged && missing.Count == found.Missing && ArePiecesOf(all, sent.Serials);
    }

    internal static bool ArePiecesOf(IReadOnlyList<string> pieces, IReadOnlyList<string> of) =>
        pieces.Distinct(StringComparer.Ordinal).Count() == pieces.Count && !pieces.Except(of, StringComparer.Ordinal).Any();

    internal static IReadOnlyList<string> Named(IReadOnlyList<string>? serials) => [.. (serials ?? []).Select(Batch.Tidy)];

    private static bool IsPart(decimal quantity) => quantity == 0 || StockRules.IsQuantity(quantity);
}

/// <summary>What became of goods that were missing or damaged (ADR-0060 §7).</summary>
public enum DifferenceOutcome
{
    /// <summary>They are in the receiver's stock after all.</summary>
    Arrived = 1,

    /// <summary>They are back in the sender's stock.</summary>
    Returned = 2,

    /// <summary>They are lost, or worth nothing.</summary>
    WrittenOff = 3,

    /// <summary>The extra goods were looked into; an adjustment puts them in a stock.</summary>
    ExtraClosed = 4,
}

/// <summary>How a person settles a difference.</summary>
public sealed record TransferSettlementInput
{
    /// <summary>The line it is about; null for the extra goods.</summary>
    public int? Line { get; init; }

    /// <summary><c>arrived</c>, <c>returned</c>, <c>written-off</c>, or <c>extra-closed</c>.</summary>
    public string? Outcome { get; init; }

    public decimal Quantity { get; init; }

    public IReadOnlyList<string>? Serials { get; init; }

    /// <summary>The bin of the store they are put in, when it has bins.</summary>
    public Guid? BinId { get; init; }

    public string? Reason { get; init; }
}

/// <summary>A difference that was settled.</summary>
public sealed record SettledDifference
{
    public int? Line { get; init; }

    public required DifferenceOutcome Outcome { get; init; }

    public decimal Quantity { get; init; }

    public decimal Value { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public Guid? BinId { get; init; }

    public required string Reason { get; init; }

    public DateTimeOffset SettledAt { get; init; }

    public string? SettledBy { get; init; }
}

/// <summary>Who settles a difference, and what may be settled of it.</summary>
public static class DifferenceRules
{
    public const int ReasonMaxLength = 500;

    public static readonly Error Forbidden = Error.Forbidden("inventory.transfer_settle_forbidden", "You do not settle the differences of this transfer.");

    public static readonly Error NotOpen = Error.Conflict("inventory.transfer_not_disputed", "Nothing of this transfer is left to settle.");

    public static readonly Error SamePerson = Error.Forbidden("inventory.transfer_same_person", "A difference is settled by someone who neither sent nor received the goods.");

    public static readonly Error Invalid = Error.Validation(
        "inventory.transfer_settlement_invalid", "Say what became of the goods, how many of what is still open (each piece by its serial number), and why, in at most 500 characters.");

    public static readonly Error ExtraInvalid = Error.Validation(
        "inventory.transfer_extra_invalid", "Describe the extra goods in at most 200 characters, with their quantity; at most 100 of them.");

    /// <summary>The outcomes as they are written on the wire.</summary>
    public static string Code(DifferenceOutcome outcome) => outcome switch
    {
        DifferenceOutcome.Arrived => "arrived",
        DifferenceOutcome.Returned => "returned",
        DifferenceOutcome.WrittenOff => "written-off",
        _ => "extra-closed",
    };

    internal static Result<SettledDifference> Settle(StockTransfer transfer, TransferSettlementInput input)
    {
        var outcome = Enum.GetValues<DifferenceOutcome>().Where(one => Code(one) == input.Outcome).Cast<DifferenceOutcome?>().SingleOrDefault();
        if (outcome is not { } known || input.Reason?.Trim() is not { Length: > 0 and <= ReasonMaxLength } reason)
        {
            return Invalid;
        }

        return known == DifferenceOutcome.ExtraClosed ? Extra(transfer, input, reason) : Goods(transfer, input, (known, reason));
    }

    private static Result<SettledDifference> Extra(StockTransfer transfer, TransferSettlementInput input, string reason)
    {
        var open = transfer.Arrival!.Extra.Count > 0 && transfer.Settlements.All(one => one.Line is not null);
        return open && input.Line is null ? new SettledDifference { Outcome = DifferenceOutcome.ExtraClosed, Reason = reason } : Invalid;
    }

    private static Result<SettledDifference> Goods(StockTransfer transfer, TransferSettlementInput input, (DifferenceOutcome Outcome, string Reason) decided)
    {
        var serials = ArrivalRules.Named(input.Serials);
        var open = input.Line is { } line ? transfer.Open(line) : null;
        if (open is null || !IsOf(open, input.Quantity, serials))
        {
            return Invalid;
        }

        return new SettledDifference
        {
            Line = input.Line,
            Outcome = decided.Outcome,
            Quantity = input.Quantity,
            Value = StockRules.Share(input.Quantity, (open.Quantity, open.Value)),
            Serials = serials,
            BinId = input.BinId,
            Reason = decided.Reason,
        };
    }

    private static bool IsOf(TransferLine open, decimal quantity, IReadOnlyList<string> serials)
    {
        if (!StockRules.IsQuantity(quantity) || quantity > open.Quantity)
        {
            return false;
        }

        return open.Serials.Count == 0 ? serials.Count == 0 : serials.Count == quantity && ArrivalRules.ArePiecesOf(serials, open.Serials);
    }
}
