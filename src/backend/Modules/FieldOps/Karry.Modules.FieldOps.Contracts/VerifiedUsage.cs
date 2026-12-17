namespace Karry.Modules.FieldOps.Contracts;

/// <summary>What a machine did on one shift date, in its meter's unit, as verified entries say.</summary>
public sealed record DayUsage(DateOnly Day, decimal Amount);

/// <summary>
/// A machine's verified use, day by day, for other modules (the remaining life of its parts, engine §10.5): only entries
/// approved in review, never estimated ones. A day without any is absent, not zero. Read in the caller's unit of work (RLS).
/// </summary>
public interface IVerifiedUsage
{
    /// <summary>The latest days with verified entries of the machine's <paramref name="meterKind"/> meter, oldest first.</summary>
    Task<IReadOnlyList<DayUsage>> OfAssetAsync(Guid assetId, string meterKind, CancellationToken cancellationToken);

    /// <summary>The verified use of every machine of the company on this kind of meter, shift dates from <paramref name="from"/> on.</summary>
    Task<decimal> TotalSinceAsync(string meterKind, DateOnly from, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>The end value of the latest approved entry of the meter kind, or null.</summary>
    Task<MeterReadingPoint?> LatestAsync(Guid assetId, string meterKind, CancellationToken cancellationToken);
}
