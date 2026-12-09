using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>A list of flags as a JSON array of strings.</summary>
internal static class FlagsJson
{
    public static readonly ValueConverter<IReadOnlyList<string>, string> Converter = new(flags => Write(flags), json => Read(json));

    public static readonly ValueComparer<IReadOnlyList<string>> Comparer = new(
        (a, b) => Write(a!) == Write(b!), flags => Write(flags).GetHashCode(StringComparison.Ordinal), flags => Read(Write(flags)));

    private static string Write(IReadOnlyList<string> flags) => JsonSerializer.Serialize(flags);

    private static List<string> Read(string json) => JsonSerializer.Deserialize<List<string>>(json) ?? [];
}
