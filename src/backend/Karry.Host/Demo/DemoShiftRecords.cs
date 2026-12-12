using System.Text.Json.Nodes;

namespace Karry.Host.Demo;

/// <summary>The start and the end of a machine's day shift, as the field app signs them (ADR-0034 §5).</summary>
internal static class DemoShiftRecords
{
    private const string Type = "fieldops.shift_entry";

    public static DemoRecord Start(DemoRecordContext who, HistoryEvent e, DemoIds ids)
    {
        var (asset, meter) = ids.Machines[DemoHistory.Text(e.Row, "asset_id")];
        var photo = who.Tablet.Photo(DemoHistory.Text(e.Row, "root_id") + "-start");
        var record = new JsonObject
        {
            ["rootId"] = DemoHistory.Text(e.Row, "root_id"),
            ["version"] = 1,
            ["assetId"] = asset.ToString("D"),
            ["meterId"] = meter.ToString("D"),
            ["startedAt"] = DemoRecords.Instant(e.At),
            ["startValue"] = DemoHistory.Text(e.Row, "value"),
            ["fuelStartPercent"] = e.Row.GetProperty("fuel").GetInt32(),
            ["startPhoto"] = photo,
        };
        return new DemoRecord(record, Type, "rootId", Operator(who, e)) { At = e.At, Photos = [photo] };
    }

    public static DemoRecord End(DemoRecordContext who, HistoryEvent e, DemoIds ids)
    {
        var photo = who.Tablet.Photo(DemoHistory.Text(e.Row, "root_id") + "-end");
        var record = new JsonObject
        {
            ["rootId"] = DemoHistory.Text(e.Row, "root_id"),
            ["version"] = 2,
            ["endedAt"] = DemoRecords.Instant(e.At),
            ["endValue"] = DemoHistory.Text(e.Row, "value"),
            ["fuelEndPercent"] = e.Row.GetProperty("fuel").GetInt32(),
            ["endPhoto"] = photo,
        };
        return new DemoRecord(record, Type, "rootId", Operator(who, e)) { At = e.At, Version = 2, Photos = [photo] };
    }

    /// <summary>The site's two people take the machines on shift that day.</summary>
    private static DemoSigner Operator(DemoRecordContext who, HistoryEvent e) => e.Row.GetProperty("operator").GetInt32() == 0 ? who.Attendant : who.Receiver;
}
