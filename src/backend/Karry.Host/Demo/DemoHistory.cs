using System.Globalization;
using System.Text.Json;

namespace Karry.Host.Demo;

/// <summary>A tank or bowser of the history: its calibration table and the dip it started from.</summary>
internal sealed record HistoryStorage(string Id, string Site, string Kind, decimal CapacityLitres, string Calibration, decimal OpeningDipCm);

/// <summary>A machine of the history, with the first hour-meter value it was seen at.</summary>
internal sealed record HistoryMachine(string Id, string Site, string Code, string Type, decimal TankLitres, decimal FirstMeter);

/// <summary>A truck the weighbridge's tickets name.</summary>
internal sealed record HistoryTruck(string Id, string Plate, decimal TareKg, decimal MaxPayloadKg, string Axles);

/// <summary>
/// One thing that happened, when, at which site, with its row of the history: a dip, a delivery, a refuel, the start or
/// the end of a shift, or a weighbridge ticket.
/// </summary>
internal sealed record HistoryEvent(DateTimeOffset At, string Site, string Kind, JsonElement Row);

/// <summary>
/// The history a generated demo company replays (ADR-0054): <c>demo-fuel.json</c>, made by <c>tools/demo/build_demo_history.py</c>
/// from the Phase 3 fuel and weighbridge generators. Its dates are moved so that the last day is yesterday.
/// </summary>
internal sealed class DemoHistory
{
    private static readonly string[] Lists = ["dips", "deliveries", "dispenses", "shiftStarts", "shiftEnds", "tickets"];

    private DemoHistory(IReadOnlyList<HistoryStorage> storages, IReadOnlyList<HistoryMachine> machines, IReadOnlyList<HistoryEvent> events, DateOnly first)
    {
        (Storages, Machines, Events, FirstDay) = (storages, machines, events, first);
    }

    public IReadOnlyList<HistoryStorage> Storages { get; }

    public IReadOnlyList<HistoryMachine> Machines { get; }

    public IReadOnlyList<HistoryTruck> Trucks { get; private init; } = [];

    /// <summary>Every event, oldest first.</summary>
    public IReadOnlyList<HistoryEvent> Events { get; }

    /// <summary>The first day of the (moved) history.</summary>
    public DateOnly FirstDay { get; }

    /// <summary>The site IDs of the history, in a fixed order.</summary>
    public IReadOnlyList<string> Sites => [.. Storages.Select(s => s.Site).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The history moved to end on the day before <paramref name="today"/>.</summary>
    public static DemoHistory Load(DateOnly today)
    {
        using var stream = typeof(DemoHistory).Assembly.GetManifestResourceStream("demo-fuel.json") ?? throw new InvalidOperationException("The demo history is not embedded.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        var start = DateOnly.Parse(root.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
        var days = root.GetProperty("days").GetInt32();
        var shift = today.AddDays(-1).DayNumber - start.AddDays(days - 1).DayNumber;
        var storages = root.GetProperty("storages").EnumerateArray().Select(Storage).ToList();
        var siteOf = storages.ToDictionary(s => s.Id, s => s.Site, StringComparer.Ordinal);
        var events = Lists
            .SelectMany(list => root.GetProperty(list).EnumerateArray().Select(row => Event(list, row.Clone(), siteOf, shift)))
            .OrderBy(e => e.At).ToList();
        var firstMeter = events.Where(e => e.Kind == "dispenses").GroupBy(e => Text(e.Row, "asset_id"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Min(e => Number(e.Row, "meter")), StringComparer.Ordinal);
        var machines = root.GetProperty("assets").EnumerateArray().Select(a => new HistoryMachine(
            Text(a, "id"), Text(a, "site_id"), Text(a, "code"), Text(a, "type"), Number(a, "tank_capacity_litres"), firstMeter.GetValueOrDefault(Text(a, "id")))).ToList();
        var trucks = root.GetProperty("trucks").EnumerateArray().Select(t => new HistoryTruck(
            Text(t, "id"), Text(t, "plate"), t.GetProperty("tare_kg").GetDecimal(), t.GetProperty("max_payload_kg").GetDecimal(), Text(t, "axles"))).ToList();
        return new DemoHistory(storages, machines, events, start.AddDays(shift)) { Trucks = trucks };
    }

    public static string Text(JsonElement row, string name) => row.GetProperty(name).GetString()!;

    public static decimal Number(JsonElement row, string name) => decimal.Parse(Text(row, name), CultureInfo.InvariantCulture);

    private static HistoryStorage Storage(JsonElement row) => new(
        Text(row, "id"), Text(row, "site_id"), Text(row, "kind"), Number(row, "capacity_litres"),
        string.Join('\n', row.GetProperty("calibration").EnumerateArray().Select(p => $"{p[0].GetString()};{p[1].GetString()}")), Number(row, "opening_dip_cm"));

    private static HistoryEvent Event(string list, JsonElement row, Dictionary<string, string> siteOf, int shift) =>
        new(row.GetProperty("at").GetDateTimeOffset().AddDays(shift), row.TryGetProperty("site_id", out var site) ? site.GetString()! : siteOf[Text(row, "storage_id")], list, row);
}
