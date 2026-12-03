using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Domain;

public readonly record struct TicketReversalId(Guid Value) : IEntityId<TicketReversalId>
{
    public static TicketReversalId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Where a reversal stands (ADR-0051 §1–§2): asked at the desk, then countersigned or declined, once.</summary>
public enum ReversalStatus
{
    /// <summary>Asked for and signed at the desk; changes nothing yet (TC-P3-WB-005).</summary>
    Pending = 1,

    /// <summary>Countersigned by a controller: the original and its reversal weigh zero together.</summary>
    Effective = 2,

    /// <summary>Declined with a reason: the original stands and may be reversed again.</summary>
    Declined = 3,
}

/// <summary>
/// A reversal as the desk signed it (ADR-0051 §1): its ID and the original ticket, the reason, who signed it on which
/// desk, the envelope and its record hash, and the sync command that brought it.
/// </summary>
public sealed record ReversalRequest
{
    public required TicketReversalId Id { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid DeviceId { get; init; }

    public required string Reason { get; init; }

    public required Guid Weighmaster { get; init; }

    public required Guid EnvelopeId { get; init; }

    public required Guid CommandId { get; init; }

    /// <summary>The signed record's hash (<c>sha256:</c>), which the countersignature is bound to.</summary>
    public required string RecordHash { get; init; }
}

/// <summary>What a corrected ticket replaces (ADR-0051 §3, US-P3-WB-02 AC2): the original ticket and its reversal.</summary>
public sealed record TicketCorrection
{
    public required Guid TicketId { get; init; }

    public required Guid ReversalId { get; init; }
}

/// <summary>What a ticket counts for in a total (ADR-0051 §3): its net and amount, or nothing once its reversal is effective.</summary>
public sealed record CountedQuantity
{
    public required decimal NetKg { get; init; }

    public required decimal Amount { get; init; }
}

/// <summary>The rules of a reversal (ADR-0051 §1–§3): a reason, the desk's own site, once at a time, and four eyes.</summary>
public static class ReversalRules
{
    public const int ReasonMaxLength = 500;

    public static readonly Error ReasonInvalid = Error.Validation(
        "weighbridge.reversal_reason_invalid", $"Say why the ticket is reversed (1 to {ReasonMaxLength} characters).");

    public static readonly Error OtherSite = Error.Validation(
        "weighbridge.reversal_other_site", "A desk reverses only the tickets of its own site.");

    public static readonly Error AlreadyReversed = Error.Conflict(
        "weighbridge.ticket_already_reversed", "This ticket is already reversed, or a reversal of it is waiting for a controller.");

    public static readonly Error Decided = Error.Conflict(
        "weighbridge.reversal_decided", "This reversal was already countersigned or declined.");

    /// <summary>Four eyes (TC-P3-WB-021): neither the reversal's weighmaster nor the original's decides on it.</summary>
    public static readonly Error OwnReversal = Error.Forbidden(
        "weighbridge.reversal_own", "Another person decides on a reversal: not the weighmaster who signed it or the original ticket.");

    /// <summary>A corrected ticket names an effective reversal of the ticket it corrects, at the desk's own site (US-P3-WB-02 AC2).</summary>
    public static readonly Error CorrectionInvalid = Error.Validation(
        "weighbridge.correction_invalid", "A corrected ticket names a countersigned reversal of the ticket it corrects, at this site.");

    /// <summary>One corrected ticket per reversal.</summary>
    public static readonly Error CorrectionExists = Error.Conflict(
        "weighbridge.correction_exists", "Another ticket already corrects this reversal.");

    /// <summary>
    /// Null when <paramref name="reversal"/> is the effective reversal of the ticket <paramref name="correction"/> names, made
    /// at <paramref name="siteId"/>: a pending or declined reversal leaves the original standing, so it has nothing to correct.
    /// </summary>
    public static Error? Corrects(TicketCorrection correction, TicketReversal? reversal, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(correction);
        var effective = reversal is { Status: ReversalStatus.Effective } found && found.TicketId.Value == correction.TicketId;
        return effective && reversal!.SiteId == siteId ? null : CorrectionInvalid;
    }

    /// <summary>A reason of 1 to <see cref="ReasonMaxLength"/> characters, spaces around it not counted.</summary>
    public static bool IsReason(string? reason) => (reason?.Trim().Length ?? 0) is > 0 and <= ReasonMaxLength;

    /// <summary>
    /// Null when <paramref name="person"/> (the decider's field account; null for an office account, which signed
    /// nothing) is neither the reversal's weighmaster nor the original ticket's.
    /// </summary>
    public static Error? FourEyes(Guid? person, TicketReversal reversal, ScaleTicket original)
    {
        ArgumentNullException.ThrowIfNull(reversal);
        ArgumentNullException.ThrowIfNull(original);
        Guid[] signers = [reversal.Weighmaster, original.Weighmaster];
        return person is { } someone && signers.Contains(someone) ? OwnReversal : null;
    }

    /// <summary>
    /// What a ticket counts for: its own net and amount, or zero once a reversal of it is effective (the reversal counts as
    /// their negation, so the pair adds to nothing). A pending or declined reversal changes nothing.
    /// </summary>
    public static CountedQuantity Counted(ScaleTicket ticket, ReversalStatus? reversal)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var reversed = reversal == ReversalStatus.Effective ? 0m : 1m;
        return new CountedQuantity { NetKg = ticket.Amounts.NetKg * reversed, Amount = ticket.Amounts.Amount * reversed };
    }
}

[EventType("weighbridge.ticket_reversal_requested.v1")]
[AuditSubject("ticket_reversal", nameof(ReversalId))]
public sealed record TicketReversalRequested : DomainEvent
{
    public required Guid ReversalId { get; init; }

    public required Guid TicketId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid Weighmaster { get; init; }

    public required string Reason { get; init; }

    public required string RecordHash { get; init; }
}

/// <summary>The controller's decision (ADR-0051 §2), bound to the signed request by its record hash.</summary>
[EventType("weighbridge.ticket_reversal_decided.v1")]
[AuditSubject("ticket_reversal", nameof(ReversalId))]
public sealed record TicketReversalDecided : DomainEvent
{
    public required Guid ReversalId { get; init; }

    public required Guid TicketId { get; init; }

    /// <summary><c>countersigned</c> or <c>declined</c>.</summary>
    public required string Decision { get; init; }

    public required string RecordHash { get; init; }

    public string? By { get; init; }

    public string? Reason { get; init; }
}

/// <summary>
/// A ticket's reversal (US-P3-WB-02, ADR-0051): its own signed record, asked for at the desk and pending until a controller
/// countersigns or declines it. The original ticket is never changed; what was signed never changes either, only the
/// decision is added, once.
/// </summary>
public sealed class TicketReversal : AggregateRoot<TicketReversalId>, ITenantOwned
{
    private TicketReversal(TicketReversalId id)
        : base(id)
    {
    }

    // EF Core
    private TicketReversal()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid DeviceId { get; private set; }

    public ScaleTicketId TicketId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public Guid Weighmaster { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = string.Empty;

    public DateTimeOffset RequestedAt { get; private set; }

    public ReversalStatus Status { get; private set; }

    /// <summary>Who decided (the portal account's subject).</summary>
    public string? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DeclineReason { get; private set; }

    public uint Version { get; private set; }

    /// <summary>A reversal of <paramref name="original"/> from the desk's signed request: a reason, and the desk's own site.</summary>
    public static Result<TicketReversal> Request(TimeProvider clock, TenantId tenant, ReversalRequest request, ScaleTicket original)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(original);
        if (!ReversalRules.IsReason(request.Reason))
        {
            return ReversalRules.ReasonInvalid;
        }

        return original.SiteId == request.SiteId ? Requested(clock, tenant, request, original.Id) : ReversalRules.OtherSite;
    }

    private static TicketReversal Requested(TimeProvider clock, TenantId tenant, ReversalRequest request, ScaleTicketId original)
    {
        var reversal = new TicketReversal(request.Id)
        {
            TenantId = tenant,
            SiteId = request.SiteId,
            DeviceId = request.DeviceId,
            TicketId = original,
            Reason = request.Reason.Trim(),
            Weighmaster = request.Weighmaster,
            EnvelopeId = request.EnvelopeId,
            CommandId = request.CommandId,
            RecordHash = request.RecordHash,
            RequestedAt = clock.GetUtcNow(),
            Status = ReversalStatus.Pending,
        };
        reversal.Raise(new TicketReversalRequested
        {
            ReversalId = reversal.Id.Value,
            TicketId = original.Value,
            SiteId = reversal.SiteId,
            Weighmaster = reversal.Weighmaster,
            Reason = reversal.Reason,
            RecordHash = reversal.RecordHash,
            OccurredAt = reversal.RequestedAt,
        });
        return reversal;
    }

    /// <summary>The controller agrees: the reversal becomes effective.</summary>
    public Error? Countersign(TimeProvider clock, string? by) => Decide(clock, by, ReversalStatus.Effective, null);

    /// <summary>The controller refuses, with a reason: the original stands.</summary>
    public Error? Decline(TimeProvider clock, string? by, string? reason) =>
        ReversalRules.IsReason(reason) ? Decide(clock, by, ReversalStatus.Declined, reason!.Trim()) : ReversalRules.ReasonInvalid;

    private Error? Decide(TimeProvider clock, string? by, ReversalStatus decision, string? reason)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != ReversalStatus.Pending)
        {
            return ReversalRules.Decided;
        }

        Status = decision;
        DecidedBy = by;
        DecidedAt = clock.GetUtcNow();
        DeclineReason = reason;
        Raise(new TicketReversalDecided
        {
            ReversalId = Id.Value,
            TicketId = TicketId.Value,
            Decision = decision == ReversalStatus.Effective ? "countersigned" : "declined",
            RecordHash = RecordHash,
            By = by,
            Reason = reason,
            OccurredAt = DecidedAt.Value,
        });
        return null;
    }
}
