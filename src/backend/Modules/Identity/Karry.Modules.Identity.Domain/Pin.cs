using System.Globalization;
using System.Security.Cryptography;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Domain;

/// <summary>
/// The PIN of a field user (US-P1-IAM-03 AC2): 6 digits, not trivially guessable, stored only as a salted
/// PBKDF2-HMAC-SHA256 hash (600 000 iterations, OWASP 2023). The tablet unlock that uses it offline arrives in P1.15;
/// its brute-force protection is the device lockout there, not the hash alone (a 6-digit space is small).
/// </summary>
public static class Pin
{
    public const int Length = 6;
    public const int Iterations = 600_000;

    private const string Scheme = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static Result<string> Hash(string? pin)
    {
        if (pin is not { Length: Length } || !pin.All(char.IsAsciiDigit))
        {
            return Error.Validation("identity.pin_invalid", $"The PIN must be exactly {Length} digits.");
        }

        if (IsTrivial(pin))
        {
            return Error.Validation("identity.pin_too_simple", "The PIN cannot be a repeated digit or a run such as 123456.");
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return string.Create(CultureInfo.InvariantCulture, $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    /// <summary>Constant-time check of <paramref name="pin"/> against a stored hash; false for any malformed hash.</summary>
    public static bool Verify(string? pin, string? stored)
    {
        if (pin is null || Parse(stored) is not { } hash)
        {
            return false;
        }

        try
        {
            var expected = Convert.FromBase64String(hash.Hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(pin, Convert.FromBase64String(hash.Salt), hash.Iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// What a tablet needs to check this PIN offline without ever holding the hash (ADR-0028 §4): the hash's salt and
    /// iterations, and <c>HMAC-SHA256(pinKey, hash)</c> with the tablet's own key. Null for a malformed hash.
    /// </summary>
    public static PinVerifier? Verifier(string? stored, byte[] pinKey)
    {
        ArgumentNullException.ThrowIfNull(pinKey);
        if (Parse(stored) is not { } parsed)
        {
            return null;
        }

        try
        {
            var hash = Convert.FromBase64String(parsed.Hash);
            _ = Convert.FromBase64String(parsed.Salt);
            return new PinVerifier(parsed.Salt, parsed.Iterations, Convert.ToBase64String(HMACSHA256.HashData(pinKey, hash)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A stored hash's parts (base64 salt and hash, as stored); null unless it is <c>scheme$iterations$salt$hash</c> with at least one iteration.</summary>
    private sealed record StoredHash(int Iterations, string Salt, string Hash);

    private static StoredHash? Parse(string? stored)
    {
        var parts = (stored ?? string.Empty).Split('$');
        if (parts.Length != 4 || parts[0] != Scheme)
        {
            return null;
        }

        return int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) && iterations >= 1
            ? new StoredHash(iterations, parts[2], parts[3])
            : null;
    }

    private static bool IsTrivial(string pin)
    {
        var steps = pin.Zip(pin.Skip(1), (a, b) => b - a).Distinct().ToList();
        return steps is [0] or [1] or [-1];
    }
}

/// <summary>A field user's PIN as a tablet checks it offline: base64 salt, iterations, base64 verifier (ADR-0028 §4).</summary>
public sealed record PinVerifier(string Salt, int Iterations, string Verifier);
