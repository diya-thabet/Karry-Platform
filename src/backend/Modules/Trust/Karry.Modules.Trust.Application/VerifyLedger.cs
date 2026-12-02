using System.Runtime.CompilerServices;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Domain;

namespace Karry.Modules.Trust.Application;

/// <summary>Reads the current tenant's ledger in sequence order (row-level security scopes it to that tenant).</summary>
public interface ILedgerReader
{
    IAsyncEnumerable<LedgerEntry> ReadChainAsync(CancellationToken cancellationToken);
}

public sealed record LedgerVerificationReport(
    bool Valid, long EntriesChecked, long? FirstBrokenSequence, string? Problem, string? HeadHash,
    int? AnchorsChecked, DateTimeOffset VerifiedAt);

/// <summary>
/// Recomputes the current tenant's whole chain and compares it with its WORM anchors (US-P1-AUD-03 AC1):
/// payload hashes, links and entry hashes; then every anchor must carry a valid signature and the entry at its
/// sequence must have exactly the anchored hash. A consistently rewritten chain (all hashes recomputed by someone with
/// database access) passes the first check but not the second. Without anchor storage configured, anchors are not
/// checked (<c>AnchorsChecked</c> null).
/// </summary>
public sealed class VerifyLedgerHandler(ILedgerReader ledger, ITenantContext tenant, TimeProvider clock,
    IAnchorStore? anchors = null, IAnchorVerifier? signatures = null)
{
    public async Task<LedgerVerificationReport> HandleAsync(CancellationToken cancellationToken)
    {
        var expected = await LoadAnchorsAsync(cancellationToken).ConfigureAwait(false);
        if (expected is { Problem: { } anchorProblem })
        {
            return Report(ChainVerification.Broken(0, anchorProblem.Sequence, anchorProblem.Message), expected.Anchors.Count);
        }

        var watch = new AnchorWatch(expected?.Anchors ?? []);
        var result = await LedgerVerifier.VerifyAsync(watch.Observe(ledger.ReadChainAsync(cancellationToken), cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        if (watch.Mismatch is { } mismatch && FirstProblem(mismatch, result))
        {
            return Report(ChainVerification.Broken(mismatch.Sequence - 1, mismatch.Sequence, mismatch.Message), watch.Count);
        }

        if (EntriesRemoved(result, watch.LastAnchored) is { } last)
        {
            return Report(ChainVerification.Broken(result.EntriesChecked, result.EntriesChecked + 1,
                $"the chain ends at {result.EntriesChecked} but sequence {last} was anchored (entries removed)"), watch.Count);
        }

        return Report(result, expected?.Anchors.Count);
    }

    /// <summary>The anchor mismatch is the first problem: the chain itself is intact, or breaks only after it.</summary>
    private static bool FirstProblem(AnchorProblem mismatch, ChainVerification result) => result.IsValid || result.FirstBrokenSequence > mismatch.Sequence;

    /// <summary>The last anchored sequence, when an intact chain ends before it (entries were removed).</summary>
    private static long? EntriesRemoved(ChainVerification result, long? lastAnchored) =>
        result.IsValid && lastAnchored > result.EntriesChecked ? lastAnchored : null;

    /// <summary>Compares entries with their anchored hashes while they stream through the chain check.</summary>
    private sealed class AnchorWatch(IEnumerable<LedgerAnchor> anchors)
    {
        private readonly Dictionary<long, string> hashes = anchors.ToDictionary(a => a.Sequence, a => a.EntryHash);

        public int Count => hashes.Count;

        public long? LastAnchored => hashes.Count > 0 ? hashes.Keys.Max() : null;

        /// <summary>The first entry that differs from its anchor, once one went through.</summary>
        public AnchorProblem? Mismatch { get; private set; }

        public async IAsyncEnumerable<LedgerEntry> Observe(IAsyncEnumerable<LedgerEntry> entries, [EnumeratorCancellation] CancellationToken token = default)
        {
            await foreach (var entry in entries.WithCancellation(token).ConfigureAwait(false))
            {
                if (Mismatch is null && Differs(entry))
                {
                    Mismatch = new AnchorProblem(entry.Sequence, $"entry {entry.Sequence} differs from its WORM anchor (the chain was rewritten)");
                }

                yield return entry;
            }
        }

        /// <summary>The entry was anchored with another hash.</summary>
        private bool Differs(LedgerEntry entry) =>
            hashes.TryGetValue(entry.Sequence, out var anchoredHash) && !string.Equals(anchoredHash, entry.EntryHash, StringComparison.Ordinal);
    }

    private LedgerVerificationReport Report(ChainVerification result, int? anchorsChecked) =>
        new(result.IsValid, result.EntriesChecked, result.FirstBrokenSequence, result.Problem, result.HeadHash, anchorsChecked, clock.GetUtcNow());

    private sealed record AnchorProblem(long Sequence, string Message);

    private sealed record LoadedAnchors(List<LedgerAnchor> Anchors, AnchorProblem? Problem);

    private async Task<LoadedAnchors?> LoadAnchorsAsync(CancellationToken cancellationToken)
    {
        if (anchors is null || signatures is null)
        {
            return null;
        }

        if (tenant.Current is not { } current)
        {
            return null;
        }

        var loaded = new List<LedgerAnchor>();
        await foreach (var stored in anchors.ListAsync(current, cancellationToken).ConfigureAwait(false))
        {
            if (LedgerAnchor.FromDocument(stored.Document) is not var (anchor, signature) || anchor.Tenant != current)
            {
                return new LoadedAnchors(loaded, new AnchorProblem(0, "an anchor object is not a valid anchor of this tenant"));
            }

            if (stored.Versions > 1)
            {
                return new LoadedAnchors(loaded, new AnchorProblem(anchor.Sequence, $"the anchor of sequence {anchor.Sequence} was overwritten ({stored.Versions} versions)"));
            }

            if (!signatures.Verify(anchor.KeyId, anchor.SignedBytes(), signature))
            {
                return new LoadedAnchors(loaded, new AnchorProblem(anchor.Sequence, $"the anchor of sequence {anchor.Sequence} has an invalid signature"));
            }

            loaded.Add(anchor);
        }

        return new LoadedAnchors(loaded, null);
    }
}
