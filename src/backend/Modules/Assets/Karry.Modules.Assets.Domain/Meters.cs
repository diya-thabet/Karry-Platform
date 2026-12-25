using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Domain;

public readonly record struct MeterId(Guid Value) : IEntityId<MeterId>
{
    public static MeterId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A meter's state (US-P1-AST-03 AC1). Replacement (a new meter with an offset) is Phase 2.</summary>
public enum MeterStatus
{
    Ok = 1,

    /// <summary>Not counting: no reading is accepted until it is repaired (Phase 2 estimates usage meanwhile).</summary>
    Failed = 2,

    Replaced = 3,
}

/// <summary>
/// A meter event as reported (ADR-0036 §5): its kind and instant, the values before and after (which a kind needs
/// depends on it), the reason and the photos.
/// </summary>
public sealed record MeterEventReport(MeterEventKind Kind, DateTimeOffset OccurredAt, decimal? Before, decimal? After, string? Reason, IReadOnlyList<string>? Photos);

/// <summary>
/// One reading of a meter (US-P1-AST-03 AC2): the value shown at a moment. Rows are append-only (trigger and grants):
/// a wrong reading is corrected by a later one, never by an edit.
/// </summary>
public sealed class MeterReading : ITenantOwned
{
    // EF Core, and the meter that records it (with an initializer)
    internal MeterReading()
    {
    }

    public Guid Id { get; internal init; }

    public TenantId TenantId { get; internal init; }

    public MeterId MeterId { get; internal init; }

    public decimal Value { get; internal init; }

    /// <summary>When the meter showed <see cref="Value"/>.</summary>
    public DateTimeOffset ReadAt { get; internal init; }

    /// <summary>When the reading reached the server.</summary>
    public DateTimeOffset RecordedAt { get; internal init; }

    public string? RecordedBy { get; internal init; }
}

[EventType("assets.meter_added.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record MeterAdded(Guid MeterId, Guid AssetId, string Kind, decimal InitialReading, DateOnly InstalledOn, string? Actor) : DomainEvent;

[EventType("assets.meter_reading_recorded.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record MeterReadingRecorded(Guid MeterId, Guid AssetId, Guid ReadingId, decimal Value, DateTimeOffset ReadAt, string? Actor) : DomainEvent;

/// <summary>What happened to a meter (ADR-0036 §5): a manager's decision, recorded with a reason and photos.</summary>
public enum MeterEventKind
{
    /// <summary>A new meter in place of the old one: the old one's final value, the new one's initial value.</summary>
    Replaced = 1,

    /// <summary>The meter went back (rollover, reset): the value before, the value after.</summary>
    Reset = 2,

    /// <summary>The meter stopped counting: entries are estimated until it is repaired.</summary>
    Failed = 3,

    /// <summary>The meter counts again from the value read at the repair.</summary>
    Repaired = 4,
}

/// <summary>
/// One meter event (US-P2-AST-01, 02; ADR-0036 §5). Rows are append-only (trigger and grants): a wrong event is
/// explained by a later one, never edited. REPLACED and RESET carry both values (usage stays continuous: the meter's
/// offset grows by before − after); FAILED may carry the last value shown; REPAIRED carries the value read at the repair.
/// </summary>
public sealed class MeterEvent : ITenantOwned
{
    // EF Core, and the meter that records it (with an initializer)
    internal MeterEvent()
    {
        Reason = string.Empty;
    }

    public Guid Id { get; internal init; }

    public TenantId TenantId { get; internal init; }

    public MeterId MeterId { get; internal init; }

    public AssetId AssetId { get; internal init; }

    public MeterEventKind Kind { get; internal init; }

    /// <summary>When it happened on the machine (not when it was recorded).</summary>
    public DateTimeOffset OccurredAt { get; internal init; }

    public decimal? ValueBefore { get; internal init; }

    public decimal? ValueAfter { get; internal init; }

    public string Reason { get; internal init; }

    /// <summary>The photos that show it, as <c>sha256:</c> references (evidence).</summary>
    public IReadOnlyList<string> Photos { get; internal init; } = [];

    public DateTimeOffset RecordedAt { get; internal init; }

    public string? RecordedBy { get; internal init; }
}

[EventType("assets.meter_event_recorded.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record MeterEventRecorded(
    Guid MeterId, Guid AssetId, Guid MeterEventId, string Kind, DateTimeOffset HappenedAt, decimal? ValueBefore, decimal? ValueAfter, string Reason, IReadOnlyList<string> Photos, string? Actor)
    : DomainEvent;

[EventType("assets.meter_status_changed.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record MeterStatusChanged(Guid MeterId, Guid AssetId, string From, string To, string? Actor) : DomainEvent;

/// <summary>A meter to add to an asset: its kind, the value it shows when installed, the installation day, and who adds it.</summary>
public sealed record NewMeter(AssetId Asset, MeterKind Kind, decimal InitialReading, DateOnly InstalledOn, string? Actor);

/// <summary>
/// An hour or kilometre meter of an asset (US-P1-AST-03). Its readings are kept apart (append-only, many per meter):
/// the meter holds the last one, so a new reading is checked without loading the history.
/// </summary>
public sealed class Meter : AggregateRoot<MeterId>, ITenantOwned
{
    private readonly List<MeterReading> pending = [];
    private readonly List<MeterEvent> pendingEvents = [];

    private Meter(MeterId id)
        : base(id)
    {
    }

    // EF Core
    private Meter()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public AssetId AssetId { get; private set; }

    public MeterKind Kind { get; private set; }

    /// <summary>The value shown when the meter was installed (a second-hand machine does not start at 0).</summary>
    public decimal InitialReading { get; private set; }

    public DateOnly InstalledOn { get; private set; }

    public MeterStatus Status { get; private set; }

    /// <summary>Added to the readings of a replacement meter so usage stays continuous (Phase 2); 0 until then.</summary>
    public decimal Offset { get; private set; }

    public decimal LastValue { get; private set; }

    public DateTimeOffset LastReadAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>Readings recorded since the meter was loaded, for the store to insert.</summary>
    public IReadOnlyList<MeterReading> PendingReadings => pending;

    /// <summary>Events recorded since the meter was loaded, for the store to insert.</summary>
    public IReadOnlyList<MeterEvent> PendingEvents => pendingEvents;

    /// <summary>Called by the store once <see cref="PendingReadings"/> and <see cref="PendingEvents"/> are saved.</summary>
    public void ClearPendingReadings()
    {
        pending.Clear();
        pendingEvents.Clear();
    }

    /// <summary>A new meter with its initial reading as the first of its history, read at the start of the installation day (UTC).</summary>
    public static Meter Add(TimeProvider clock, TenantId tenant, NewMeter added)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(added);
        var at = clock.GetUtcNow();
        var meter = new Meter(EntityId.New<MeterId>(clock))
        {
            TenantId = tenant,
            AssetId = added.Asset,
            Kind = added.Kind,
            InitialReading = added.InitialReading,
            InstalledOn = added.InstalledOn,
            Status = MeterStatus.Ok,
            CreatedAt = at,
            ChangedAt = at,
        };
        meter.Raise(new MeterAdded(meter.Id.Value, added.Asset.Value, AssetRules.MeterKindCode(added.Kind), added.InitialReading, added.InstalledOn, added.Actor)
        {
            OccurredAt = at,
        });
        meter.Append(added.InitialReading, new DateTimeOffset(added.InstalledOn, TimeOnly.MinValue, TimeSpan.Zero), new Recorder(clock, added.Actor));
        return meter;
    }

    /// <summary>
    /// Records what the meter shows at <paramref name="readAt"/>: not before the last reading, neither in value nor in
    /// time, and not in the future. A failed or replaced meter takes no reading.
    /// </summary>
    public Result<MeterReading> Record(TimeProvider clock, decimal value, DateTimeOffset readAt, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != MeterStatus.Ok)
        {
            return MeterRules.NotCounting;
        }

        if (MeterRules.Value(value) is { } invalid)
        {
            return invalid;
        }

        if (readAt > clock.GetUtcNow() + MeterRules.ClockTolerance)
        {
            return MeterRules.ReadInFuture;
        }

        if (readAt < LastReadAt)
        {
            return MeterRules.ReadBeforeLast(LastReadAt);
        }

        if (value < LastValue)
        {
            return MeterRules.Decreased(LastValue);
        }

        return Append(value, readAt, new Recorder(clock, actor));
    }

    /// <summary>OK or failed; false when unchanged. Replacement is Phase 2.</summary>
    public Result<bool> SetStatus(TimeProvider clock, MeterStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (status == MeterStatus.Replaced || Status == MeterStatus.Replaced)
        {
            return MeterRules.ReplacementLater;
        }

        if (status == Status)
        {
            return false;
        }

        var from = Status;
        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(new MeterStatusChanged(Id.Value, AssetId.Value, MeterRules.StatusCode(from), MeterRules.StatusCode(status), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>
    /// Records a meter event (ADR-0036 §5) after its checks: not before the last reading, not in the future; REPLACED and
    /// RESET need both values, the value before not below the last reading of a counting meter, and move the offset by
    /// before − after (the value after becomes the last reading, a failed meter counts again); FAILED needs a counting
    /// meter and stops it; REPAIRED needs a failed meter and a value not below the last reading, and makes it count again.
    /// </summary>
    public Result<MeterEvent> RecordEvent(TimeProvider clock, MeterEventReport input, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(input);
        if (EventProblem(clock, input) is { } problem)
        {
            return problem;
        }

        var by = new Recorder(clock, actor);
        Result<(decimal? Before, decimal? After)> applied = input.Kind switch
        {
            MeterEventKind.Replaced or MeterEventKind.Reset => Restart(input, by),
            MeterEventKind.Failed => Fail(input, by),
            MeterEventKind.Repaired => Repair(input, by),
            _ => MeterRules.EventKindInvalid,
        };
        return applied.IsSuccess ? Recorded(input with { Before = applied.Value.Before, After = applied.Value.After }, by) : applied.Error;
    }

    /// <summary>The checks of any event, in this order: a meter still in use, the reason, the photos, the time, the values.</summary>
    private Error? EventProblem(TimeProvider clock, MeterEventReport input)
    {
        if (Status == MeterStatus.Replaced)
        {
            return MeterRules.NotCounting;
        }

        if ((MeterRules.EventReason(input.Reason) ?? MeterRules.EventPhotos(input.Photos)) is { } bad)
        {
            return bad;
        }

        return TimeProblem(clock, input.OccurredAt) ?? ValueProblem(input.Before) ?? ValueProblem(input.After);
    }

    /// <summary>Not in the future, and not before the last reading.</summary>
    private Error? TimeProblem(TimeProvider clock, DateTimeOffset occurredAt)
    {
        if (occurredAt > clock.GetUtcNow() + MeterRules.ClockTolerance)
        {
            return MeterRules.ReadInFuture;
        }

        return occurredAt < LastReadAt ? MeterRules.ReadBeforeLast(LastReadAt) : null;
    }

    private static Error? ValueProblem(decimal? value) => value is { } v ? MeterRules.Value(v) : null;

    /// <summary>
    /// REPLACED or RESET: both values; the value before not below the last reading of a counting meter. The offset moves
    /// by before − after, the value after becomes the last reading, and a failed meter counts again.
    /// </summary>
    private Result<(decimal? Before, decimal? After)> Restart(MeterEventReport input, Recorder by)
    {
        if (input.Before is not { } final || input.After is not { } initial)
        {
            return MeterRules.EventValuesMissing;
        }

        if (Status == MeterStatus.Ok && final < LastValue)
        {
            return MeterRules.Decreased(LastValue);
        }

        Offset += final - initial;
        SetCounting(by);
        Append(initial, input.OccurredAt, by);
        return (input.Before, input.After);
    }

    /// <summary>FAILED: a counting meter, the value shown (if any) not below the last reading; it stops counting.</summary>
    private Result<(decimal? Before, decimal? After)> Fail(MeterEventReport input, Recorder by)
    {
        if (Status != MeterStatus.Ok)
        {
            return MeterRules.NotCounting;
        }

        if (input.Before is { } shown && shown < LastValue)
        {
            return MeterRules.Decreased(LastValue);
        }

        SetStatus(by.Clock, MeterStatus.Failed, by.Actor);
        return (input.Before, (decimal?)null);
    }

    /// <summary>REPAIRED: a failed meter and a value after not below the last reading; it counts again from that value.</summary>
    private Result<(decimal? Before, decimal? After)> Repair(MeterEventReport input, Recorder by)
    {
        if (Status != MeterStatus.Failed)
        {
            return MeterRules.NotFailed;
        }

        if (input.After is not { } read)
        {
            return MeterRules.EventValuesMissing;
        }

        if (read < LastValue)
        {
            return MeterRules.Decreased(LastValue);
        }

        SetCounting(by);
        Append(read, input.OccurredAt, by);
        return ((decimal?)null, input.After);
    }

    /// <summary>The event as recorded (the values it keeps), pending for the store, and raised.</summary>
    private MeterEvent Recorded(MeterEventReport input, Recorder by)
    {
        var recorded = new MeterEvent
        {
            Id = EntityId.New<MeterId>(by.Clock).Value,
            TenantId = TenantId,
            MeterId = Id,
            AssetId = AssetId,
            Kind = input.Kind,
            OccurredAt = input.OccurredAt,
            ValueBefore = input.Before,
            ValueAfter = input.After,
            Reason = input.Reason!.Trim(),
            Photos = [.. input.Photos!],
            RecordedAt = by.Clock.GetUtcNow(),
            RecordedBy = by.Actor,
        };
        pendingEvents.Add(recorded);
        ChangedAt = recorded.RecordedAt;
        Raise(new MeterEventRecorded(
            Id.Value, AssetId.Value, recorded.Id, MeterRules.EventKindCode(input.Kind), input.OccurredAt, input.Before, input.After, recorded.Reason,
            recorded.Photos, by.Actor)
        { OccurredAt = ChangedAt });
        return recorded;
    }

    /// <summary>Who records, and the clock they record by.</summary>
    private readonly record struct Recorder(TimeProvider Clock, string? Actor);

    private void SetCounting(Recorder by)
    {
        if (Status == MeterStatus.Failed)
        {
            SetStatus(by.Clock, MeterStatus.Ok, by.Actor);
        }
    }

    private MeterReading Append(decimal value, DateTimeOffset readAt, Recorder by)
    {
        var reading = new MeterReading
        {
            Id = EntityId.New<MeterId>(by.Clock).Value,
            TenantId = TenantId,
            MeterId = Id,
            Value = value,
            ReadAt = readAt,
            RecordedAt = by.Clock.GetUtcNow(),
            RecordedBy = by.Actor,
        };
        pending.Add(reading);
        LastValue = value;
        LastReadAt = readAt;
        ChangedAt = reading.RecordedAt;
        Raise(new MeterReadingRecorded(Id.Value, AssetId.Value, reading.Id, value, readAt, by.Actor) { OccurredAt = ChangedAt });
        return reading;
    }
}
