using System.Text.Json;
using System.Text.Json.Nodes;

namespace Karry.Host.Demo;

/// <summary>An outbound ticket as the weighbridge desk signs it (ADR-0044 §3): two manual passes, each with its indicator photo.</summary>
internal static class DemoTicketRecords
{
    public static DemoRecord Ticket(DemoRecordContext who, HistoryEvent e, DemoDesk desk)
    {
        var id = DemoHistory.Text(e.Row, "id");
        var (first, second) = (e.Row.GetProperty("first_pass"), e.Row.GetProperty("second_pass"));
        // The event's time is the second pass, moved to the demo's dates; the first pass keeps its distance from it.
        var firstAt = e.At - (second.GetProperty("at").GetDateTimeOffset() - first.GetProperty("at").GetDateTimeOffset());
        var photos = new[] { who.Tablet.Photo(id + "-first"), who.Tablet.Photo(id + "-second") };
        var record = new JsonObject
        {
            ["ticketId"] = id,
            ["number"] = desk.FirstNumber + e.Row.GetProperty("number").GetInt32() - 1,
            ["direction"] = "outbound",
            ["truckId"] = desk.Trucks[DemoHistory.Text(e.Row, "truck_id")].ToString("D"),
            ["productId"] = desk.Product.ToString("D"),
            ["firstPass"] = Pass(first, firstAt, photos[0]),
            ["secondPass"] = Pass(second, e.At, photos[1]),
        };
        var weighmaster = who.Weighmaster ?? throw new InvalidOperationException("Demo ticket: the site has no weighmaster.");
        return new DemoRecord(record, "weighbridge.scale_ticket", "ticketId", weighmaster) { At = e.At, Photos = photos };
    }

    private static JsonObject Pass(JsonElement pass, DateTimeOffset at, string photo) =>
        new() { ["kg"] = pass.GetProperty("kg").GetInt32(), ["at"] = DemoRecords.Instant(at), ["source"] = "manual", ["photo"] = photo };
}
