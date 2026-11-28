using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A start record as signed (ADR-0034 §5); the operator is the envelope's signer, never a record field.</summary>
public sealed record StartRecord(
    Guid RootId, Guid AssetId, Guid MeterId, DateTimeOffset StartedAt, decimal StartValue, int FuelPercent, string Photo, string? Remarks, Guid? PreviousRootId);

/// <summary>An end record as signed (ADR-0034 §5).</summary>
public sealed record EndRecord(
    Guid RootId, int Version, DateTimeOffset EndedAt, decimal EndValue, int FuelPercent, string Photo, string? Remarks, IReadOnlyList<Stoppage> Stoppages);

/// <summary>Reading the members of a record strictly: exact names, exact types, no nulls (ADR-0034 §5).</summary>
public static partial class RecordFields
{
    public static bool HasOnly(JsonElement record, IReadOnlySet<string> required, IReadOnlySet<string> optional) =>
        record.ValueKind == JsonValueKind.Object
        && required.All(name => record.TryGetProperty(name, out _))
        && record.EnumerateObject().All(p => (required.Contains(p.Name) || optional.Contains(p.Name)) && p.Value.ValueKind != JsonValueKind.Null);

    public static bool Uuid(JsonElement record, string name, out Guid value)
    {
        value = Guid.Empty;
        return record.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String && UuidText().IsMatch(e.GetString()!) && Guid.TryParse(e.GetString(), out value);
    }

    public static bool Instant(JsonElement record, string name, out DateTimeOffset value)
    {
        value = default;
        return record.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String && InstantText().IsMatch(e.GetString()!)
            && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    public static bool MeterValue(JsonElement record, string name, out decimal value)
    {
        value = 0;
        return record.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String && ShiftEntryRules.TryParseMeterValue(e.GetString(), out value);
    }

    public static bool WholeNumber(JsonElement record, string name, int min, int max, out int value)
    {
        value = 0;
        return record.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value) && value >= min && value <= max;
    }

    public static bool ContentHash(JsonElement record, string name, out string value)
    {
        value = string.Empty;
        if (!record.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String || !HashText().IsMatch(e.GetString()!))
        {
            return false;
        }

        value = e.GetString()!;
        return true;
    }

    /// <summary>An optional text of at most <paramref name="max"/> characters; true when absent.</summary>
    public static bool OptionalText(JsonElement record, string name, int max, out string? value)
    {
        value = null;
        if (!record.TryGetProperty(name, out var e))
        {
            return true;
        }

        value = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        return value is not null && value.Length <= max && value.Trim().Length > 0;
    }

    [GeneratedRegex(@"\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UuidText();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex InstantText();

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HashText();
}
