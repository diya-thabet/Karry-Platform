using System.Text.Json.Nodes;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The signed records of a segment's start and end.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private static JsonObject Record(Guid root, DateTimeOffset startedAt, string startValue) => new()
    {
        ["rootId"] = root.ToString(),
        ["version"] = 1,
        ["assetId"] = Asset.ToString(),
        ["meterId"] = HourMeter.ToString(),
        ["startedAt"] = startedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        ["startValue"] = startValue,
        ["fuelStartPercent"] = 75,
        ["startPhoto"] = Photo,
    };

    /// <summary>What a start command may change from the ordinary one: the operator's own, on the hour meter, with a fresh captured photo.</summary>
    private sealed record StartOptions
    {
        public Guid? Meter { get; init; }

        public Guid? Previous { get; init; }

        public string? Remarks { get; init; }

        public Guid? Signer { get; init; }

        public Guid? Asset { get; init; }

        public string? Photo { get; init; }

        public bool Captured { get; init; } = true;

        public JsonObject? Geo { get; init; }

        public string? DeviceTime { get; init; }
    }

    /// <summary>What an end command may change from the ordinary one: no stoppages, a fresh captured photo.</summary>
    private sealed record EndOptions
    {
        /// <summary>The version the end records (2: the version every start makes).</summary>
        public int Version { get; init; } = 2;

        public string? Stoppages { get; init; }

        public JsonObject? Geo { get; init; }

        public string? Photo { get; init; }

        public bool Captured { get; init; } = true;

        public string? DeviceTime { get; init; }
    }

    private JsonObject Start(Guid root, DateTimeOffset startedAt, string startValue, StartOptions? options = null)
    {
        options ??= new StartOptions();
        var record = Record(root, startedAt, startValue);
        record["assetId"] = (options.Asset ?? Asset).ToString();
        record["meterId"] = (options.Meter ?? HourMeter).ToString();
        record["startPhoto"] = options.Photo ?? NextPhoto();
        if (options.Previous is { } id)
        {
            record["previousRootId"] = id.ToString();
        }

        if (options.Remarks is not null)
        {
            record["remarks"] = options.Remarks;
        }

        return Captured(Signed(record, 1, new SignedContext(options.Signer, options.Geo, options.DeviceTime)), record["startPhoto"]!.GetValue<string>(), options.Captured);
    }

    private JsonObject End(Guid root, DateTimeOffset endedAt, string endValue, EndOptions? options = null)
    {
        options ??= new EndOptions();
        var version = options.Version;
        var endPhoto = options.Photo ?? NextPhoto();
        var record = new JsonObject
        {
            ["rootId"] = root.ToString(),
            ["version"] = version,
            ["endedAt"] = endedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            ["endValue"] = endValue,
            ["fuelEndPercent"] = 40,
            ["endPhoto"] = endPhoto,
        };
        if (options.Stoppages is not null)
        {
            record["stoppages"] = JsonNode.Parse(options.Stoppages);
        }

        return Captured(Signed(record, version, new SignedContext(Geo: options.Geo, DeviceTime: options.DeviceTime)), endPhoto, options.Captured);
    }
}
