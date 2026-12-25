using Karry.SharedKernel.Domain;

namespace Karry.Modules.Verification.Domain;

[EventType("verification.review_item_approved.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemApproved(Guid ItemId, string RecordType, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId, string? Actor) : DomainEvent;

/// <summary>
/// A correction (US-P2-VER-04 AC2): the version corrected and the new one, both hashes, every field before and after,
/// the reason and the person; the new version is approved at once or waits for a second approver (<c>Material</c>).
/// </summary>
[EventType("verification.review_item_corrected.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemCorrected(
    Guid ItemId, Guid RecordId, int FromVersion, int ToVersion, string FromHash, string ToHash, IReadOnlyList<CorrectionChange> Changes, string Reason, bool Material,
    Guid SiteId, string? Actor) : DomainEvent;

/// <summary>A field changed by a correction, as the ledger keeps it.</summary>
public sealed record CorrectionChange(string Field, string? Before, string? After);

/// <summary>
/// An item approved by the company's policy (ADR-0037 §5, TC-P2-VER-006): the policy version that decided and the person
/// who published it, so an approval through a policy edit stays visible (threat T-13).
/// </summary>
[EventType("verification.review_item_auto_approved.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemAutoApproved(Guid ItemId, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId, int PolicyVersion, string? PolicyPublishedBy)
    : DomainEvent;

/// <summary>
/// An item still waiting after its due time (US-P2-VER-06 AC1, TC-P2-VER-005): escalated once to the policy's role, for
/// the notifications of P2.10 and the console of P2.9.
/// </summary>
[EventType("verification.review_item_escalated.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemEscalated(Guid ItemId, Guid RecordId, int RecordVersion, Guid SiteId, DateTimeOffset DueAt, string EscalateTo, int PolicyVersion) : DomainEvent;

[EventType("verification.review_item_second_approved.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemSecondApproved(Guid ItemId, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId, string? CorrectedBy, string? Actor) : DomainEvent;

[EventType("verification.review_item_rejected.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemRejected(
    Guid ItemId, string RecordType, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId, string ReasonCode, string Comment, string? Actor) : DomainEvent;

[EventType("verification.review_item_created.v1")]
[AuditSubject("review_item", nameof(ItemId), Site = nameof(SiteId))]
public sealed record ReviewItemCreated(Guid ItemId, string RecordType, Guid RecordId, int RecordVersion, string RecordHash, Guid SiteId) : DomainEvent;
