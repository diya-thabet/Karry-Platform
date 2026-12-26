using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>Why a machine was not running (US-P4-MNT-11 AC1). Only maintenance causes reduce availability (kpi-1).</summary>
public static class DowntimeCauses
{
    public const string Mechanical = "mechanical";
    public const string Electrical = "electrical";
    public const string Operational = "operational";
    public const string Weather = "weather";
    public const string NoMaterial = "no_material";
    public const string PlannedMaintenance = "planned_maintenance";

    public static IReadOnlyList<string> All { get; } = [Mechanical, Electrical, Operational, Weather, NoMaterial, PlannedMaintenance];

    /// <summary>Maintenance downtime, planned or not; the rest is standby: listed, never in availability, MTBF or MTTR.</summary>
    public static bool IsMaintenance(string cause) => cause is Mechanical or Electrical or PlannedMaintenance;
}

/// <summary>Who or what recorded the event.</summary>
public static class DowntimeSources
{
    public const string WorkOrder = "work_order";
    public const string ShiftStoppage = "shift_stoppage";
    public const string Manual = "manual";
}

/// <summary>What a person gives for an event no source knows.</summary>
public sealed record NewDowntime
{
    public required Guid AssetId { get; init; }

    public required Guid SiteId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public required string Cause { get; init; }

    public string Note { get; init; } = "";
}

/// <summary>A person said when the machine of a stop they recorded ran again.</summary>
[EventType("maintenance.downtime_ended.v1")]
[AuditSubject("asset", nameof(AssetId), Site = nameof(SiteId))]
public sealed record DowntimeEnded(Guid DowntimeId, Guid AssetId, Guid SiteId, DateTimeOffset EndedAt, string? Actor) : DomainEvent;

/// <summary>
/// A time a machine was down: a start, an end (open while it still is), a cause and the source that recorded it. A source opens
/// and closes its events; a person ends those they recorded, and may correct any cause. Tenant-owned (RLS). One event per work order (unique on it).
/// </summary>
public sealed class DowntimeEvent : ITenantOwned, IHasDomainEvents
{
    private readonly List<DomainEvent> domainEvents = [];

    public const int NoteMaxLength = 200;

    public static readonly Error CauseInvalid = Error.Validation("maintenance.downtime_cause_invalid", "The cause is mechanical, electrical, operational, weather, no_material or planned_maintenance.");

    public static readonly Error TimesInvalid = Error.Validation("maintenance.downtime_times_invalid", "It starts in the past, ends after it started, and lasts less than a year.");

    public static readonly Error NoteTooLong = Error.Validation("maintenance.downtime_note_invalid", $"The note is at most {NoteMaxLength} characters.");

    public static readonly Error NotFound = Error.NotFound("maintenance.downtime_not_found", "No such downtime on your sites.");

    public static readonly Error EndInvalid = Error.Validation("maintenance.downtime_end_invalid", "A stop ends after it started, and not in the future.");

    public static readonly Error EndRefused = Error.Conflict("maintenance.downtime_end_refused", "Only a stop recorded by hand and still open can be ended.");

    public DowntimeEvent(TenantId tenantId, Guid id, Guid assetId, Guid siteId)
    {
        Id = id;
        TenantId = tenantId;
        AssetId = assetId;
        SiteId = siteId;
    }

    // EF Core
    private DowntimeEvent()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid AssetId { get; private set; }

    public Guid SiteId { get; private set; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; private set; }

    public string Cause { get; private set; } = "";

    public string Source { get; init; } = DowntimeSources.Manual;

    /// <summary>The work order that made it, when it is one's.</summary>
    public Guid? WorkOrderId { get; init; }

    /// <summary>The start is an approximation (a shift stoppage has minutes, not a start).</summary>
    public bool Placed { get; init; }

    public string Note { get; init; } = "";

    public string AggregateKey => $"{nameof(DowntimeEvent)}:{Id}";

    public IReadOnlyList<DomainEvent> DomainEvents => domainEvents;

    public void ClearDomainEvents() => domainEvents.Clear();

    /// <summary>An event a person records, after the fact.</summary>
    public static Result<DowntimeEvent> Record(TimeProvider clock, TenantId tenant, NewDowntime input)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(input);
        var now = clock.GetUtcNow();
        if (Refusal(input, now) is { } refused)
        {
            return refused;
        }

        return new DowntimeEvent(tenant, Guid.CreateVersion7(now), input.AssetId, input.SiteId)
        {
            StartedAt = input.StartedAt,
            EndedAt = input.EndedAt,
            Cause = input.Cause,
            Note = input.Note.Trim(),
        };
    }

    /// <summary>The first rule the event breaks, or null.</summary>
    private static Error? Refusal(NewDowntime input, DateTimeOffset now)
    {
        if (!DowntimeCauses.All.Contains(input.Cause))
        {
            return CauseInvalid;
        }

        if (!TimesFit(input, now))
        {
            return TimesInvalid;
        }

        return input.Note.Trim().Length > NoteMaxLength ? NoteTooLong : null;
    }

    /// <summary>Started and ended in the past, in that order, for less than a year; one still open runs to now.</summary>
    private static bool TimesFit(NewDowntime input, DateTimeOffset now)
    {
        var end = input.EndedAt ?? now;
        var span = end - input.StartedAt;
        return end <= now && span > TimeSpan.Zero && span <= TimeSpan.FromDays(365);
    }

    /// <summary>A work order's event: it opens where the machine stopped and is open until <see cref="Follow"/> says otherwise.</summary>
    internal static DowntimeEvent OfWork(TenantId tenant, DowntimeWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return new DowntimeEvent(tenant, Guid.CreateVersion7(work.StartedAt), work.AssetId, work.SiteId)
        {
            StartedAt = work.StartedAt,
            Source = DowntimeSources.WorkOrder,
            WorkOrderId = work.WorkOrderId,
            Cause = work.Cause,
        };
    }

    /// <summary>A shift stop's event: computed, never stored (<see cref="StoppageDowntime"/>).</summary>
    internal static DowntimeEvent OfStop(MachineAt machine, DateTimeOffset from, DateTimeOffset to, string cause) =>
        new(machine.Tenant, Guid.CreateVersion7(from), machine.AssetId, machine.SiteId)
        {
            StartedAt = from,
            EndedAt = to,
            Cause = cause,
            Source = DowntimeSources.ShiftStoppage,
            Placed = true,
        };

    /// <summary>The source says when the machine ran again (null while it has not): a rework opens it again.</summary>
    public void Follow(DateTimeOffset? end) =>
        EndedAt = end is { } at ? (at > StartedAt ? at : StartedAt.AddSeconds(1)) : null;

    /// <summary>
    /// A person says when the machine ran again, for a stop recorded by hand: a work order ends its own. However long it
    /// lasted: a stop left open for more than a year still has to end.
    /// </summary>
    public Result<bool> End(Doer by, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (Source != DowntimeSources.Manual || EndedAt is not null)
        {
            return EndRefused;
        }

        var now = by.Clock.GetUtcNow();
        if (end <= StartedAt || end > now)
        {
            return EndInvalid;
        }

        EndedAt = end;
        domainEvents.Add(new DowntimeEnded(Id, AssetId, SiteId, end, by.Actor) { OccurredAt = now });
        return true;
    }

    /// <summary>A person sets what really stopped the machine.</summary>
    public Result<bool> Correct(string cause)
    {
        if (!DowntimeCauses.All.Contains(cause))
        {
            return CauseInvalid;
        }

        Cause = cause;
        return true;
    }
}
