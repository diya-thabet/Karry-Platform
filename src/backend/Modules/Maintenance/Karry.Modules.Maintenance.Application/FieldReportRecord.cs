using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A stretch of work: when the mechanic started and stopped.</summary>
public sealed record FieldSegment(DateTimeOffset Start, DateTimeOffset End);

/// <summary>A part the mechanic used.</summary>
public sealed record FieldPart(string Name, decimal Quantity);

/// <summary>A meter reading the mechanic took, kept with the report as evidence: it never feeds verified usage (decision 5).</summary>
public sealed record FieldMeter(Guid MeterId, string Value);

/// <summary>A photo before or after the work, as a <c>sha256:</c> reference.</summary>
public sealed record FieldPhoto(string Kind, string Photo);

/// <summary>
/// The report a mechanic signs on the tablet (US-P4-MNT-09 AC1, AC3): the work since the last report, and whether the work is
/// complete. Its ID is the record's, so sending it again finds it.
/// </summary>
public sealed partial record FieldReportRecord
{
    /// <summary>The record type the envelope names (version 1: a report is never changed).</summary>
    public const string Type = "maintenance.field_report";

    private const int MaxLines = 50;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid ReportId { get; init; }

    public required Guid WorkOrderId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required IReadOnlyList<int> DoneTasks { get; init; }

    public required IReadOnlyList<FieldSegment> Labour { get; init; }

    public required IReadOnlyList<FieldPart> Parts { get; init; }

    public required IReadOnlyList<FieldMeter> Meters { get; init; }

    public required IReadOnlyList<FieldPhoto> Photos { get; init; }

    public required bool Complete { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right, the lists and amounts in range), else null.</summary>
    public static FieldReportRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<FieldReportRecord>(Strict) : null;
            return record is not null && record.Fits() ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What the report adds to the work order: the segments as hours of the signer, the parts, the lines done.</summary>
    public FieldWork Work(string mechanic) => new()
    {
        DoneTasks = DoneTasks,
        StartedAt = Labour.Count == 0 ? At : Labour.Min(s => s.Start),
        SignedAt = At,
        Labour = Labour.Count == 0 ? [] : [new LabourLine(mechanic, Math.Round((decimal)Labour.Sum(s => (s.End - s.Start).TotalHours), 2))],
        Parts = [.. Parts.Select(p => new PartLine(p.Name.Trim(), p.Quantity))],
        Complete = Complete,
    };

    private bool Fits() => ListsFit() && LinesFit();

    private bool ListsFit() =>
        new[] { DoneTasks.Count, Labour.Count, Parts.Count, Meters.Count, Photos.Count }.All(count => count <= MaxLines);

    private bool LinesFit() =>
        Labour.All(s => s.End > s.Start && s.End - s.Start <= TimeSpan.FromHours(24))
        && Parts.All(p => !string.IsNullOrWhiteSpace(p.Name) && p.Quantity > 0)
        && Photos.All(p => p.Kind is "before" or "after" && PhotoReference().IsMatch(p.Photo));

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PhotoReference();
}
