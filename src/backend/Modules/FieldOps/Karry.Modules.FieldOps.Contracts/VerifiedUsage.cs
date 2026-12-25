namespace Karry.Modules.FieldOps.Contracts;

/// <summary>What a machine did on one shift date, in its meter's unit, as verified entries say.</summary>
public sealed record DayUsage(DateOnly Day, decimal Amount);

/// <summary>The meter of one kind (<c>hours</c> or <c>km</c>) on one machine.</summary>
public sealed record MachineMeter(Guid AssetId, string Kind);

/// <summary>Shift dates from one to another, both included; without an end, up to the latest there is.</summary>
public sealed record DayRange(DateOnly From, DateOnly? To = null);

/// <summary>
/// A machine's verified use, day by day, for other modules (the remaining life of its parts, engine §10.5): only entries
/// approved in review, never estimated ones. A day without any is absent, not zero. Read in the caller's unit of work (RLS).
/// The caller says how far back it needs to go: nothing is left out silently.
/// </summary>
public interface IVerifiedUsage
{
    /// <summary>Every verified day of the meter in the range, oldest first.</summary>
    Task<IReadOnlyList<DayUsage>> DaysAsync(MachineMeter meter, DayRange range, CancellationToken cancellationToken);

    /// <summary>The latest <paramref name="count"/> verified days of the meter, however long ago they were, oldest first.</summary>
    Task<IReadOnlyList<DayUsage>> LastDaysAsync(MachineMeter meter, int count, CancellationToken cancellationToken);

    /// <summary>The verified use of every machine of the company on this kind of meter, shift dates from <paramref name="from"/> on.</summary>
    Task<decimal> TotalSinceAsync(string meterKind, DateOnly from, CancellationToken cancellationToken);

    /// <summary>The end value of the meter's latest approved entry, or null.</summary>
    Task<MeterReadingPoint?> LatestAsync(MachineMeter meter, CancellationToken cancellationToken);
}
