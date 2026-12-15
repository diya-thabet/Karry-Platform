using System.Collections.Concurrent;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What the shifts say of a machine: its verified days and the last value one wrote down.</summary>
public sealed class FakeField : IVerifiedUsage, IShiftMeterReadings, IWorkingDays
{
    /// <summary>Every date is a working day.</summary>
    public Task<int> CountAsync(Guid siteId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult(Math.Max(0, to.DayNumber - from.DayNumber + 1));

    private readonly ConcurrentDictionary<Guid, IReadOnlyList<DayUsage>> days = new();
    private readonly ConcurrentDictionary<Guid, MeterReadingPoint> shown = new();

    public void Worked(Guid machine, IEnumerable<decimal> perDay) =>
        days[machine] = [.. perDay.Select((amount, day) => new DayUsage(new DateOnly(2026, 4, 1).AddDays(day), amount))];

    public void Showed(Guid machine, MeterReadingPoint point) => shown[machine] = point;

    public Task<IReadOnlyList<DayUsage>> OfAssetAsync(Guid assetId, string meterKind, CancellationToken cancellationToken) =>
        Task.FromResult(days.GetValueOrDefault(assetId) ?? []);

    public Task<MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken) =>
        Task.FromResult(new MeterBracket(shown.GetValueOrDefault(assetId), null));
}
