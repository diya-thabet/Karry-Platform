using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The other modules' answers, and the tablet's key.</summary>
public sealed partial class ChecklistSubmissionHandlersTests
{
    private sealed class Assets : IAssetDirectory
    {
        public Dictionary<Guid, AssetSummary> All { get; } = [];

        public Task<AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult(All.GetValueOrDefault(assetId));
    }

    private sealed class Meters : IMeterDirectory
    {
        public Dictionary<Guid, MeterSummary> All { get; } = [];

        public Task<MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) => Task.FromResult(All.GetValueOrDefault(meterId));
    }

    /// <summary>A site without a drawn boundary: the geofence rule judges nothing.</summary>
    private sealed class NoBoundary : ISiteGeofence
    {
        public Task<decimal?> MetresOutsideAsync(Guid siteId, decimal latitude, decimal longitude, CancellationToken cancellationToken) => Task.FromResult<decimal?>(null);
    }

    /// <summary>Every start falls in a shift here: holds are what these tests look at.</summary>
    private sealed class AnyTimeShift : IShiftCalendar
    {
        public Task<ResolvedShift?> ResolveAsync(Guid siteId, DateTimeOffset instant, CancellationToken cancellationToken) =>
            Task.FromResult<ResolvedShift?>(new ResolvedShift(DateOnly.FromDateTime(instant.UtcDateTime), "D", "Day", instant.AddHours(-1), instant.AddHours(7), "Etc/UTC"));
    }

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
            return Task.FromResult(deviceId == Device ? new DeviceKey(deviceId, Guid.Empty, parameters.Q, false) : null);
        }

        public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) => Task.FromResult(true);

        public void Dispose() => key.Dispose();
    }
}
