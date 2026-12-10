using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The envelope, signature and captures around a record.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private static int photos;

    /// <summary>A photo no other entry of the test uses (the photo rules, RULE-FO-05/06, stay out of the way).</summary>
    private static string NextPhoto() => "sha256:" + Interlocked.Increment(ref photos).ToString("x64", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The capture record of the command's photo, as the tablet sends it beside the signed record (ADR-0032 §5).</summary>
    private static JsonObject Captured(JsonObject payload, string photo, bool captured)
    {
        if (captured)
        {
            payload["captures"] = new JsonArray(new JsonObject
            {
                ["sha256"] = photo["sha256:".Length..],
                ["capturedAt"] = "2026-11-09T06:00:00Z",
                ["deviceId"] = "d",
                ["appVersion"] = "1",
                ["width"] = 1600,
                ["height"] = 1200,
            });
        }

        return payload;
    }

    /// <summary>Who signed (else the operator), where the tablet was and its clock when signing (else the ordinary ones).</summary>
    private sealed record SignedContext(Guid? Signer = null, JsonObject? Geo = null, string? DeviceTime = null);

    /// <summary>The command payload: the record, an envelope naming it, and the tablet's signature over the envelope.</summary>
    private JsonObject Signed(JsonObject record, int version, SignedContext? context = null)
    {
        var (signer, geo, deviceTime) = context ?? new SignedContext();
        using var recordDocument = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = ShiftEntryRules.RecordType,
            ["recordId"] = record["rootId"]!.GetValue<string>(),
            ["recordVersion"] = version,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(recordDocument.RootElement),
            ["signer"] = new JsonObject { ["userId"] = (signer ?? Operator).ToString(), ["role"] = "operator", ["deviceId"] = Device.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = deviceTime ?? "2026-11-09T06:02:11.250+00:00", ["appVersion"] = "1.4.0" },
        };
        if (geo is not null)
        {
            envelope["context"]!["geo"] = geo;
        }

        return new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = devices.Sign(envelope) };
    }
}
