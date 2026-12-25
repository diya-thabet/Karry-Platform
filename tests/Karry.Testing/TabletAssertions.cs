using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Karry.Testing;

/// <summary>The assertion a <see cref="TestTablet"/> signs for each request (ADR-0028 §3), as it should be or changed by a test.</summary>
public static class TabletAssertions
{
    /// <summary>
    /// A compact JWS ES256 for one request, issued now by the given clock unless <paramref name="changed"/> says
    /// otherwise, to try what an attacker would (it is still signed by this tablet's key).
    /// </summary>
    public static string Assertion(this TestTablet tablet, string method, string path, AssertionChange? changed = null)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        var change = changed ?? new AssertionChange();
        var iat = change.IssuedAt ?? tablet.Now;
        var protectedHeader = Part(change.Header ?? new { alg = "ES256", typ = "karry-device+jwt", kid = tablet.Id.ToString("D") });
        var payload = Part(new
        {
            tid = (change.Tenant ?? tablet.Tenant).ToString("D"),
            iat = iat.ToUnixTimeSeconds(),
            exp = (iat + (change.Lifetime ?? TimeSpan.FromMinutes(5))).ToUnixTimeSeconds(),
            jti = Guid.NewGuid().ToString("N"),
            htm = method,
            htu = path,
        });
        return $"{protectedHeader}.{payload}.{tablet.Key.Sign(Encoding.ASCII.GetBytes($"{protectedHeader}.{payload}"))}";
    }

    /// <summary>The same assertion with its signature in DER form (what most libraries emit), instead of JWS's fixed 64 bytes.</summary>
    public static string DerAssertion(this TestTablet tablet, string method, string path)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        var parts = tablet.Assertion(method, path).Split('.');
        return $"{parts[0]}.{parts[1]}.{tablet.Key.Sign(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), DSASignatureFormat.Rfc3279DerSequence)}";
    }

    private static string Part(object value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
}
