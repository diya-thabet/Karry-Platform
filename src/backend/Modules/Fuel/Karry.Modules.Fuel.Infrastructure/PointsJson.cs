using System.Globalization;
using System.Text.Json;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>A table's points as JSON pairs of strings, so that decimals survive exactly (no double on the way).</summary>
internal static class PointsJson
{
    public static readonly ValueConverter<IReadOnlyList<CalibrationPoint>, string> Converter = new(points => Write(points), json => Read(json));

    public static readonly ValueComparer<IReadOnlyList<CalibrationPoint>> Comparer = new(
        (a, b) => Write(a!) == Write(b!), points => Write(points).GetHashCode(StringComparison.Ordinal), points => Read(Write(points)));

    private static string Write(IReadOnlyList<CalibrationPoint> points) =>
        JsonSerializer.Serialize(points.Select(p => new[] { Text(p.DipCm), Text(p.Litres) }));

    private static IReadOnlyList<CalibrationPoint> Read(string json) =>
        [.. (JsonSerializer.Deserialize<List<string[]>>(json) ?? []).Select(pair => new CalibrationPoint(Number(pair[0]), Number(pair[1])))];

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
}
