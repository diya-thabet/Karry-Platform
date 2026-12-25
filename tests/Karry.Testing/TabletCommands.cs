using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.SharedKernel.Canonical;

namespace Karry.Testing;

/// <summary>What a <see cref="TestTablet"/> signs of its work: the commands of its outbox and signature envelopes.</summary>
public static class TabletCommands
{
    /// <summary>
    /// A command as the field app's outbox holds it (ADR-0028 §6): <c>signature</c> is ES256 over the RFC 8785 form of
    /// the other members. A new UUIDv7 unless <paramref name="commandId"/> is given; device time is now.
    /// </summary>
    public static JsonObject Command(this TestTablet tablet, long sequence, object payload, Guid? commandId = null)
    {
        var command = Unsigned(tablet, "test.item_recorded.v1", sequence, payload);
        if (commandId is { } id)
        {
            command["commandId"] = id.ToString("D");
        }

        return Signed(tablet, command);
    }

    /// <summary>A command of another type, otherwise as <see cref="Command"/> makes it.</summary>
    public static JsonObject CommandOf(this TestTablet tablet, string type, long sequence, object payload) =>
        Signed(tablet, Unsigned(tablet, type, sequence, payload));

    /// <summary>
    /// The tablet's ES256 signature over a signature envelope (ADR-0033): IEEE P1363, base64url, over the RFC 8785 form;
    /// what the field app puts in a command's <c>deviceSignature</c>.
    /// </summary>
    public static string SignEnvelope(this TestTablet tablet, JsonObject envelope)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        ArgumentNullException.ThrowIfNull(envelope);
        return tablet.Key.Sign(JsonCanonicalizer.Canonicalize(envelope.ToJsonString()));
    }

    private static JsonObject Unsigned(TestTablet tablet, string type, long sequence, object payload)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        return new JsonObject
        {
            ["commandId"] = Guid.CreateVersion7(tablet.Now).ToString("D"),
            ["sequence"] = sequence,
            ["type"] = type,
            ["payload"] = JsonSerializer.SerializeToNode(payload),
            ["deviceTime"] = tablet.Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    private static JsonObject Signed(TestTablet tablet, JsonObject command)
    {
        command["signature"] = tablet.Key.Sign(JsonCanonicalizer.Canonicalize(command.ToJsonString()));
        return command;
    }
}
