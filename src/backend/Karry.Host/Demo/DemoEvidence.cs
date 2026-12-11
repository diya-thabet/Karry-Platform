using System.Collections.Concurrent;
using Karry.BuildingBlocks.Storage;

namespace Karry.Host.Demo;

/// <summary>
/// The photo store of the demo generator (ADR-0054): it answers that the photos the generated records name are there,
/// without any being uploaded. Nothing is written to the real, retention-locked evidence bucket, so nothing of a demo
/// can outlive it; the screens show a photo as missing.
/// </summary>
internal sealed class DemoEvidence : IEvidenceStore
{
    private readonly ConcurrentDictionary<string, BlobHead> heads = new(StringComparer.Ordinal);

    public bool Available => true;

    public void Pretend(string key, BlobHead head) => heads[key] = head;

    public Task<BlobHead?> HeadAsync(string key, CancellationToken cancellationToken) => Task.FromResult(heads.GetValueOrDefault(key));

    public PresignedPut PresignPut(string key, string sha256, string contentType, DateTimeOffset expiresAt) =>
        throw new NotSupportedException("The demo generator uploads no photo.");

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) => Task.FromResult<StoredObject?>(null);
}
