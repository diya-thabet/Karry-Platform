using System.Text;
using System.Text.Json;

namespace Karry.SharedKernel.Canonical;

/// <summary>
/// JSON Canonicalization Scheme, RFC 8785 (US-P1-AUD-01 AC4): one exact byte sequence per JSON value, so a hash or a
/// signature over it is reproducible by any party (the server, the field app in TypeScript, an external auditor).
/// <list type="bullet">
/// <item>Object members sorted by the UTF-16 code units of their names; no whitespace.</item>
/// <item>Strings escaped as ECMAScript <c>JSON.stringify</c> does (only <c>"</c>, <c>\</c> and control characters).</item>
/// <item>Numbers serialized as ECMAScript <c>Number.prototype.toString</c> serializes an IEEE-754 double.</item>
/// </list>
/// Always rejected (I-JSON, RFC 7493): duplicate member names and lone surrogates. With <c>strictNumbers</c> (the default,
/// used by the ledger) numbers that a double cannot represent exactly are rejected too (e.g. 0.1 written with 20
/// digits, integers above 2^53), because the canonical form would silently change the value: exact decimals such as
/// money must travel as strings. <c>strictNumbers: false</c> is plain RFC 8785 (for interoperability vectors).
/// </summary>
public static class JsonCanonicalizer
{
    /// <summary>Canonical UTF-8 bytes of the JSON text.</summary>
    /// <exception cref="FormatException">Invalid JSON, or a value outside I-JSON (see type remarks).</exception>
    public static byte[] Canonicalize(string json, bool strictNumbers = true)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            return Canonicalize(document.RootElement, strictNumbers);
        }
    }

    public static byte[] Canonicalize(JsonElement element, bool strictNumbers = true)
    {
        var builder = new StringBuilder();
        try
        {
            Write(builder, element, strictNumbers);
        }
        catch (InvalidOperationException ex)
        {
            // System.Text.Json refuses to decode an escaped lone surrogate into a string.
            throw new FormatException($"Lone surrogate or invalid string (I-JSON requires valid Unicode): {ex.Message}", ex);
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>Canonical text (convenience for tests and logs; hash the bytes of <see cref="Canonicalize(string, bool)"/>).</summary>
    public static string CanonicalText(string json, bool strictNumbers = true) => Encoding.UTF8.GetString(Canonicalize(json, strictNumbers));

    private static void Write(StringBuilder output, JsonElement element, bool strict)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(output, element, strict);
                break;
            case JsonValueKind.Array:
                WriteArray(output, element, strict);
                break;
            case JsonValueKind.String:
                CanonicalString.Write(output, element.GetString()!);
                break;
            case JsonValueKind.Number:
                output.Append(CanonicalNumber.Serialize(element.GetRawText(), strict));
                break;
            default:
                output.Append(Literal(element.ValueKind));
                break;
        }
    }

    private static string Literal(JsonValueKind kind) => kind switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => throw new FormatException($"Unexpected JSON value kind {kind}."),
    };

    private static void WriteArray(StringBuilder output, JsonElement element, bool strict)
    {
        output.Append('[');
        var first = true;
        foreach (var item in element.EnumerateArray())
        {
            if (!first)
            {
                output.Append(',');
            }

            first = false;
            Write(output, item, strict);
        }

        output.Append(']');
    }

    private static void WriteObject(StringBuilder output, JsonElement element, bool strict)
    {
        var members = element.EnumerateObject().Select(p => (p.Name, p.Value)).ToList();
        // Ordinal comparison of .NET strings is the comparison of their UTF-16 code units, as RFC 8785 §3.2.3 requires.
        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        output.Append('{');
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
            {
                if (string.Equals(members[i].Name, members[i - 1].Name, StringComparison.Ordinal))
                {
                    throw new FormatException($"Duplicate member name '{members[i].Name}' (I-JSON forbids it: which one would be hashed?).");
                }

                output.Append(',');
            }

            CanonicalString.Write(output, members[i].Name);
            output.Append(':');
            Write(output, members[i].Value, strict);
        }

        output.Append('}');
    }
}
