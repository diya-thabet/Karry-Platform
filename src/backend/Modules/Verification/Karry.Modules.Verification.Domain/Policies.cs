using System.Globalization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Verification.Domain;

public readonly record struct ReviewPolicyId(Guid Value) : IEntityId<ReviewPolicyId>
{
    public static ReviewPolicyId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("verification.review_policy_published.v1")]
[AuditSubject("review_policy", nameof(PolicyId))]
public sealed record ReviewPolicyPublished(
    Guid PolicyId, string RecordType, int Version, DateTimeOffset EffectiveFrom, bool AutoApprove, decimal FourEyesHours, decimal FourEyesShare, int SlaHours,
    string EscalateTo, string? Actor) : DomainEvent;

/// <summary>A policy version to publish: its record type and number, its terms, when it takes effect (now when absent) and who publishes it.</summary>
public sealed record PolicyDraft
{
    public required string RecordType { get; init; }

    public required int Version { get; init; }

    public required PolicyTerms Terms { get; init; }

    public DateTimeOffset? EffectiveFrom { get; init; }

    public string? Actor { get; init; }
}

/// <summary>
/// One published version of a company's review policy for a record type (ADR-0037 §5): never changed; a new version
/// takes effect from its date, and every item keeps the version in force when it was created (TC-P2-VER-007).
/// </summary>
public sealed class ReviewPolicy : AggregateRoot<ReviewPolicyId>, ITenantOwned
{
    private ReviewPolicy(ReviewPolicyId id)
        : base(id)
    {
    }

    // EF Core
    private ReviewPolicy()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string RecordType { get; private set; } = null!;

    /// <summary>1, 2, … per record type; 0 is the defaults, never stored.</summary>
    public int Version { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public bool AutoApprove { get; private set; }

    public decimal FourEyesHours { get; private set; }

    public decimal FourEyesShare { get; private set; }

    public int SlaHours { get; private set; }

    public string EscalateTo { get; private set; } = null!;

    public DateTimeOffset PublishedAt { get; private set; }

    /// <summary>Who published it: named on every auto-approval made under it (threat T-13).</summary>
    public string? PublishedBy { get; private set; }

    public PolicyTerms Terms => new()
    {
        AutoApprove = AutoApprove,
        FourEyesHours = FourEyesHours,
        FourEyesShare = FourEyesShare,
        SlaHours = SlaHours,
        EscalateTo = EscalateTo,
    };

    public static Result<ReviewPolicy> Publish(TimeProvider clock, TenantId tenant, PolicyDraft draft)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var terms = draft.Terms;
        if (terms.Check() is { } invalid)
        {
            return invalid;
        }

        var at = clock.GetUtcNow();
        var from = draft.EffectiveFrom ?? at;
        if (from < at.AddMinutes(-1))
        {
            return ReviewPolicyRules.Backdated;
        }

        var policy = new ReviewPolicy(EntityId.New<ReviewPolicyId>(clock))
        {
            TenantId = tenant,
            RecordType = draft.RecordType,
            Version = draft.Version,
            EffectiveFrom = from,
            AutoApprove = terms.AutoApprove,
            FourEyesHours = terms.FourEyesHours,
            FourEyesShare = terms.FourEyesShare,
            SlaHours = terms.SlaHours,
            EscalateTo = terms.EscalateTo,
            PublishedAt = at,
            PublishedBy = draft.Actor,
        };
        policy.Raise(new ReviewPolicyPublished(
            policy.Id.Value, draft.RecordType, draft.Version, from, terms.AutoApprove, terms.FourEyesHours, terms.FourEyesShare, terms.SlaHours, terms.EscalateTo, draft.Actor)
        { OccurredAt = at });
        return policy;
    }
}

/// <summary>The policy in force for an item: its version (0: the defaults), its terms and who published it.</summary>
public sealed record EffectivePolicy(int Version, PolicyTerms Terms, string? PublishedBy)
{
    public static EffectivePolicy Defaults { get; } = new(0, PolicyTerms.Defaults, null);

    /// <summary>The actor of an auto-approval: the policy version that decided (ADR-0037 §5).</summary>
    public string Actor => string.Create(CultureInfo.InvariantCulture, $"policy:{Version}");
}
