using System.Collections.Concurrent;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What the shifts say of a machine: its verified days and the last value one wrote down.</summary>
public sealed class FakeField : IVerifiedUsage, IVerifiedSegments, IWorkingDays
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<VerifiedSegment>> segments = new();

    public void Stopped(Guid machine, params VerifiedSegment[] verified) => segments[machine] = verified;

    public Task<IReadOnlyList<VerifiedSegment>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<VerifiedSegment>>([.. (segments.GetValueOrDefault(assetId) ?? []).Where(s => s.EndedAt > from && s.StartedAt < to)]);

    public Task<decimal> TotalSinceAsync(string meterKind, DateOnly from, CancellationToken cancellationToken) => Task.FromResult(1240m);

    /// <summary>Every date is a working day.</summary>
    public Task<int> CountAsync(Guid siteId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult(Math.Max(0, to.DayNumber - from.DayNumber + 1));

    private readonly ConcurrentDictionary<Guid, IReadOnlyList<DayUsage>> days = new();
    private readonly ConcurrentDictionary<Guid, MeterReadingPoint> shown = new();

    public void Worked(Guid machine, IEnumerable<decimal> perDay) =>
        days[machine] = [.. perDay.Select((amount, day) => new DayUsage(new DateOnly(2026, 4, 1).AddDays(day), amount))];

    /// <summary>One more verified day of work for the machine.</summary>
    public void WorkedOn(Guid machine, DateOnly day, decimal amount) =>
        days[machine] = [.. (days.GetValueOrDefault(machine) ?? []), new DayUsage(day, amount)];

    /// <summary>The shifts cannot be read: what a machine's days are asked for throws.</summary>
    public bool Broken { get; set; }

    public void Showed(Guid machine, MeterReadingPoint point) => shown[machine] = point;

    public Task<IReadOnlyList<DayUsage>> DaysAsync(MachineMeter meter, DayRange range, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DayUsage>>([.. Of(meter).Where(d => d.Day >= range.From && (range.To is null || d.Day <= range.To))]);

    public Task<IReadOnlyList<DayUsage>> LastDaysAsync(MachineMeter meter, int count, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DayUsage>>([.. Of(meter).TakeLast(count)]);

    private IOrderedEnumerable<DayUsage> Of(MachineMeter meter) =>
        Broken ? throw new InvalidOperationException("The shifts cannot be read.") : (days.GetValueOrDefault(meter.AssetId) ?? []).OrderBy(d => d.Day);

    public Task<MeterReadingPoint?> LatestAsync(MachineMeter meter, CancellationToken cancellationToken) =>
        Task.FromResult(shown.GetValueOrDefault(meter.AssetId));
}
