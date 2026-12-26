using System.Text.Json;
using System.Text.RegularExpressions;

// Patterns end in \z and use [0-9], not $ and \d: in .NET, $ also matches before a final newline and \d matches
// any Unicode digit, unlike the same patterns in JavaScript.

namespace Karry.Modules.Trust.Contracts;

/// <summary>What a member of an envelope may hold, checked on the JSON value as it came.</summary>
internal static partial class EnvelopeValues
{
    /// <summary>The members of <paramref name="value"/> are exactly <paramref name="required"/> plus any of <paramref name="optional"/>.</summary>
    public static bool Shape(JsonElement value, string[] required, string[]? optional = null)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var names = value.EnumerateObject().Select(p => p.Name).ToList();
        return required.All(names.Contains) && names.All(n => required.Contains(n) || (optional?.Contains(n) ?? false));
    }

    public static bool IsText(JsonElement value, int max) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && text.Length <= max;

    public static bool Matches(JsonElement value, Regex pattern, int max) =>
        IsText(value, max) && pattern.IsMatch(value.GetString()!);

    public static bool IsUuid(JsonElement value) => Matches(value, Uuid(), 36);

    public static bool IsHash(JsonElement value) => Matches(value, ContentHash(), 71);

    public static bool InRange(JsonElement value, double min, double max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && IsWithin(number, min, max);

    public static bool IsWithin(double number, double min, double max) => double.IsFinite(number) && number >= min && number <= max;

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();

    [GeneratedRegex("^sha256:[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContentHash();
}
