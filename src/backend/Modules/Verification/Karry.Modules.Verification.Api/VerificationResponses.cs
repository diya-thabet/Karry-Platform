using Karry.BuildingBlocks.Api;
using Karry.Modules.Verification.Domain;

namespace Karry.Modules.Verification.Api;

/// <summary>The review policy of every record type.</summary>
public sealed record ReviewPolicyListResponse(IReadOnlyList<ReviewPolicyResponse> Items);

/// <summary>A record type's policy: the version in force and every published version.</summary>
public sealed record ReviewPolicyResponse(string RecordType, ReviewPolicyVersionResponse Current, IReadOnlyList<ReviewPolicyVersionResponse> Versions);

/// <summary>One policy version (0: the defaults, never published).</summary>
public sealed record ReviewPolicyVersionResponse(
    int Version, DateTimeOffset? EffectiveFrom, bool AutoApprove, decimal FourEyesHours, decimal FourEyesShare, int SlaHours, string EscalateTo,
    DateTimeOffset? PublishedAt, string? PublishedBy)
{
    public static ReviewPolicyVersionResponse Defaults { get; } = new(
        0, null, PolicyTerms.Defaults.AutoApprove, PolicyTerms.Defaults.FourEyesHours, PolicyTerms.Defaults.FourEyesShare, PolicyTerms.Defaults.SlaHours,
        PolicyTerms.Defaults.EscalateTo, null, null);

    public static ReviewPolicyVersionResponse From(ReviewPolicy p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new(p.Version, p.EffectiveFrom, p.AutoApprove, p.FourEyesHours, p.FourEyesShare, p.SlaHours, p.EscalateTo, p.PublishedAt, p.PublishedBy);
    }
}

/// <summary>A correction: the item corrected and the item of the new version (approved, or awaiting a second approver).</summary>
public sealed record CorrectionResponse(ReviewItemResponse Corrected, ReviewItemResponse Next);

/// <summary>An entry of a bulk approval: the item and the <c>version</c> the reviewer saw.</summary>
public sealed record ApproveItem(Guid Id, string? Version);

/// <summary>The entries to approve at once.</summary>
public sealed record ApproveItems(IReadOnlyList<ApproveItem>? Items);

/// <summary>A bulk approval: its batch (the one ledger entry) and the items, now approved.</summary>
public sealed record BulkApprovalResponse(Guid BatchId, IReadOnlyList<ReviewItemResponse> Items);

/// <summary>A page of review items, oldest first; <c>nextCursor</c> when more follow.</summary>
public sealed record ReviewItemListResponse(IReadOnlyList<ReviewItemResponse> Items, Guid? NextCursor);

/// <summary>
/// A review item (ADR-0037 §2): the record version it is about, the hash it was signed with, who produced it, the asset
/// and time it covers, its flags when submitted, where it stands, and its <c>version</c> for <c>If-Match</c>.
/// </summary>
public sealed record ReviewItemResponse(
    Guid Id, string RecordType, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId, Guid ProducedBy, Guid? AssetId,
    DateTimeOffset CoveredFrom, DateTimeOffset? CoveredTo, IReadOnlyList<string> Flags, string Status, DateTimeOffset CreatedAt, string Version, string? CorrectedBy,
    int PolicyVersion, DateTimeOffset DueAt, DateTimeOffset? EscalatedAt)
{
    public static ReviewItemResponse From(ReviewItem i)
    {
        ArgumentNullException.ThrowIfNull(i);
        return new(i.Id.Value, i.RecordType, i.RecordId, i.RecordVersion, i.RecordHash, i.SiteId, i.ProducedBy, i.AssetId, i.CoveredFrom, i.CoveredTo,
            i.Flags, i.Status, i.CreatedAt, RecordVersionHttp.ETag(i.Version), i.CorrectedBy, i.PolicyVersion, i.DueAt, i.EscalatedAt);
    }
}
