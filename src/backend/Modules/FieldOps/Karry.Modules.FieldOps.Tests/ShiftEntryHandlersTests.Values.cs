using System.Text.Json.Nodes;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>How a tablet writes a number, a position and its clock.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private static string Text(decimal value) => value.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Geo(double lat, double lon, double accuracy) => new() { ["lat"] = lat, ["lon"] = lon, ["acc"] = accuracy };

    /// <summary>The tablet's clock offset as it knew it when signing (server − tablet), beside the signed record.</summary>
    private static JsonObject WithClock(JsonObject payload, long offsetMs)
    {
        payload["clock"] = new JsonObject { ["offsetMs"] = offsetMs };
        return payload;
    }

    private static string DeviceTime(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
}
