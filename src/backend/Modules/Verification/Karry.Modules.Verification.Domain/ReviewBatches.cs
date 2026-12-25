using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Verification.Domain;

public readonly record struct ReviewBatchId(Guid Value) : IEntityId<ReviewBatchId>
{
    public static ReviewBatchId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// A bulk approval's one ledger entry (US-P2-VER-02 AC2): every item approved and the hash of every record version, so a
/// single decision is bound to exactly the versions the reviewer had on screen.
/// </summary>
[EventType("verification.review_items_bulk_approved.v1")]
[AuditSubject("review_batch", nameof(BatchId))]
public sealed record ReviewItemsBulkApproved(Guid BatchId, IReadOnlyList<Guid> ItemIds, IReadOnlyList<string> RecordHashes, string? Actor) : DomainEvent;

/// <summary>One bulk approval (ADR-0037 §2, §3): who, when, which items and the hash of each; append-only.</summary>
public sealed class ReviewBatch : AggregateRoot<ReviewBatchId>, ITenantOwned
{
    private ReviewBatch(ReviewBatchId id)
        : base(id)
    {
    }

    // EF Core
    private ReviewBatch()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string? Actor { get; private set; }

    public DateTimeOffset At { get; private set; }

    public IReadOnlyList<Guid> ItemIds { get; private set; } = [];

    public IReadOnlyList<string> RecordHashes { get; private set; } = [];

    public static ReviewBatch Approve(TimeProvider clock, TenantId tenant, IReadOnlyList<ReviewItem> items, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(items);
        var at = clock.GetUtcNow();
        var batch = new ReviewBatch(EntityId.New<ReviewBatchId>(clock))
        {
            TenantId = tenant,
            Actor = actor,
            At = at,
            ItemIds = [.. items.Select(i => i.Id.Value)],
            RecordHashes = [.. items.Select(i => i.RecordHash)],
        };
        batch.Raise(new ReviewItemsBulkApproved(batch.Id.Value, batch.ItemIds, batch.RecordHashes, actor) { OccurredAt = at });
        return batch;
    }
}
