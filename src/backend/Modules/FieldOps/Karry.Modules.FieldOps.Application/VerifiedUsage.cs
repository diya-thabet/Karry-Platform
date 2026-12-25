using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A machine's use per shift date, from the current versions of its entries that review approved.</summary>
public sealed class VerifiedUsage(IShiftEntryReader reader, IReviewOutcomes reviews) : IVerifiedUsage, IVerifiedSegments
{
    /// <summary>The review status of a version a person or the company's policy accepted.</summary>
    public const string Approved = "approved";

    private static readonly EntryQuery Everything = new(null, EntryReading.MaxLimit);

    public async Task<IReadOnlyList<DayUsage>> DaysAsync(MachineMeter meter, DayRange range, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(range);
        var entries = new List<ShiftEntryVersion>();
        await foreach (var page in ApprovedAsync(Of(meter) with { From = range.From, To = range.To }, meter.Kind, cancellationToken).ConfigureAwait(false))
        {
            entries.AddRange(page);
        }

        return ByDay(entries);
    }

    public async Task<IReadOnlyList<DayUsage>> LastDaysAsync(MachineMeter meter, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        var entries = new List<ShiftEntryVersion>();
        await foreach (var page in ApprovedAsync(Of(meter), meter.Kind, cancellationToken).ConfigureAwait(false))
        {
            entries.AddRange(page);

            // The oldest day read may go on in the next page: it counts only once a day before it has been seen.
            if (ByDay(entries).Count > count)
            {
                break;
            }
        }

        return [.. ByDay(entries).TakeLast(count)];
    }

    public async Task<decimal> TotalSinceAsync(string meterKind, DateOnly from, CancellationToken cancellationToken)
    {
        var total = 0m;
        await foreach (var page in ApprovedAsync(Everything with { From = from }, meterKind, cancellationToken).ConfigureAwait(false))
        {
            total += page.Sum(Amount);
        }

        return total;
    }

    public async Task<IReadOnlyList<VerifiedSegment>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var segments = new List<VerifiedSegment>();
        var query = Everything with { AssetId = assetId, During = new InstantRange(from, to) };
        await foreach (var page in reader.PagesAsync(query, cancellationToken).ConfigureAwait(false))
        {
            var closed = await OnlyApprovedAsync([.. page.Where(e => e.EndedAt is not null)], cancellationToken).ConfigureAwait(false);
            segments.AddRange(closed.Select(e => new VerifiedSegment(e.StartedAt, e.EndedAt!.Value, [.. e.Stoppages.Select(s => new SegmentStoppage(s.Reason, s.Minutes))])));
        }

        return segments;
    }

    public async Task<MeterReadingPoint?> LatestAsync(MachineMeter meter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        await foreach (var page in ApprovedAsync(Of(meter), meter.Kind, cancellationToken).ConfigureAwait(false))
        {
            if (page.Where(e => e.EndedAt is not null).MaxBy(e => e.EndedAt) is { } latest)
            {
                return new MeterReadingPoint(latest.EndedAt!.Value, latest.EndValue!.Value);
            }
        }

        return null;
    }

    private static EntryQuery Of(MachineMeter meter) => Everything with { AssetId = meter.AssetId };

    private static List<DayUsage> ByDay(IEnumerable<ShiftEntryVersion> entries) =>
        [.. entries.Where(e => e.ShiftDate is not null)
            .GroupBy(e => e.ShiftDate!.Value)
            .OrderBy(day => day.Key)
            .Select(day => new DayUsage(day.Key, day.Sum(Amount)))];

    /// <summary>The approved, measured entries of the kind, a page at a time, newest first.</summary>
    private async IAsyncEnumerable<IReadOnlyList<ShiftEntryVersion>> ApprovedAsync(
        EntryQuery query, string meterKind, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var page in reader.PagesAsync(query, cancellationToken).ConfigureAwait(false))
        {
            yield return await OnlyApprovedAsync([.. page.Where(e => e.MeterKind == meterKind && Measured(e))], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<ShiftEntryVersion>> OnlyApprovedAsync(IReadOnlyList<ShiftEntryVersion> measured, CancellationToken cancellationToken)
    {
        var outcomes = await reviews.OfRecordsAsync([.. measured.Select(e => e.RootId)], cancellationToken).ConfigureAwait(false);

        // A correction is a new version with its own review: only the approval of the version that stands counts.
        var approved = outcomes.Where(o => o.Status == Approved).Select(o => (o.RecordId, o.RecordVersion)).ToHashSet();
        return [.. measured.Where(e => approved.Contains((e.RootId, e.Version)))];
    }

    private static decimal Amount(ShiftEntryVersion entry) => entry.EndValue!.Value - entry.StartValue;

    /// <summary>A shift's entry with both readings, taken from a working meter, the end not below the start.</summary>
    private static bool Measured(ShiftEntryVersion entry) =>
        !entry.Estimated && entry.EndValue >= entry.StartValue;
}
