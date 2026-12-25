using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Karry.Modules.Assets.Domain;

/// <summary>
/// What an asset's QR label encodes (ADR-0026): <c>KRY1:</c> and a 128-bit random token in base32 (26 characters). It
/// says nothing about the asset or the company; it resolves only inside the company's register.
/// </summary>
public static partial class AssetLabels
{
    public const string Prefix = "KRY1:";
    public const int TokenLength = 26;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Text(string token) => Prefix + token;

    /// <summary>The token of a scanned label (with or without the prefix, any case), or null when it cannot be one.</summary>
    public static string? Token(string? label)
    {
        var text = label?.Trim().ToUpperInvariant();
        if (text is not null && text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            text = text[Prefix.Length..];
        }

        return text is not null && TokenPattern().IsMatch(text) ? text : null;
    }

    public static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var token = new char[TokenLength];
        int buffer = 0, bits = 0, i = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                token[i++] = Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }

        token[i] = Alphabet[(buffer << (5 - bits)) & 31];
        return new string(token);
    }

    [GeneratedRegex("^[A-Z2-7]{26}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();
}
