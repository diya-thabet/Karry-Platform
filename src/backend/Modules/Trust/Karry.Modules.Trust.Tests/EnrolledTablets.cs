using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.BuildingBlocks.Devices;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Trust.Tests;

/// <summary>An envelope with its tablet's signature.</summary>
internal sealed record SignedEnvelope(JsonElement Envelope, string Signature);

/// <summary>The enrolled tablets' public keys (Identity's directory in the host).</summary>
internal sealed class EnrolledTablets : IDeviceDirectory
{
    private readonly Dictionary<Guid, ECParameters> privateKeys = [];

    /// <summary>The envelope signed by the tablet's key, made on first use: the tablet is enrolled from then on.</summary>
    public SignedEnvelope Sign(Guid device, JsonElement envelope)
    {
        if (!privateKeys.TryGetValue(device, out var parameters))
        {
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            parameters = fresh.ExportParameters(true);
            privateKeys[device] = parameters;
            Keys[device] = (parameters.Q.X!, parameters.Q.Y!);
        }

        using var key = ECDsa.Create(parameters);
        var signature = key.SignData(SignatureEnvelopes.Canonical(envelope), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new SignedEnvelope(envelope, Base64Url.EncodeToString(signature));
    }

    public Dictionary<Guid, (byte[] X, byte[] Y)> Keys { get; } = [];

    public HashSet<Guid> Revoked { get; } = [];

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult(Keys.TryGetValue(deviceId, out var key) ? new DeviceKey(deviceId, Guid.Empty, new ECPoint { X = key.X, Y = key.Y }, Revoked.Contains(deviceId)) : null);

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(true);
}
