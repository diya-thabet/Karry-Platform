using System.Buffers.Text;
using System.Security.Cryptography;

namespace Karry.Testing;

/// <summary>The P-256 key a tablet makes for itself and never gives away (ADR-0028 §2).</summary>
public sealed class TabletSigningKey : IDisposable
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public (byte[] X, byte[] Y) PublicKey
    {
        get
        {
            var point = key.ExportParameters(false).Q;
            return (point.X!, point.Y!);
        }
    }

    /// <summary>ES256, base64url: JWS's fixed 64 bytes unless another form is asked for.</summary>
    public string Sign(byte[] data, DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation) =>
        Base64Url.EncodeToString(key.SignData(data, HashAlgorithmName.SHA256, format));

    public void Dispose() => key.Dispose();
}
