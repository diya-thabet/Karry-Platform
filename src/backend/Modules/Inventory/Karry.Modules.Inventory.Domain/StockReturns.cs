using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct StockReturnId(Guid Value) : IEntityId<StockReturnId>
{
    public static StockReturnId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What comes back of a line of an issue, as a person gives it.</summary>
public sealed record ReturnLineInput
{
    /// <summary>The place of the line in the issue, the first being 0.</summary>
    public int Line { get; init; }

    /// <summary>In the item's base unit.</summary>
    public decimal Quantity { get; init; }

    /// <summary>The bin it is put in; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }

    /// <summary>For an item followed by serial number: the pieces that come back.</summary>
    public IReadOnlyList<string>? Serials { get; init; }
}

/// <summary>A line as it came back, at what it cost when it was issued (ADR-0058 §7).</summary>
public sealed record ReturnLine : IStockLine
{
    /// <summary>The place of the line in the issue, the first being 0.</summary>
    public required int Line { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required decimal Value { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public Guid? BinId { get; init; }
}

/// <summary>What may come back of an issue: never more than left on it, at what it cost then, never at today's average.</summary>
public static class ReturnRules
{
    public static readonly Error LineInvalid = Error.Validation(
        "inventory.return_line_invalid", "Choose a line of the issue and a quantity of more than zero; for an item followed by serial number name each piece of that line once, for others none.");

    public static readonly Error TooMuch = Error.Conflict("inventory.return_too_much", "More would come back than is still out on this issue.");

    /// <param name="issue">The issue the parts left on.</param>
    /// <param name="earlier">Everything that came back of it already, the lines of this return before this one included.</param>
    /// <param name="input">What comes back now.</param>
    public static Result<ReturnLine> Line(StockIssue issue, IEnumerable<ReturnLine> earlier, ReturnLineInput input)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(input);
        IReadOnlyList<string> serials = [.. (input.Serials ?? []).Select(Batch.Tidy)];
        if (issue.Lines.ElementAtOrDefault(input.Line) is not { } issued || !Fits(issued, serials, input.Quantity))
        {
            return LineInvalid;
        }

        var back = earlier.Where(line => line.Line == input.Line).ToList();
        var left = issued.Quantity - back.Sum(line => line.Quantity);
        if (input.Quantity > left || back.SelectMany(line => line.Serials).Intersect(serials, StringComparer.Ordinal).Any())
        {
            return TooMuch;
        }

        return new ReturnLine
        {
            Line = input.Line,
            ItemId = issued.ItemId,
            ItemCode = issued.ItemCode,
            Quantity = input.Quantity,
            Unit = issued.Unit,
            Value = Worth(input.Quantity, (left, issued.Value - back.Sum(line => line.Value))),
            Lot = issued.Lot,
            Serials = serials,
            BinId = input.BinId,
        };
    }

    /// <summary>Its share of the value still out; the last of it brings back all that is left, so that returns add up to the issue.</summary>
    private static decimal Worth(decimal quantity, (decimal Quantity, decimal Value) left) =>
        quantity == left.Quantity ? left.Value : Math.Min(left.Value, StockRules.Money(left.Value * quantity / left.Quantity));

    private static bool Fits(IssueLine issued, IReadOnlyList<string> serials, decimal quantity)
    {
        if (issued.Serials.Count == 0)
        {
            return serials.Count == 0 && StockRules.IsQuantity(quantity);
        }

        return serials.Count > 0 && serials.Count == quantity && serials.Distinct(StringComparer.Ordinal).Count() == serials.Count && !serials.Except(issued.Serials, StringComparer.Ordinal).Any();
    }
}

/// <summary>What a return says: the issue it is of, where the parts had gone, and what came back.</summary>
public sealed record ReturnContent(Guid IssueId, IssueTarget Target, string Currency, IReadOnlyList<ReturnLine> Lines);

[EventType("inventory.stock_returned.v1")]
[AuditSubject("stock_return", nameof(ReturnId))]
public sealed record StockReturned(Guid ReturnId, Guid WarehouseId, ReturnContent Content, string? Actor) : DomainEvent;

/// <summary>Unused parts that came back to the store they left (US-P5-INV-06): posted once, never changed. Tenant-owned (RLS).</summary>
public sealed class StockReturn : AggregateRoot<StockReturnId>, ITenantOwned
{
    private StockReturn(StockReturnId id)
        : base(id)
    {
    }

    // EF Core
    private StockReturn()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public StockIssueId IssueId { get; private set; }

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<ReturnLine> Lines { get; private set; } = [];

    public DateTimeOffset ReturnedAt { get; private set; }

    public string? ReturnedBy { get; private set; }

    public decimal Total => Lines.Sum(line => line.Value);

    public static StockReturn Post(TimeProvider clock, StockIssue issue, IReadOnlyList<ReturnLine> lines, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(issue);
        var at = clock.GetUtcNow();
        var back = new StockReturn(EntityId.New<StockReturnId>(clock))
        {
            TenantId = issue.TenantId,
            WarehouseId = issue.WarehouseId,
            IssueId = issue.Id,
            Currency = issue.Currency,
            Lines = lines,
            ReturnedAt = at,
            ReturnedBy = actor,
        };
        var content = new ReturnContent(issue.Id.Value, new IssueTarget(issue.WorkOrderId, issue.AssetId, issue.Reason), issue.Currency, lines);
        back.Raise(new StockReturned(back.Id.Value, issue.WarehouseId.Value, content, actor) { OccurredAt = at });
        return back;
    }
}
