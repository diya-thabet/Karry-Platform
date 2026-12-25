using System.Globalization;
using System.Text.Json;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Reads a vector's values as the records write them.</summary>
internal static class VectorValues
{
    public static string[] Strings(this JsonElement v, string name) => [.. v.GetProperty(name).EnumerateArray().Select(f => f.GetString()!)];

    public static decimal Value(this JsonElement v, string name) => decimal.Parse(v.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    public static DateTimeOffset Instant(this JsonElement v, string name) => DateTimeOffset.Parse(v.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    public static DateTimeOffset? OptionalInstant(this JsonElement v, string name) =>
        v.GetProperty(name).ValueKind == JsonValueKind.Null ? null : v.Instant(name);
}
