using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Verified daily usage, as the remaining life of parts reads it (P4.3, MNT-04 AC2).</summary>
[Trait("Story", "US-P4-MNT-04")]
public sealed class VerifiedUsageTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private static ShiftEntryVersion Entry(int day, decimal ran, bool estimated = false) => new()
    {
        RootId = Guid.CreateVersion7(),
        Version = 1,
        MeterKind = "hours",
        ShiftDate = Monday.AddDays(day),
        StartValue = 100m,
        EndedAt = new DateTimeOffset(2026, 11, 2, 16, 0, 0, TimeSpan.Zero).AddDays(day),
        EndValue = 100m + ran,
        Estimated = estimated,
        StartPhoto = "p",
    };

    private static ReviewOutcome Reviewed(ShiftEntryVersion entry, string status = VerifiedUsage.Approved, int? version = null) =>
        new(entry.RootId, version ?? entry.Version, status, null, null, null);

    [Fact]
    public async Task Only_approved_measured_entries_count_added_up_by_shift_date()
    {
        var (morning, evening, next) = (Entry(0, 5m), Entry(0, 4.5m), Entry(1, 0m));
        var (pending, estimated, stale, backwards) = (Entry(2, 8m), Entry(3, 8m, estimated: true), Entry(4, 8m), Entry(5, -3m));
        var reader = new Entries([next, evening, pending, estimated, stale, backwards, morning]);
        var reviews = new Outcomes(
            [Reviewed(morning), Reviewed(evening), Reviewed(next), Reviewed(pending, "pending"), Reviewed(estimated), Reviewed(stale, version: 0), Reviewed(backwards)]);

        var days = await new VerifiedUsage(reader, reviews).OfAssetAsync(Guid.CreateVersion7(), "hours", TestContext.Current.CancellationToken);

        days.Select(d => (d.Day, d.Amount)).Should().Equal((Monday, 9.5m), (Monday.AddDays(1), 0m));
        var latest = await new VerifiedUsage(reader, reviews).LatestAsync(Guid.CreateVersion7(), "hours", TestContext.Current.CancellationToken);
        latest!.Value.Should().Be(100m, "the last approved end, not the pending or the estimated one");
        var total = await new VerifiedUsage(reader, reviews).TotalSinceAsync("hours", Monday.AddDays(1), TestContext.Current.CancellationToken);
        total.Should().Be(0m, "Monday's hours are before the date asked");
        (await new VerifiedUsage(reader, reviews).TotalSinceAsync("hours", Monday, TestContext.Current.CancellationToken)).Should().Be(9.5m);
    }

    private sealed class Entries(IReadOnlyList<ShiftEntryVersion> entries) : IShiftEntryReader
    {
        public Task<IReadOnlyList<ShiftEntryVersion>> SearchAsync(EntryQuery query, CancellationToken cancellationToken) => Task.FromResult(entries);

        public Task<IReadOnlyList<ShiftEntryVersion>> VersionsAsync(Guid rootId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> PreviousOnMeterAsync(Guid meterId, DateTimeOffset before, Guid rootId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Outcomes(IReadOnlyList<ReviewOutcome> outcomes) : IReviewOutcomes
    {
        public Task<IReadOnlyList<ReviewOutcome>> OfRecordsAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewOutcome>>([.. outcomes.Where(o => recordIds.Contains(o.RecordId))]);
    }
}
