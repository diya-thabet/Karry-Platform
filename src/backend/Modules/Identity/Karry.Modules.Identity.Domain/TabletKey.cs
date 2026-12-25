using System.Security.Cryptography;
using System.Text;

namespace Karry.Modules.Identity.Domain;

/// <summary>
/// The key a tablet presents to enrol: the P-256 point (x, y) and its proof of possession, a signature over
/// <c>karry-enroll:&lt;code as typed&gt;</c> (<paramref name="TypedCode"/>).
/// </summary>
public sealed record TabletKey(string TypedCode, byte[] X, byte[] Y, byte[] Proof)
{
    /// <summary>Two 32-byte coordinates (P-256).</summary>
    private bool IsPoint() => X is { Length: 32 } && Y is { Length: 32 };

    /// <summary>The proof is the signature of the code by the private half of this key.</summary>
    public bool IsProven()
    {
        if (!IsPoint() || Proof is not { Length: 64 })
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = X, Y = Y } });
            return key.VerifyData(Encoding.UTF8.GetBytes($"karry-enroll:{TypedCode}"), Proof, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception exception) when (exception is CryptographicException or NotSupportedException)
        {
            // Not a point of the curve: OpenSSL (Linux) throws CryptographicException, Windows CNG
            // PlatformNotSupportedException ("the curve or its parameters are not valid").
            return false;
        }
    }
}
