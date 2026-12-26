using System.Globalization;

namespace Karry.SharedKernel.Canonical;

/// <summary>Numbers as ECMAScript writes an IEEE-754 double (RFC 8785 §3.2.2.3).</summary>
internal static class CanonicalNumber
{
    /// <summary>ECMAScript Number::toString (ECMA-262 §6.1.6.1.20) of the double nearest to <paramref name="raw"/>.</summary>
    public static string Serialize(string raw, bool strict = true)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            throw new FormatException($"Number '{raw}' is outside the IEEE-754 double range.");
        }

        if (value == 0)
        {
            return "0"; // also -0
        }

        // Shortest digits that round-trip ("R" is shortest round-trip since .NET Core 3.0): d1d2…dk × 10^(n-k).
        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        var negative = shortest.StartsWith('-');
        var (digits, n) = DigitsAndExponent(negative ? shortest[1..] : shortest);
        if (strict)
        {
            RejectInexact(raw, value);
        }

        var text = Format(digits, n);
        return negative ? "-" + text : text;
    }

    /// <summary>The digits d1…dk placed for 10^(n-k), as ECMA-262 §6.1.6.1.20 steps 6-10 write them.</summary>
    private static string Format(string digits, int n)
    {
        var k = digits.Length;
        return n switch
        {
            _ when k <= n && n <= 21 => digits + new string('0', n - k),
            _ when 0 < n && n <= 21 => digits[..n] + "." + digits[n..],
            _ when -6 < n && n <= 0 => "0." + new string('0', -n) + digits,
            _ => Exponential(digits, n),
        };
    }

    private static string Exponential(string digits, int n)
    {
        var fraction = digits.Length > 1 ? "." + digits[1..] : string.Empty;
        var sign = n - 1 >= 0 ? "+" : "-";
        return digits[..1] + fraction + "e" + sign + Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"4.5E-05" → ("45", -4): value = 0.45 × 10^-4, i.e. n is the position of the decimal point.</summary>
    private static (string Digits, int N) DigitsAndExponent(string shortest)
    {
        var exponentAt = shortest.IndexOfAny(['E', 'e']);
        var mantissa = exponentAt < 0 ? shortest : shortest[..exponentAt];
        var exponent = exponentAt < 0 ? 0 : int.Parse(shortest[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var integerPart = point < 0 ? mantissa : mantissa[..point];
        var allDigits = mantissa.Replace(".", string.Empty, StringComparison.Ordinal);
        var n = integerPart.Length + exponent;
        var leadingZeros = allDigits.Length - allDigits.TrimStart('0').Length;
        var digits = allDigits.Trim('0');
        return (digits, n - leadingZeros);
    }

    /// <summary>The text must denote exactly the double it parses to; otherwise the canonical form would silently change the value.</summary>
    private static void RejectInexact(string raw, double value)
    {
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var written))
        {
            return; // beyond decimal's range (|x| > 7.9e28 or tiny): exactness is judged by the double alone
        }

        var asDouble = value.ToString("R", CultureInfo.InvariantCulture);
        if (!decimal.TryParse(asDouble, NumberStyles.Float, CultureInfo.InvariantCulture, out var represented) || represented != written)
        {
            throw new FormatException($"Number '{raw}' is not exactly representable as a double (canonical {asDouble}); send exact decimals as strings.");
        }
    }
}
