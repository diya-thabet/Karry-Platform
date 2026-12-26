using System.Globalization;
using System.Text;

namespace Karry.SharedKernel.Canonical;

/// <summary>
/// Strings as ECMAScript <c>JSON.stringify</c> writes them (RFC 8785 §3.2.2.2): the two-character escapes,
/// <c>\u00xx</c> for the other control characters, everything else as it is.
/// </summary>
internal static class CanonicalString
{
    /// <summary>The escape of each character that has one, by its code; null for a character written as it is.</summary>
    private static readonly string?[] Escapes = BuildEscapes();

    public static void Write(StringBuilder output, string value)
    {
        output.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (IsSurrogatePair(value, i))
            {
                output.Append(c).Append(value[++i]);
                continue;
            }

            if (char.IsSurrogate(c))
            {
                throw new FormatException("Lone surrogate in a string (I-JSON requires valid Unicode).");
            }

            if (c < Escapes.Length && Escapes[c] is { } escape)
            {
                output.Append(escape);
            }
            else
            {
                output.Append(c);
            }
        }

        output.Append('"');
    }

    /// <summary>A high surrogate followed by a low one: one code point, written as it is.</summary>
    private static bool IsSurrogatePair(string value, int i)
    {
        if (!char.IsHighSurrogate(value[i]) || i + 1 >= value.Length)
        {
            return false;
        }

        return char.IsLowSurrogate(value[i + 1]);
    }

    private static string?[] BuildEscapes()
    {
        var escapes = new string?['\\' + 1];
        for (var code = 0; code < 0x20; code++)
        {
            escapes[code] = "\\u" + code.ToString("x4", CultureInfo.InvariantCulture);
        }

        foreach (var (character, escape) in new[] { ('"', "\\\""), ('\\', "\\\\"), ('\b', "\\b"), ('\f', "\\f"), ('\n', "\\n"), ('\r', "\\r"), ('\t', "\\t") })
        {
            escapes[character] = escape;
        }

        return escapes;
    }
}
