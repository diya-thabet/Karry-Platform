using System.Security.Cryptography;
using System.Text;

namespace Karry.Modules.Identity.Domain;

/// <summary>
/// The code a tablet types or scans to enrol (ADR-0028 §2): 80 random bits as 16 Crockford base-32 characters,
/// shown as <c>XXXX-XXXX-XXXX-XXXX</c>. Typing is forgiving: case, dashes and spaces are ignored and the letters
/// people confuse with digits (O, I, L) read as those digits. Only the SHA-256 of the normalized code is stored.
/// </summary>
public static class EnrollmentCode
{
    public const int Length = 16;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string New()
    {
        Span<byte> random = stackalloc byte[10];
        RandomNumberGenerator.Fill(random);
        var bits = new System.Numerics.BigInteger(random, isUnsigned: true, isBigEndian: true);
        var code = new StringBuilder(Length + 3);
        for (var i = Length - 1; i >= 0; i--)
        {
            code.Append(Alphabet[(int)((bits >> (5 * i)) & 31)]);
            if (i is 12 or 8 or 4)
            {
                code.Append('-');
            }
        }

        return code.ToString();
    }

    /// <summary>The code as compared (16 characters of the alphabet), or null when what was typed cannot be one.</summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null)
        {
            return null;
        }

        var code = new StringBuilder(Length);
        foreach (var read in typed.ToUpperInvariant().Select(AsTyped).Where(c => c != Separator))
        {
            if (!Fits(code, read))
            {
                return null;
            }

            code.Append(read);
        }

        return code.Length == Length ? code.ToString() : null;
    }

    private const char Separator = '\0';

    /// <summary>A typed character as the code reads it: O is 0, I and L are 1, hyphens and spaces separate.</summary>
    private static char AsTyped(char c) => c switch
    {
        'O' => '0',
        'I' or 'L' => '1',
        '-' or ' ' => Separator,
        _ => c,
    };

    /// <summary>A character of the alphabet, while the code is not full.</summary>
    private static bool Fits(StringBuilder code, char read) => Alphabet.Contains(read, StringComparison.Ordinal) && code.Length < Length;

    public static string Hash(string normalized) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(normalized)));
}
