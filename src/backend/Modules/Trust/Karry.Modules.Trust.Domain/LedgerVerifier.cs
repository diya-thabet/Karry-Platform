using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Trust.Domain;

/// <summary>One stored ledger entry, as the verifier reads it.</summary>
public sealed record LedgerEntry(
    TenantId Tenant, long Sequence, Guid EventId, string EventType, DateTimeOffset OccurredAt,
    string Payload, string PayloadHash, string PreviousHash, string EntryHash);

/// <summary>Result of recomputing a tenant's chain.</summary>
public sealed record ChainVerification(bool IsValid, long EntriesChecked, long? FirstBrokenSequence, string? Problem, string? HeadHash)
{
    public static ChainVerification Valid(long count, string? head) => new(true, count, null, null, head);

    public static ChainVerification Broken(long count, long sequence, string problem) => new(false, count, sequence, problem, null);
}

/// <summary>Recomputes a chain from stored entries (in sequence order): the core of the verifier (US-P1-AUD-03).</summary>
public static class LedgerVerifier
{
    public static ChainVerification Verify(IEnumerable<LedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var check = new LedgerChainCheck();
        foreach (var entry in entries)
        {
            if (!check.Add(entry))
            {
                break;
            }
        }

        return check.Result;
    }

    /// <summary>Streams a chain of any length (constant memory).</summary>
    public static async Task<ChainVerification> VerifyAsync(IAsyncEnumerable<LedgerEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var check = new LedgerChainCheck();
        await foreach (var entry in entries.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!check.Add(entry))
            {
                break;
            }
        }

        return check.Result;
    }
}

/// <summary>Incremental chain check: feed entries in sequence order; stops at the first break.</summary>
public sealed class LedgerChainCheck
{
    private string previous = LedgerHash.Genesis;
    private long expected = 1;
    private ChainVerification? broken;

    public ChainVerification Result => broken ?? ChainVerification.Valid(expected - 1, expected == 1 ? null : previous);

    /// <summary>False once the chain is broken (the result then names the first broken sequence).</summary>
    public bool Add(LedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (broken is not null)
        {
            return false;
        }

        var problem = Problem(entry);
        if (problem is not null)
        {
            // The first sequence that is not a valid continuation (a gap is reported at the missing sequence).
            broken = ChainVerification.Broken(expected - 1, expected, problem);
            return false;
        }

        previous = entry.EntryHash;
        expected++;
        return true;
    }

    private string? Problem(LedgerEntry entry)
    {
        if (entry.Sequence != expected)
        {
            return $"sequence {expected} is missing (found {entry.Sequence})";
        }

        string canonical;
        try
        {
            canonical = LedgerHash.CanonicalPayload(entry.Payload);
        }
        catch (FormatException ex)
        {
            return $"payload is not canonical JSON: {ex.Message}";
        }

        if (!string.Equals(canonical, entry.Payload, StringComparison.Ordinal)
            || !string.Equals(LedgerHash.OfPayload(entry.Payload), entry.PayloadHash, StringComparison.Ordinal))
        {
            return "payload does not match its hash";
        }

        if (!string.Equals(entry.PreviousHash, previous, StringComparison.Ordinal))
        {
            return "previous hash does not link to the entry before";
        }

        var recomputed = LedgerHash.OfEntry(new(previous, entry.Tenant, entry.Sequence), new(entry.EventType, entry.PayloadHash, entry.OccurredAt));
        return string.Equals(recomputed, entry.EntryHash, StringComparison.Ordinal) ? null : "entry hash does not match its content";
    }
}
