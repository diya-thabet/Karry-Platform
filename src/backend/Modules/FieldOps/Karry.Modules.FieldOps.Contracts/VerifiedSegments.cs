namespace Karry.Modules.FieldOps.Contracts;

/// <summary>A stop during a shift segment: why, and for how long. The shift records minutes, not when.</summary>
public sealed record SegmentStoppage(string Reason, int Minutes);

/// <summary>A verified shift segment of a machine: when it ran and what stopped it.</summary>
public sealed record VerifiedSegment(DateTimeOffset StartedAt, DateTimeOffset EndedAt, IReadOnlyList<SegmentStoppage> Stoppages);

/// <summary>
/// The approved shift segments of a machine that overlap a period, for other modules (its downtime, US-P4-MNT-11). Only
/// entries approved in review; a correction replaces what it corrects. Read in the caller's unit of work (RLS).
/// </summary>
public interface IVerifiedSegments
{
    Task<IReadOnlyList<VerifiedSegment>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}
