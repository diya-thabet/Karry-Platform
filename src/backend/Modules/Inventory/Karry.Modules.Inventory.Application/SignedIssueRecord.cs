using System.Text.Json;
using System.Text.Json.Serialization;
using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// The issue two people sign on the store tablet (ADR-0059): its ID, the store, the work order or the machine with a
/// reason, the lines and the time. The receiver signs the same record in the command's <c>coSignature</c> (ADR-0052).
/// </summary>
public sealed record SignedIssueRecord
{
    /// <summary>The record type both envelopes name (version 1: a signed issue is never changed).</summary>
    public const string Type = "inventory.issue";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid IssueId { get; init; }

    public required Guid WarehouseId { get; init; }

    public Guid? WorkOrderId { get; init; }

    public Guid? AssetId { get; init; }

    public string? Reason { get; init; }

    public required IReadOnlyList<IssueLineInput> Lines { get; init; }

    public required DateTimeOffset At { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right), else null. What the stock makes of it is not asked here.</summary>
    public static SignedIssueRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<SignedIssueRecord>(Strict) : null;
            return record is not null && record.HasTarget() && SignedFacts.AreLines(record.Lines) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public SignedContent Content() => new(new WarehouseId(WarehouseId), new SignedTarget(WorkOrderId, AssetId, Reason), Lines, At);

    /// <summary>A work order, or a machine and why.</summary>
    private bool HasTarget() =>
        (WorkOrderId is null) != (AssetId is null)
        && (AssetId is null || !string.IsNullOrWhiteSpace(Reason))
        && SignedFacts.Fits(Reason, IssueTarget.ReasonMaxLength);
}
