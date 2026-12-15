using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct ProcurementAlertId(Guid Value) : IEntityId<ProcurementAlertId>
{
    public static ProcurementAlertId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>When a replacement has to be ordered (engine §10.5, GE-12).</summary>
public static class Procurement
{
    public const int DefaultBufferDays = 7;
    public const int MaxBufferDays = 365;

    public static readonly Error BufferInvalid = Error.Validation("maintenance.buffer_invalid", $"The buffer is 0 to {MaxBufferDays} days.");
}

/// <summary>A part's remaining days against what getting a new one takes.</summary>
public sealed record Supply
{
    public required int DaysLeft { get; init; }

    public required int LeadTimeDays { get; init; }

    public required int BufferDays { get; init; }

    /// <summary>No more days left than it takes to get the replacement, plus the buffer.</summary>
    public bool Due => DaysLeft <= (long)LeadTimeDays + BufferDays;

    /// <summary>The last day to order so that the part arrives the buffer ahead; in the past when it is already late.</summary>
    public DateOnly OrderBy(DateOnly today) => today.AddDays(DaysLeft - LeadTimeDays - BufferDays);
}

/// <summary>Who does something to an alert, and by which clock.</summary>
public sealed record Doer(TimeProvider Clock, string? Actor);

/// <summary>What an alert was raised on, as it was then (US-P4-MNT-12 AC2).</summary>
public sealed record AlertFigures
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required Guid SiteId { get; init; }

    public required string PartName { get; init; }

    public required string Position { get; init; }

    public required int DaysLeft { get; init; }

    /// <summary>The rating that runs out first.</summary>
    public required string Unit { get; init; }

    public required bool Estimated { get; init; }

    /// <summary>Null when the catalogue has none; counted as 0.</summary>
    public int? LeadTimeDays { get; init; }

    public required int BufferDays { get; init; }

    public required DateOnly OrderBy { get; init; }

    public string? Supplier { get; init; }

    public required IReadOnlyList<string> PartNumbers { get; init; }

    public required string Formula { get; init; }
}

public enum AlertStatus
{
    Open = 1,
    Acknowledged = 2,
    Ordered = 3,
    Received = 4,
    Closed = 5,
    Dismissed = 6,
}

/// <summary>What a person does to an alert, with the order's reference or the reason where one is asked.</summary>
public sealed record AlertStep(string Action, string? Reference, string? Reason);

[EventType("maintenance.alert_raised.v1")]
[AuditSubject("procurement_alert", nameof(AlertId), Site = nameof(SiteId))]
public sealed record ProcurementAlertRaised(Guid AlertId, Guid InstallationId, Guid SiteId, AlertFigures Figures, string? Actor) : DomainEvent;

[EventType("maintenance.alert_changed.v1")]
[AuditSubject("procurement_alert", nameof(AlertId), Site = nameof(SiteId))]
public sealed record ProcurementAlertChanged(Guid AlertId, Guid SiteId, string Status, string? Note, bool InStock, string? Actor) : DomainEvent;

[EventType("maintenance.alert_overdue.v1")]
[AuditSubject("procurement_alert", nameof(AlertId), Site = nameof(SiteId))]
public sealed record ProcurementAlertOverdue(Guid AlertId, Guid SiteId, AlertFigures Figures, string? Actor) : DomainEvent;

/// <summary>The order of one fitted part's replacement, from the alert to its arrival. Tenant-owned (RLS), never deleted.</summary>
public sealed class ProcurementAlert : AggregateRoot<ProcurementAlertId>, ITenantOwned
{
    public const int NoteMaxLength = 200;

    public static readonly Error ActionInvalid = Error.Validation("maintenance.alert_action_invalid", "The action is acknowledge, order, receive, close or dismiss.");

    public static readonly Error StepRefused = Error.Conflict("maintenance.alert_step_refused", "The alert cannot do this from the state it is in.");

    public static readonly Error ReferenceRequired = Error.Validation("maintenance.order_reference_required", $"Give the order's reference, {NoteMaxLength} characters at most.");

    public static readonly Error ReasonRequired = Error.Validation("maintenance.dismiss_reason_required", $"Say why, in {NoteMaxLength} characters at most.");

    /// <summary>Each action: the states it starts from and the state it leads to.</summary>
    private static readonly Dictionary<string, (AlertStatus[] From, AlertStatus To)> Steps = new(StringComparer.Ordinal)
    {
        ["acknowledge"] = ([AlertStatus.Open], AlertStatus.Acknowledged),
        ["order"] = ([AlertStatus.Open, AlertStatus.Acknowledged], AlertStatus.Ordered),
        ["receive"] = ([AlertStatus.Ordered], AlertStatus.Received),
        ["close"] = ([AlertStatus.Received], AlertStatus.Closed),
        ["dismiss"] = ([AlertStatus.Open, AlertStatus.Acknowledged, AlertStatus.Ordered], AlertStatus.Dismissed),
    };

    private ProcurementAlert(ProcurementAlertId id, TenantId tenantId, Guid installationId, AlertFigures figures)
        : base(id)
    {
        TenantId = tenantId;
        InstallationId = installationId;
        SiteId = figures.SiteId;
        Figures = figures;
        Status = AlertStatus.Open;
    }

    // EF Core
    private ProcurementAlert()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid InstallationId { get; private set; }

    public Guid SiteId { get; private set; }

    public AlertFigures Figures { get; private set; } = null!;

    public AlertStatus Status { get; private set; }

    public string? OrderReference { get; private set; }

    public string? DismissReason { get; private set; }

    /// <summary>The replacement is already in the store: nothing to order (manual until P5).</summary>
    public bool InStock { get; private set; }

    public DateTimeOffset RaisedAt { get; private set; }

    /// <summary>When the passing of the order date was told, once.</summary>
    public DateTimeOffset? EscalatedAt { get; private set; }

    public uint Version { get; private set; }

    public bool Finished => Status is AlertStatus.Closed or AlertStatus.Dismissed;

    public static ProcurementAlert Raise(Doer by, TenantId tenant, (Guid InstallationId, AlertFigures Figures) due)
    {
        ArgumentNullException.ThrowIfNull(by);
        var (installationId, figures) = due;
        var now = by.Clock.GetUtcNow();
        var alert = new ProcurementAlert(EntityId.New<ProcurementAlertId>(by.Clock), tenant, installationId, figures) { RaisedAt = now };
        alert.Raise(new ProcurementAlertRaised(alert.Id.Value, installationId, figures.SiteId, figures, by.Actor) { OccurredAt = now });
        return alert;
    }

    public Result<bool> Take(Doer by, AlertStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!Steps.TryGetValue(step.Action, out var allowed))
        {
            return ActionInvalid;
        }

        if (!allowed.From.Contains(Status))
        {
            return StepRefused;
        }

        if (Missing(allowed.To, step) is { } error)
        {
            return error;
        }

        OrderReference = allowed.To == AlertStatus.Ordered ? step.Reference!.Trim() : OrderReference;
        DismissReason = allowed.To == AlertStatus.Dismissed ? step.Reason!.Trim() : DismissReason;
        Status = allowed.To;
        Changed(by, allowed.To == AlertStatus.Dismissed ? DismissReason : OrderReference);
        return true;
    }

    /// <summary>Marks or unmarks the replacement as in stock; false when nothing changes.</summary>
    public Result<bool> Stock(Doer by, bool inStock)
    {
        if (Finished)
        {
            return StepRefused;
        }

        if (InStock == inStock)
        {
            return false;
        }

        InStock = inStock;
        Changed(by, null);
        return true;
    }

    /// <summary>Nothing ordered yet, and nothing on the shelf.</summary>
    private bool StillToOrder => !InStock && Status is AlertStatus.Open or AlertStatus.Acknowledged;

    /// <summary>
    /// Tells, once, that the date to order by has passed with nothing ordered and nothing in stock (MNT-12 AC5); false
    /// when there is nothing to tell.
    /// </summary>
    public bool Escalate(Doer by)
    {
        ArgumentNullException.ThrowIfNull(by);
        var now = by.Clock.GetUtcNow();
        if (EscalatedAt is not null || !StillToOrder)
        {
            return false;
        }

        if (Figures.OrderBy >= DateOnly.FromDateTime(now.UtcDateTime))
        {
            return false;
        }

        EscalatedAt = now;
        Raise(new ProcurementAlertOverdue(Id.Value, SiteId, Figures, by.Actor) { OccurredAt = now });
        return true;
    }

    /// <summary>The part it was about has been taken off: the cycle is over, whatever the order's state.</summary>
    public void PartRemoved(Doer by)
    {
        if (Finished)
        {
            return;
        }

        Status = AlertStatus.Closed;
        Changed(by, "part_removed");
    }

    private static Error? Missing(AlertStatus to, AlertStep step) => to switch
    {
        AlertStatus.Ordered when !Said(step.Reference) => ReferenceRequired,
        AlertStatus.Dismissed when !Said(step.Reason) => ReasonRequired,
        _ => null,
    };

    private static bool Said(string? text) => !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= NoteMaxLength;

    private void Changed(Doer by, string? note)
    {
        ArgumentNullException.ThrowIfNull(by);
        var status = Status.ToString().ToLowerInvariant();
        Raise(new ProcurementAlertChanged(Id.Value, SiteId, status, note, InStock, by.Actor) { OccurredAt = by.Clock.GetUtcNow() });
    }
}
