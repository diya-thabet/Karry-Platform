using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A machine's use per shift date, from the current versions of its latest entries that review approved.</summary>
public sealed class VerifiedUsage(IShiftEntryReader reader, IReviewOutcomes reviews) : IVerifiedUsage, IVerifiedSegments
{
    /// <summary>How many of the machine's latest entries are looked at: some months of shifts.</summary>
    private const int Latest = EntryReading.MaxLimit;

    /// <summary>The review status of a version a person or the company's policy accepted.</summary>
    public const string Approved = "approved";

    public async Task<IReadOnlyList<DayUsage>> OfAssetAsync(Guid assetId, string meterKind, CancellationToken cancellationToken) =>
        [.. (await ApprovedAsync(assetId, meterKind, cancellationToken).ConfigureAwait(false))
            .Where(e => e.ShiftDate is not null)
            .GroupBy(e => e.ShiftDate!.Value)
            .OrderBy(day => day.Key)
            .Select(day => new DayUsage(day.Key, day.Sum(e => e.EndValue!.Value - e.StartValue)))];

    public async Task<decimal> TotalSinceAsync(string meterKind, DateOnly from, CancellationToken cancellationToken)
    {
        var entries = await reader.SearchAsync(new EntryQuery(null, Latest), cancellationToken).ConfigureAwait(false);
        var measured = entries.Where(e => e.MeterKind == meterKind && e.ShiftDate >= from && Measured(e)).ToList();
        return (await OnlyApprovedAsync(measured, cancellationToken).ConfigureAwait(false)).Sum(e => e.EndValue!.Value - e.StartValue);
    }

    public async Task<IReadOnlyList<VerifiedSegment>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var entries = await reader.SearchAsync(new EntryQuery(null, Latest) { AssetId = assetId }, cancellationToken).ConfigureAwait(false);
        var overlapping = entries.Where(e => e.EndedAt > from && e.StartedAt < to).ToList();
        return [.. (await OnlyApprovedAsync(overlapping, cancellationToken).ConfigureAwait(false))
            .Select(e => new VerifiedSegment(e.StartedAt, e.EndedAt!.Value, [.. e.Stoppages.Select(s => new SegmentStoppage(s.Reason, s.Minutes))]))];
    }

    public async Task<MeterReadingPoint?> LatestAsync(Guid assetId, string meterKind, CancellationToken cancellationToken)
    {
        var latest = (await ApprovedAsync(assetId, meterKind, cancellationToken).ConfigureAwait(false))
            .Where(e => e.EndedAt is not null)
            .MaxBy(e => e.EndedAt);
        return latest is null ? null : new MeterReadingPoint(latest.EndedAt!.Value, latest.EndValue!.Value);
    }

    private async Task<IReadOnlyList<ShiftEntryVersion>> ApprovedAsync(Guid assetId, string meterKind, CancellationToken cancellationToken)
    {
        var entries = await reader.SearchAsync(new EntryQuery(null, Latest) { AssetId = assetId }, cancellationToken).ConfigureAwait(false);
        return await OnlyApprovedAsync([.. entries.Where(e => e.MeterKind == meterKind && Measured(e))], cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ShiftEntryVersion>> OnlyApprovedAsync(IReadOnlyList<ShiftEntryVersion> measured, CancellationToken cancellationToken)
    {
        var outcomes = await reviews.OfRecordsAsync([.. measured.Select(e => e.RootId)], cancellationToken).ConfigureAwait(false);

        // A correction is a new version with its own review: only the approval of the version that stands counts.
        var approved = outcomes.Where(o => o.Status == Approved).Select(o => (o.RecordId, o.RecordVersion)).ToHashSet();
        return [.. measured.Where(e => approved.Contains((e.RootId, e.Version)))];
    }

    /// <summary>A shift's entry with both readings, taken from a working meter, the end not below the start.</summary>
    private static bool Measured(ShiftEntryVersion entry) =>
        !entry.Estimated && entry.EndValue >= entry.StartValue;
}
