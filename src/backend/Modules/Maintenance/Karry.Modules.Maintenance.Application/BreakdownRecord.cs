using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>
/// The breakdown an operator signs on the tablet (US-P4-MNT-08 AC3): its ID, the machine, what is wrong, whether the
/// machine stopped, when it was seen and the photo. The ID becomes the work order's ID, so sending it again finds it.
/// </summary>
public sealed partial record BreakdownRecord
{
    /// <summary>The record type the envelope names (version 1: a report is never changed).</summary>
    public const string Type = "maintenance.breakdown";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid BreakdownId { get; init; }

    public required Guid AssetId { get; init; }

    public required string Description { get; init; }

    public required bool MachineStopped { get; init; }

    public required DateTimeOffset ReportedAt { get; init; }

    public required string Photo { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right, a photo reference), else null.</summary>
    public static BreakdownRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<BreakdownRecord>(Strict) : null;
            return record is not null && record.Description.Trim().Length is > 0 and <= WorkOrder.DescriptionMaxLength && PhotoReference().IsMatch(record.Photo) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PhotoReference();
}
