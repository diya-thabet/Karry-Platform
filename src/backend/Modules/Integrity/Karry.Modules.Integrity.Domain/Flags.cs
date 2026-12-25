using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Integrity.Domain;

public readonly record struct IntegrityFlagId(Guid Value) : IEntityId<IntegrityFlagId>
{
    /// <summary>UUIDv7 order is creation order: the flag list pages by it (newest first).</summary>
    public static bool operator <(IntegrityFlagId left, IntegrityFlagId right) => left.Value.CompareTo(right.Value) < 0;

    public static bool operator >(IntegrityFlagId left, IntegrityFlagId right) => left.Value.CompareTo(right.Value) > 0;

    public static bool operator <=(IntegrityFlagId left, IntegrityFlagId right) => left.Value.CompareTo(right.Value) <= 0;

    public static bool operator >=(IntegrityFlagId left, IntegrityFlagId right) => left.Value.CompareTo(right.Value) >= 0;

    public static IntegrityFlagId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>An entity a flag is about or linked to (ADR-0036 §2).</summary>
public sealed record SubjectRef(string Type, Guid Id);

/// <summary>
/// A flag to open: the rule and its severity, what it is about, and what tells it apart from the rule's other findings on
/// the same subject.
/// </summary>
public sealed record FlagDraft(string Rule, string Severity, SubjectRef Subject, string Key)
{
    public Guid? SiteId { get; init; }

    public IReadOnlyList<SubjectRef> Related { get; init; } = [];

    public IReadOnlyList<string> Evidence { get; init; } = [];

    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// What a rule found (ADR-0036 §2): opened once per subject, rule and key, closed with a reason, never deleted or
/// reopened (a new finding is a new flag). Severity and the explanation's values are kept as found.
/// </summary>
public sealed class IntegrityFlag : AggregateRoot<IntegrityFlagId>, ITenantOwned
{
    public const string Reevaluated = "re-evaluated";

    /// <summary>Continuity (RULE-FO-01): the only rule a person settles with a reason (ADR-0037 §7).</summary>
    public const string ContinuityRule = "RULE-FO-01";

    /// <summary>FRAUD_SUSPECTED (RULE-FO-11): a gap settled as unexplained or left open beyond 48 h.</summary>
    public const string FraudRule = "RULE-FO-11";

    /// <summary>Why RULE-FO-11 was raised: a person said the gap is unexplained, or nobody settled it in time.</summary>
    public const string FraudUnexplained = "unexplained";

    public const string FraudUnsettled = "unsettled_48h";

    /// <summary>How long a continuity gap may stay open before RULE-FO-11 (US-P2-FO-08 AC2).</summary>
    public static readonly TimeSpan SettleWithin = TimeSpan.FromHours(48);

    private IntegrityFlag(IntegrityFlagId id)
        : base(id)
    {
    }

    // EF Core
    private IntegrityFlag()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Rule { get; private set; } = null!;

    public string Severity { get; private set; } = null!;

    public string SubjectType { get; private set; } = null!;

    public Guid SubjectId { get; private set; }

    public string Key { get; private set; } = null!;

    public Guid? SiteId { get; private set; }

    public IReadOnlyList<SubjectRef> Related { get; private set; } = [];

    public IReadOnlyList<string> Evidence { get; private set; } = [];

    public IReadOnlyDictionary<string, string> Details { get; private set; } = new Dictionary<string, string>();

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public string? CloseReason { get; private set; }

    public string? ClosedBy { get; private set; }

    /// <summary>The reason of a settlement waiting for a second approval (ADR-0037 §7), else null.</summary>
    public string? SettlementReason { get; private set; }

    public string? SettlementComment { get; private set; }

    public string? SettlementProposedBy { get; private set; }

    public DateTimeOffset? SettlementProposedAt { get; private set; }

    /// <summary>When RULE-FO-11 was raised about this gap (settled as unexplained, or open beyond 48 h): at most once.</summary>
    public DateTimeOffset? FraudSuspectedAt { get; private set; }

    /// <summary>The case handling this flag (ADR-0048); a flag is in at most one.</summary>
    public IntegrityCaseId? CaseId { get; private set; }

    /// <summary>Row version (<c>xmin</c>) for <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public bool IsOpen => ClosedAt is null;

    public static IntegrityFlag Open(TimeProvider clock, TenantId tenant, FlagDraft draft)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var at = clock.GetUtcNow();
        var subject = draft.Subject;
        var flag = new IntegrityFlag(EntityId.New<IntegrityFlagId>(clock))
        {
            TenantId = tenant,
            Rule = draft.Rule,
            Severity = draft.Severity,
            SubjectType = subject.Type,
            SubjectId = subject.Id,
            Key = draft.Key,
            SiteId = draft.SiteId,
            Related = draft.Related,
            Evidence = draft.Evidence,
            Details = draft.Details,
            OpenedAt = at,
        };
        flag.Raise(new FlagOpened(flag.Id.Value, draft.Rule, draft.Severity, subject.Type, subject.Id, draft.Key, draft.SiteId) { OccurredAt = at });
        return flag;
    }

    /// <summary>Puts an open flag that no case has into this one.</summary>
    public Error? AttachTo(IntegrityCaseId caseId)
    {
        if (!IsOpen || CaseId is not null)
        {
            return CaseErrors.FlagTaken;
        }

        CaseId = caseId;
        return null;
    }

    /// <summary>Closes an open flag with its reason; a closed flag stays as it is.</summary>
    public void Close(TimeProvider clock, string reason, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!IsOpen)
        {
            return;
        }

        var at = clock.GetUtcNow();
        ClosedAt = at;
        CloseReason = reason;
        ClosedBy = actor;
        Raise(new FlagClosed(Id.Value, Rule, reason, actor) { OccurredAt = at });
    }

    /// <summary>
    /// The first person settles an open continuity gap with a reason and what happened; another person approves it
    /// (<see cref="ConfirmSettlement"/>). A data-entry error is corrected instead (ADR-0037 §7).
    /// </summary>
    public Error? ProposeSettlement(TimeProvider clock, GapExplanation explanation, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(explanation);
        if (!IsOpen || Rule != ContinuityRule)
        {
            return SettlementErrors.NotSettleable;
        }

        if (SettlementErrors.Refusal(explanation, out var said) is { } refused)
        {
            return refused;
        }

        if (SettlementReason is not null)
        {
            return SettlementErrors.AlreadyProposed;
        }

        var at = clock.GetUtcNow();
        SettlementReason = explanation.Reason;
        SettlementComment = said;
        SettlementProposedBy = actor;
        SettlementProposedAt = at;
        Raise(new FlagSettlementProposed(Id.Value, Rule, explanation.Reason, said, actor) { OccurredAt = at });
        return null;
    }

    /// <summary>Another person than the proposer approves the settlement: the gap closes as settled, its key is never raised again.</summary>
    public Error? ConfirmSettlement(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!IsOpen || SettlementReason is not { } reason)
        {
            return SettlementErrors.NothingProposed;
        }

        if (actor is null || string.Equals(actor, SettlementProposedBy, StringComparison.Ordinal))
        {
            return SettlementErrors.OwnProposal;
        }

        Close(clock, SettlementReasons.ClosePrefix + reason, actor);
        return null;
    }

    /// <summary>The settlement is not approved (or withdrawn by its proposer): the gap stays open, the proposal is gone.</summary>
    public Error? DeclineSettlement(TimeProvider clock, string? comment, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!IsOpen || SettlementReason is not { } reason)
        {
            return SettlementErrors.NothingProposed;
        }

        var said = comment?.Trim();
        if (said is { Length: > SettlementErrors.CommentMax })
        {
            return SettlementErrors.CommentRequired;
        }

        var at = clock.GetUtcNow();
        SettlementReason = null;
        SettlementComment = null;
        SettlementProposedBy = null;
        SettlementProposedAt = null;
        Raise(new FlagSettlementDeclined(Id.Value, Rule, reason, string.IsNullOrEmpty(said) ? null : said, actor) { OccurredAt = at });
        return null;
    }

    /// <summary>
    /// RULE-FO-11 <c>FRAUD_SUSPECTED</c> about this continuity gap (US-P2-FO-08 AC2): on the gap's meter, keyed by the gap,
    /// raised once; null when it was raised already or this is not a continuity gap.
    /// </summary>
    public IntegrityFlag? SuspectFraud(TimeProvider clock, string cause)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Rule != ContinuityRule || FraudSuspectedAt is not null)
        {
            return null;
        }

        FraudSuspectedAt = clock.GetUtcNow();
        var draft = new FlagDraft(FraudRule, "critical", new SubjectRef(SubjectType, SubjectId), Id.Value.ToString("D"))
        {
            SiteId = SiteId,
            Related = [new SubjectRef("integrity_flag", Id.Value), .. Related],
            Evidence = Evidence,
            Details = new Dictionary<string, string>(Details, StringComparer.Ordinal)
            {
                ["cause"] = cause,
                ["gapOpenedAt"] = OpenedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            },
        };
        return Open(clock, TenantId, draft);
    }
}
