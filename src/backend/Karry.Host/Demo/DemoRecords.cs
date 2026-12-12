using System.Text.Json.Nodes;

namespace Karry.Host.Demo;

/// <summary>Who signs at a site, and on which tablet.</summary>
internal sealed record DemoRecordContext(DemoTablet Tablet, DemoSigner Attendant, DemoSigner Receiver)
{
    /// <summary>Who issues the tickets, at the site that has the weighbridge.</summary>
    public DemoSigner? Weighmaster { get; init; }
}

/// <summary>The server's IDs of what the history calls by other IDs.</summary>
internal sealed record DemoIds(IReadOnlyDictionary<string, Guid> Storages, IReadOnlyDictionary<string, (Guid Asset, Guid Meter)> Machines)
{
    /// <summary>The weighbridge's trucks, product and number block.</summary>
    public required DemoDesk Desk { get; init; }
}

/// <summary>A row of the history as the record a tablet signs (the field app's own shapes).</summary>
internal static class DemoRecords
{
    public static DemoRecord Of(DemoRecordContext who, HistoryEvent e, DemoIds ids, Dictionary<string, decimal> totalizers) => e.Kind switch
    {
        "dips" => Dip(who, e, ids),
        "deliveries" => Delivery(who, e, ids),
        "dispenses" => Dispense(who, e, ids, totalizers),
        "shiftStarts" => DemoShiftRecords.Start(who, e, ids),
        "shiftEnds" => DemoShiftRecords.End(who, e, ids),
        _ => DemoTicketRecords.Ticket(who, e, ids.Desk),
    };

    private static DemoRecord Dip(DemoRecordContext who, HistoryEvent e, DemoIds ids)
    {
        var photo = who.Tablet.Photo(DemoHistory.Text(e.Row, "id") + "-dip");
        var record = new JsonObject
        {
            ["dipId"] = DemoHistory.Text(e.Row, "id"),
            ["storageId"] = ids.Storages[DemoHistory.Text(e.Row, "storage_id")].ToString("D"),
            ["dipMm"] = Millimetres(e.Row, "dip_cm"),
            ["at"] = Instant(e.At),
            ["photo"] = photo,
        };
        return new DemoRecord(record, "fuel.dip", "dipId", who.Attendant) { At = e.At, Photos = [photo] };
    }

    private static DemoRecord Delivery(DemoRecordContext who, HistoryEvent e, DemoIds ids)
    {
        var photo = who.Tablet.Photo(DemoHistory.Text(e.Row, "id") + "-note");
        var record = new JsonObject
        {
            ["deliveryId"] = DemoHistory.Text(e.Row, "id"),
            ["storageId"] = ids.Storages[DemoHistory.Text(e.Row, "storage_id")].ToString("D"),
            ["supplier"] = DemoHistory.Text(e.Row, "supplier"),
            ["noteNumber"] = DemoHistory.Text(e.Row, "delivery_note"),
            ["orderedLitres"] = DemoHistory.Number(e.Row, "ordered_litres"),
            ["deliveredLitres"] = DemoHistory.Number(e.Row, "delivered_litres"),
            ["dipBeforeMm"] = Millimetres(e.Row, "dip_before_cm"),
            ["dipAfterMm"] = Millimetres(e.Row, "dip_after_cm"),
            ["at"] = Instant(e.At),
            ["notePhoto"] = photo,
        };
        return new DemoRecord(record, "fuel.delivery", "deliveryId", who.Attendant) { At = e.At, Photos = [photo] };
    }

    private static DemoRecord Dispense(DemoRecordContext who, HistoryEvent e, DemoIds ids, Dictionary<string, decimal> totalizers)
    {
        var id = DemoHistory.Text(e.Row, "id");
        var (storage, litres) = (DemoHistory.Text(e.Row, "storage_id"), DemoHistory.Number(e.Row, "litres"));
        var (before, after) = (totalizers[storage], totalizers[storage] + litres);
        totalizers[storage] = after;
        var (asset, meter) = ids.Machines[DemoHistory.Text(e.Row, "asset_id")];
        var photos = new[] { who.Tablet.Photo(id + "-before"), who.Tablet.Photo(id + "-after") };
        var record = new JsonObject
        {
            ["dispenseId"] = id,
            ["storageId"] = ids.Storages[storage].ToString("D"),
            ["assetId"] = asset.ToString("D"),
            ["litres"] = litres,
            ["totalizerBefore"] = before,
            ["totalizerAfter"] = after,
            ["meterId"] = meter.ToString("D"),
            ["meterReading"] = DemoHistory.Number(e.Row, "meter"),
            ["at"] = Instant(e.At),
            ["totalizerBeforePhoto"] = photos[0],
            ["totalizerAfterPhoto"] = photos[1],
        };
        return new DemoRecord(record, "fuel.dispense", "dispenseId", who.Attendant) { At = e.At, Photos = photos, Receiver = who.Receiver };
    }

    internal static int Millimetres(System.Text.Json.JsonElement row, string name) => (int)(DemoHistory.Number(row, name) * 10m);

    internal static string Instant(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
