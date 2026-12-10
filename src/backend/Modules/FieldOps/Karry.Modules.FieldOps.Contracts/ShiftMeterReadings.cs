namespace Karry.Modules.FieldOps.Contracts;

/// <summary>A value a machine's meter showed at an instant, as a shift entry says it (its start or its end).</summary>
public sealed record MeterReadingPoint(DateTimeOffset At, decimal Value);

/// <summary>The nearest readings of a machine's meter on either side of an instant, from its shift entries (null: none known).</summary>
public sealed record MeterBracket(MeterReadingPoint? Before, MeterReadingPoint? After);

/// <summary>
/// What the shift entries say a machine's meter showed around an instant, for other modules (the refuel's check, RULE-FUEL-03).
/// Entries of the machine's meter kind only; estimated ones are left out. Read in the caller's unit of work (RLS).
/// </summary>
public interface IShiftMeterReadings
{
    Task<MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken);
}
