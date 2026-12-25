using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Verification.Domain;

public readonly record struct ReviewItemId(Guid Value) : IEntityId<ReviewItemId>
{
    /// <summary>UUIDv7 order is creation order: the queue pages by it (oldest first among items of one state).</summary>
    public static bool operator <(ReviewItemId left, ReviewItemId right) => left.Value.CompareTo(right.Value) < 0;

    public static bool operator >(ReviewItemId left, ReviewItemId right) => left.Value.CompareTo(right.Value) > 0;

    public static bool operator <=(ReviewItemId left, ReviewItemId right) => left.Value.CompareTo(right.Value) <= 0;

    public static bool operator >=(ReviewItemId left, ReviewItemId right) => left.Value.CompareTo(right.Value) >= 0;

    public static ReviewItemId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public readonly record struct ReviewActionId(Guid Value) : IEntityId<ReviewActionId>
{
    public static ReviewActionId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// One decision on an item, append-only (ADR-0037 §2): who, what, why, and the hash of the record version it was about,
/// so the decision is bound to what the reviewer saw (§3).
/// </summary>
public sealed record ReviewAction : ITenantOwned
{
    public ReviewActionId Id { get; init; }

    public TenantId TenantId { get; init; }

    public ReviewItemId ItemId { get; init; }

    public required string Kind { get; init; }

    public string? Actor { get; init; }

    public string? ReasonCode { get; init; }

    public string? Comment { get; init; }

    public required string RecordHash { get; init; }

    /// <summary>The bulk approval this action belongs to (<see cref="ReviewBatch"/>), or null for a single decision.</summary>
    public ReviewBatchId? BatchId { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>
/// A record version submitted for review: what it is (type, ID, version, hash), where and by whom it was produced, the
/// asset and the time it covers, and the integrity flags it carries.
/// </summary>
public sealed record SubmittedRecord
{
    public required string RecordType { get; init; }

    public required Guid RecordId { get; init; }

    public required int RecordVersion { get; init; }

    public required string RecordHash { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid ProducedBy { get; init; }

    public Guid? AssetId { get; init; }

    public required DateTimeOffset CoveredFrom { get; init; }

    public DateTimeOffset? CoveredTo { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }
}

/// <summary>
/// A correction of a pending item's record (US-P2-VER-04): who and why, the new version and its hash, the field changes,
/// and whether the change is material (a second approver is then needed).
/// </summary>
public sealed record ItemCorrection
{
    public required string? Actor { get; init; }

    public required string? Reason { get; init; }

    public required int ToVersion { get; init; }

    public required string ToHash { get; init; }

    public required IReadOnlyList<CorrectionChange> Changes { get; init; }

    public required bool Material { get; init; }
}

/// <summary>Why an entry is rejected, as the reviewer wrote it: a code of <see cref="RejectionReasons"/> and a comment.</summary>
public sealed record Rejection(string? ReasonCode, string? Comment);

/// <summary>
/// One record version waiting for, or carrying, a decision (ADR-0037 §2). It keeps a snapshot of the facts the record
/// type gave when the version was submitted: who produced it, the asset and the time it covers, its flags and the hash
/// of the version as signed, so a decision is bound to exactly what the reviewer saw.
/// </summary>
public sealed class ReviewItem : AggregateRoot<ReviewItemId>, ITenantOwned
{
    private ReviewItem(ReviewItemId id)
        : base(id)
    {
    }

    // EF Core
    private ReviewItem()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string RecordType { get; private set; } = null!;

    public Guid RecordId { get; private set; }

    public int RecordVersion { get; private set; }

    /// <summary>The version's hash as signed (<c>sha256:</c> of its canonical form); a decision ledgers it.</summary>
    public string RecordHash { get; private set; } = null!;

    public Guid SiteId { get; private set; }

    /// <summary>The person who produced the record (the operator), for separation of duties.</summary>
    public Guid ProducedBy { get; private set; }

    public Guid? AssetId { get; private set; }

    public DateTimeOffset CoveredFrom { get; private set; }

    public DateTimeOffset? CoveredTo { get; private set; }

    /// <summary>The record's flags when it was submitted; bulk approval takes only items without any.</summary>
    public IReadOnlyList<string> Flags { get; private set; } = [];

    public string Status { get; private set; } = ReviewStatuses.Pending;

    /// <summary>For a corrected version's item: the controller who corrected it (never its second approver).</summary>
    public string? CorrectedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The policy version in force when the item was created (0: the defaults), kept whatever is published later (TC-P2-VER-007).</summary>
    public int PolicyVersion { get; private set; }

    /// <summary>When a decision is due (creation plus the policy's SLA); an item still waiting then escalates (slice 6).</summary>
    public DateTimeOffset DueAt { get; private set; }

    /// <summary>When the item was escalated for waiting past <see cref="DueAt"/>, or null; it escalates once.</summary>
    public DateTimeOffset? EscalatedAt { get; private set; }

    /// <summary>The queue's risk order (ADR-0038 §1): <see cref="ReviewRisk"/>, highest first.</summary>
    public int Risk { get; private set; }

    /// <summary>The row version (<c>xmin</c>, H-C1): two reviewers acting at once, one wins (TC-P2-VER-008).</summary>
    public uint Version { get; private set; }

    public static ReviewItem Submit(TimeProvider clock, TenantId tenant, SubmittedRecord record)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RecordType);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RecordHash);
        ArgumentNullException.ThrowIfNull(record.Flags);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.RecordVersion, 1);
        var at = clock.GetUtcNow();
        var item = new ReviewItem(EntityId.New<ReviewItemId>(clock))
        {
            TenantId = tenant,
            RecordType = record.RecordType,
            RecordId = record.RecordId,
            RecordVersion = record.RecordVersion,
            RecordHash = record.RecordHash,
            SiteId = record.SiteId,
            ProducedBy = record.ProducedBy,
            AssetId = record.AssetId,
            CoveredFrom = record.CoveredFrom,
            CoveredTo = record.CoveredTo,
            Flags = [.. record.Flags],
            Risk = record.Flags.Count > 0 ? ReviewRisk.Flagged : ReviewRisk.None,
            CreatedAt = at,
        };
        item.Raise(new ReviewItemCreated(item.Id.Value, record.RecordType, record.RecordId, record.RecordVersion, record.RecordHash, record.SiteId)
        {
            OccurredAt = at,
        });
        return item;
    }

    /// <summary>
    /// Pins the policy in force to a new item (US-P2-VER-05 AC2): its version and the due time; an unflagged item under a
    /// policy that auto-approves is approved by the policy at once (TC-P2-VER-006), and the action is returned.
    /// </summary>
    public ReviewAction? Pin(TimeProvider clock, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(policy);
        PolicyVersion = policy.Version;
        DueAt = CreatedAt.AddHours(policy.Terms.SlaHours);
        if (!AutoApproves(policy))
        {
            return null;
        }

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Approved;
        Raise(new ReviewItemAutoApproved(Id.Value, RecordId, RecordVersion, RecordHash, SiteId, policy.Version, policy.PublishedBy) { OccurredAt = at });
        return Action(clock, new Decision(ReviewActionKinds.AutoApprove, policy.Actor), at);
    }

    /// <summary>
    /// Escalates an item still waiting for a decision after its due time (US-P2-VER-06 AC1), once; null when it is not
    /// due, already decided or already escalated.
    /// </summary>
    public ReviewAction? Escalate(TimeProvider clock, DateTimeOffset now, string escalateTo)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!Escalates(now))
        {
            return null;
        }

        EscalatedAt = now;
        Risk = ReviewRisk.Overdue;
        Raise(new ReviewItemEscalated(Id.Value, RecordId, RecordVersion, SiteId, DueAt, escalateTo, PolicyVersion) { OccurredAt = now });
        return Action(clock, new Decision(ReviewActionKinds.Escalate, "sla", Comment: escalateTo), now);
    }

    /// <summary>The policy approves on its own, and this item is pending without a flag.</summary>
    private bool AutoApproves(EffectivePolicy policy)
    {
        if (!policy.Terms.AutoApprove || Flags.Count > 0)
        {
            return false;
        }

        return Status == ReviewStatuses.Pending;
    }

    /// <summary>Not escalated yet, due, and still waiting for a decision (pending or awaiting a second approval).</summary>
    private bool Escalates(DateTimeOffset now)
    {
        if (EscalatedAt is not null || now < DueAt)
        {
            return false;
        }

        return Status == ReviewStatuses.Pending || Status == ReviewStatuses.AwaitingSecond;
    }

    /// <summary>Approves a pending item (US-P2-VER-02); who may is the caller's business (permissions, separation of duties).</summary>
    public Result<ReviewAction> Approve(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != ReviewStatuses.Pending)
        {
            return ReviewRules.NotPending;
        }

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Approved;
        Raise(new ReviewItemApproved(Id.Value, RecordType, RecordId, RecordVersion, RecordHash, SiteId, actor) { OccurredAt = at });
        return Action(clock, new Decision(ReviewActionKinds.Approve, actor), at);
    }

    /// <summary>
    /// Approves a pending item as part of <paramref name="batch"/> (US-P2-VER-02 AC1, AC2): the batch's single ledger
    /// entry lists the item and its hash, so the item raises no event of its own.
    /// </summary>
    public Result<ReviewAction> ApproveIn(TimeProvider clock, ReviewBatchId batch, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != ReviewStatuses.Pending)
        {
            return ReviewRules.NotPending;
        }

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Approved;
        return Action(clock, new Decision(ReviewActionKinds.Approve, actor), at) with { BatchId = batch };
    }

    /// <summary>
    /// Records a correction of this pending item's version (US-P2-VER-04): this item is <c>corrected</c>; the item of the
    /// new version is returned, approved by the corrector, or awaiting a second approver when the change is material.
    /// </summary>
    public Result<(ReviewAction Action, ReviewItem Next)> Correct(TimeProvider clock, ItemCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(correction);
        ArgumentNullException.ThrowIfNull(correction.Changes);
        if (Status != ReviewStatuses.Pending)
        {
            return ReviewRules.NotPending;
        }

        var comment = ReviewRules.Comment(correction.Reason);
        if (!comment.IsSuccess)
        {
            return comment.Error;
        }

        var text = comment.Value;

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Corrected;
        Raise(new ReviewItemCorrected(
            Id.Value, RecordId, RecordVersion, correction.ToVersion, RecordHash, correction.ToHash, correction.Changes, text, correction.Material, SiteId, correction.Actor)
        {
            OccurredAt = at,
        });
        var next = Submit(clock, TenantId, Submitted() with { RecordVersion = correction.ToVersion, RecordHash = correction.ToHash });
        next.CorrectedBy = correction.Actor;
        next.PolicyVersion = PolicyVersion;
        next.DueAt = DueAt;
        next.Status = correction.Material ? ReviewStatuses.AwaitingSecond : ReviewStatuses.Approved;
        return (Action(clock, new Decision(ReviewActionKinds.Correct, correction.Actor, Comment: text), at), next);
    }

    /// <summary>This item's record as it was submitted.</summary>
    private SubmittedRecord Submitted() => new()
    {
        RecordType = RecordType,
        RecordId = RecordId,
        RecordVersion = RecordVersion,
        RecordHash = RecordHash,
        SiteId = SiteId,
        ProducedBy = ProducedBy,
        AssetId = AssetId,
        CoveredFrom = CoveredFrom,
        CoveredTo = CoveredTo,
        Flags = Flags,
    };

    /// <summary>The second approval of a material correction (US-P2-VER-04 AC3); never by the person who corrected it.</summary>
    public Result<ReviewAction> SecondApprove(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != ReviewStatuses.AwaitingSecond)
        {
            return ReviewRules.NoSecondApproval;
        }

        if (actor is not null && actor == CorrectedBy)
        {
            return ReviewRules.OwnCorrection;
        }

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Approved;
        Raise(new ReviewItemSecondApproved(Id.Value, RecordId, RecordVersion, RecordHash, SiteId, CorrectedBy, actor) { OccurredAt = at });
        return Action(clock, new Decision(ReviewActionKinds.SecondApprove, actor), at);
    }

    /// <summary>Rejects a pending item with a reason code and a comment (US-P2-VER-03 AC1).</summary>
    public Result<ReviewAction> Reject(TimeProvider clock, string? actor, Rejection rejection)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(rejection);
        if (Status != ReviewStatuses.Pending)
        {
            return ReviewRules.NotPending;
        }

        if (rejection.ReasonCode is not { } reasonCode || !RejectionReasons.All.Contains(reasonCode))
        {
            return ReviewRules.ReasonInvalid;
        }

        var comment = ReviewRules.Comment(rejection.Comment);
        if (!comment.IsSuccess)
        {
            return comment.Error;
        }

        var text = comment.Value;

        var at = clock.GetUtcNow();
        Status = ReviewStatuses.Rejected;
        Raise(new ReviewItemRejected(Id.Value, RecordType, RecordId, RecordVersion, RecordHash, SiteId, reasonCode, text, actor) { OccurredAt = at });
        return Action(clock, new Decision(ReviewActionKinds.Reject, actor, reasonCode, text), at);
    }

    /// <summary>What an action records: its kind, who (or <c>sla</c>), the rejection reason and the comment.</summary>
    private readonly record struct Decision(string Kind, string? Actor, string? ReasonCode = null, string? Comment = null);

    private ReviewAction Action(TimeProvider clock, Decision decision, DateTimeOffset at) => new()
    {
        Id = EntityId.New<ReviewActionId>(clock),
        TenantId = TenantId,
        ItemId = Id,
        Kind = decision.Kind,
        Actor = decision.Actor,
        ReasonCode = decision.ReasonCode,
        Comment = decision.Comment,
        RecordHash = RecordHash,
        At = at,
    };
}
