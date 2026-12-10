using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The tablet and its key.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    /// <summary>The tablet's key (Identity's device directory in the host).</summary>
    private sealed class Devices : IDeviceDirectory, IDisposable
    {
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public string Sign(JsonObject envelope)
        {
            using var document = JsonDocument.Parse(envelope.ToJsonString());
            return Base64Url.EncodeToString(key.SignData(SignatureEnvelopes.Canonical(document.RootElement), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }

        public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken)
        {
            var parameters = key.ExportParameters(false);
            return Task.FromResult(deviceId == Device ? new DeviceKey(deviceId, Guid.Empty, parameters.Q.X!, parameters.Q.Y!, false) : null);
        }

        public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) => Task.FromResult(true);

        public void Dispose() => key.Dispose();
    }
}
