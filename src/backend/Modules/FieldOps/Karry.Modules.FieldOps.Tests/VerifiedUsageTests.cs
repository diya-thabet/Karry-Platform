using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Verified daily usage, as the remaining life of parts reads it (P4.3, MNT-04 AC2).</summary>
[Trait("Story", "US-P4-MNT-04")]
public sealed class VerifiedUsageTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private static readonly MachineMeter Machine = new(Guid.CreateVersion7(), "hours");

    private static ShiftEntryVersion Entry(int day, decimal ran, bool estimated = false) => new()
    {
        RootId = Guid.CreateVersion7(new DateTimeOffset(2026, 11, 2, 6, 0, 0, TimeSpan.Zero).AddDays(day)),
        Version = 1,
        MeterKind = "hours",
        ShiftDate = Monday.AddDays(day),
        StartValue = 100m,
        StartedAt = new DateTimeOffset(2026, 11, 2, 6, 0, 0, TimeSpan.Zero).AddDays(day),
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

        var days = await new VerifiedUsage(reader, reviews).DaysAsync(Machine, new DayRange(Monday), TestContext.Current.CancellationToken);

        days.Select(d => (d.Day, d.Amount)).Should().Equal((Monday, 9.5m), (Monday.AddDays(1), 0m));
        var latest = await new VerifiedUsage(reader, reviews).LatestAsync(Machine, TestContext.Current.CancellationToken);
        latest!.Value.Should().Be(100m, "the last approved end, not the pending or the estimated one");
        var total = await new VerifiedUsage(reader, reviews).TotalSinceAsync("hours", Monday.AddDays(1), TestContext.Current.CancellationToken);
        total.Should().Be(0m, "Monday's hours are before the date asked");
        (await new VerifiedUsage(reader, reviews).TotalSinceAsync("hours", Monday, TestContext.Current.CancellationToken)).Should().Be(9.5m);
    }

    private const int ManyDays = 260;

    /// <summary>Two approved shifts of five hours a day: more entries than one page of the reader holds.</summary>
    private static VerifiedUsage LongHistory()
    {
        var entries = Enumerable.Range(0, ManyDays).SelectMany(day => new[] { Entry(day, 5m), Entry(day, 5m) }).ToList();
        return new VerifiedUsage(new Entries(entries), new Outcomes([.. entries.Select(e => Reviewed(e))]));
    }

    [Fact]
    public async Task A_long_history_is_counted_to_its_first_day_not_to_the_end_of_a_page()
    {
        var usage = LongHistory();

        var days = await usage.DaysAsync(Machine, new DayRange(Monday), TestContext.Current.CancellationToken);

        days.Should().HaveCount(ManyDays);
        days.Sum(d => d.Amount).Should().Be(10m * ManyDays, "a service due every 2,000 hours has to see them all");
        (await usage.TotalSinceAsync("hours", Monday, TestContext.Current.CancellationToken)).Should().Be(10m * ManyDays);
    }

    [Fact]
    public async Task A_range_ends_on_its_last_day()
    {
        var days = await LongHistory().DaysAsync(Machine, new DayRange(Monday.AddDays(3), Monday.AddDays(5)), TestContext.Current.CancellationToken);

        days.Select(d => d.Day).Should().Equal(Monday.AddDays(3), Monday.AddDays(4), Monday.AddDays(5));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(ManyDays + 50)]
    public async Task The_last_days_are_whole_wherever_a_page_ends(int asked)
    {
        var days = await LongHistory().LastDaysAsync(Machine, asked, TestContext.Current.CancellationToken);

        days.Should().HaveCount(Math.Min(asked, ManyDays)).And.OnlyContain(d => d.Amount == 10m);
        days[^1].Day.Should().Be(Monday.AddDays(ManyDays - 1));
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-11")]
    public async Task The_shifts_of_a_long_period_are_all_read_for_what_stopped_them()
    {
        var from = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);

        var all = await LongHistory().OfAssetAsync(Machine.AssetId, from, from.AddDays(ManyDays), TestContext.Current.CancellationToken);
        var second = await LongHistory().OfAssetAsync(Machine.AssetId, from.AddDays(1), from.AddDays(2), TestContext.Current.CancellationToken);

        all.Should().HaveCount(2 * ManyDays);
        second.Should().HaveCount(2).And.OnlyContain(s => s.StartedAt.Day == 3);
    }

    [Fact]
    public async Task What_a_meter_showed_long_ago_is_found_behind_the_newer_entries()
    {
        var entries = Enumerable.Range(0, ManyDays).Select(day => Entry(day, 5m)).ToList();
        var around = await new ShiftMeterReadings(new Entries(entries)).AroundAsync(Machine.AssetId, "hours", new DateTimeOffset(2026, 11, 4, 18, 0, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);

        around.Before!.At.Should().Be(new DateTimeOffset(2026, 11, 4, 16, 0, 0, TimeSpan.Zero));
    }

    /// <summary>The reader over a list, as the real one searches: the range asked, newest first, one page.</summary>
    private sealed class Entries(IReadOnlyList<ShiftEntryVersion> entries) : IShiftEntryReader
    {
        public Task<IReadOnlyList<ShiftEntryVersion>> SearchAsync(EntryQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ShiftEntryVersion>>([.. entries
                .Where(e => (query.From is null || e.ShiftDate >= query.From) && (query.To is null || e.ShiftDate <= query.To))
                .Where(e => query.During is not { } during || (e.StartedAt < during.To && (e.EndedAt is null || e.EndedAt > during.From)))
                .Where(e => query.After is not { } after || e.RootId.CompareTo(after) < 0)
                .OrderByDescending(e => e.RootId)
                .Take(query.Take)]);

        public Task<IReadOnlyList<ShiftEntryVersion>> VersionsAsync(Guid rootId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> PreviousOnMeterAsync(Guid meterId, DateTimeOffset before, Guid rootId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Outcomes(IReadOnlyList<ReviewOutcome> outcomes) : IReviewOutcomes
    {
        public Task<IReadOnlyList<ReviewOutcome>> OfRecordsAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewOutcome>>([.. outcomes.Where(o => recordIds.Contains(o.RecordId))]);
    }
}
