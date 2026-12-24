using System.Globalization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct GoodsReceiptId(Guid Value) : IEntityId<GoodsReceiptId>
{
    public static GoodsReceiptId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Who sent the goods, on which paper and when they arrived.</summary>
public sealed record ReceiptHeader
{
    public const int SupplierMaxLength = 120;

    public const int ReferenceMaxLength = 60;

    public const int NoteMaxLength = 500;

    public required string Supplier { get; init; }

    /// <summary>The supplier's delivery note or order number.</summary>
    public required string Reference { get; init; }

    public required DateOnly ReceivedOn { get; init; }

    public string? Note { get; init; }

    public static readonly Error SupplierInvalid = Error.Validation("inventory.receipt_supplier_invalid", "Name the supplier, in at most 120 characters.");

    public static readonly Error ReferenceInvalid = Error.Validation("inventory.receipt_reference_invalid", "Give the delivery note or order number, in at most 60 characters.");

    public static readonly Error DateInvalid = Error.Validation("inventory.receipt_date_invalid", "The day of arrival is today or earlier.");

    public static readonly Error NoteInvalid = Error.Validation("inventory.receipt_note_invalid", "A note has at most 500 characters.");

    /// <summary>The header trimmed and checked against <paramref name="latest"/>, the latest day it is anywhere.</summary>
    public Result<ReceiptHeader> Checked(DateOnly latest)
    {
        var tidy = this with { Supplier = Trimmed(Supplier), Reference = Trimmed(Reference), Note = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim() };
        if (!Fits(tidy.Supplier, SupplierMaxLength))
        {
            return SupplierInvalid;
        }

        if (!Fits(tidy.Reference, ReferenceMaxLength))
        {
            return ReferenceInvalid;
        }

        if (tidy.ReceivedOn == default || tidy.ReceivedOn > latest)
        {
            return DateInvalid;
        }

        return tidy.Note is { Length: > NoteMaxLength } ? NoteInvalid : tidy;
    }

    /// <summary>Whether this is the same supplier and paper, however they are typed.</summary>
    public bool IsSamePaperAs(DeliveryPaper paper)
    {
        ArgumentNullException.ThrowIfNull(paper);
        return string.Equals(Supplier.Trim(), paper.Supplier.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Reference.Trim(), paper.Reference.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string Trimmed(string? text) => (text ?? string.Empty).Trim();

    private static bool Fits(string text, int most) => text.Length > 0 && text.Length <= most;
}

/// <summary>A receipt's number among the company's receipts of its year.</summary>
public readonly record struct ReceiptNumber(int Year, int Sequence)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"GR-{Year}-{Sequence:0000}");
}

/// <summary>What a receipt posts, when it is not one typed in the portal: an approved opening balance, or a delivery signed on the store tablet.</summary>
public sealed record ReceiptOrigin(Guid? OpeningId = null, SignedDeliveryId? SignedDeliveryId = null)
{
    public static readonly ReceiptOrigin Portal = new();
}

/// <summary>What a receipt says, once its lines are checked.</summary>
public sealed record ReceiptContent
{
    public required ReceiptHeader Header { get; init; }

    public required ReceiptNumber Number { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<ReceiptLine> Lines { get; init; }

    /// <summary>The approved opening balance this receipt posts, if it is one.</summary>
    public Guid? OpeningId { get; init; }

    /// <summary>The delivery signed on the store tablet this receipt posts, if it is one.</summary>
    public Guid? SignedDeliveryId { get; init; }
}

[EventType("inventory.goods_received.v1")]
[AuditSubject("goods_receipt", nameof(ReceiptId))]
public sealed record GoodsReceived(Guid ReceiptId, Guid WarehouseId, ReceiptContent Content, string? Actor) : DomainEvent;

/// <summary>Goods that arrived in a store (US-P5-INV-04): posted once, never changed. Tenant-owned (RLS).</summary>
public sealed class GoodsReceipt : AggregateRoot<GoodsReceiptId>, ITenantOwned
{
    private GoodsReceipt(GoodsReceiptId id)
        : base(id)
    {
    }

    // EF Core
    private GoodsReceipt()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public int Year { get; private set; }

    public int Sequence { get; private set; }

    public string Currency { get; private set; } = null!;

    public ReceiptHeader Header { get; private set; } = null!;

    public IReadOnlyList<ReceiptLine> Lines { get; private set; } = [];

    public Guid? OpeningId { get; private set; }

    public SignedDeliveryId? SignedDeliveryId { get; private set; }

    public DateTimeOffset PostedAt { get; private set; }

    public string? PostedBy { get; private set; }

    public ReceiptNumber Number => new(Year, Sequence);

    public decimal Total => Lines.Sum(line => line.Value);

    public static GoodsReceipt Post(TimeProvider clock, Warehouse store, ReceiptContent content, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        var at = clock.GetUtcNow();
        var receipt = new GoodsReceipt(EntityId.New<GoodsReceiptId>(clock))
        {
            TenantId = store.TenantId,
            WarehouseId = store.Id,
            Year = content.Number.Year,
            Sequence = content.Number.Sequence,
            Currency = content.Currency,
            Header = content.Header,
            Lines = content.Lines,
            OpeningId = content.OpeningId,
            SignedDeliveryId = content.SignedDeliveryId is { } delivery ? new SignedDeliveryId(delivery) : null,
            PostedAt = at,
            PostedBy = actor,
        };
        receipt.Raise(new GoodsReceived(receipt.Id.Value, store.Id.Value, content, actor) { OccurredAt = at });
        return receipt;
    }
}
