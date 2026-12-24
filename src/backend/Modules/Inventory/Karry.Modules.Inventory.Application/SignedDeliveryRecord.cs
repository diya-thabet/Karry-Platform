using System.Text.Json;
using System.Text.Json.Serialization;
using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// The goods a storekeeper signs for on the store tablet (ADR-0059 §11): its ID, the store, the supplier, the paper, the
/// lines and the time. It has no price: a record with one is refused.
/// </summary>
public sealed record SignedDeliveryRecord
{
    /// <summary>The record type the envelope names (version 1: a signed delivery is never changed).</summary>
    public const string Type = "inventory.delivery";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid DeliveryId { get; init; }

    public required Guid WarehouseId { get; init; }

    public required string Supplier { get; init; }

    /// <summary>The supplier's delivery note or order number.</summary>
    public required string Reference { get; init; }

    public string? Note { get; init; }

    public required IReadOnlyList<IssueLineInput> Lines { get; init; }

    public required DateTimeOffset At { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right), else null. What the stock makes of it is not asked here.</summary>
    public static SignedDeliveryRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<SignedDeliveryRecord>(Strict) : null;
            return record is not null && record.HasPaper() && SignedFacts.AreLines(record.Lines) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DeliveryContent Content() => new(new WarehouseId(WarehouseId), new DeliveryPaper(Supplier, Reference, Note), Lines, At);

    private bool HasPaper() =>
        IsText(Supplier, ReceiptHeader.SupplierMaxLength) && IsText(Reference, ReceiptHeader.ReferenceMaxLength) && SignedFacts.Fits(Note, ReceiptHeader.NoteMaxLength);

    private static bool IsText(string text, int longest) => !string.IsNullOrWhiteSpace(text) && SignedFacts.Fits(text, longest);
}
