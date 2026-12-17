using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Billing.Domain;

public readonly record struct UpgradeRequestId(Guid Value) : IEntityId<UpgradeRequestId>
{
    public static UpgradeRequestId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("billing.upgrade_requested.v1")]
[AuditSubject("upgrade_request", nameof(RequestId))]
public sealed record UpgradeRequested(Guid RequestId, string Feature, string? Actor) : DomainEvent;

[EventType("billing.upgrade_request_closed.v1")]
[AuditSubject("upgrade_request", nameof(RequestId))]
public sealed record UpgradeRequestClosed(Guid RequestId, string Feature, string? Actor) : DomainEvent;

/// <summary>A company asking for a feature its plan lacks (US-P4-GRW-01 AC2): the sales lead. One open per feature.</summary>
public sealed class UpgradeRequest : AggregateRoot<UpgradeRequestId>, ITenantOwned
{
    public const int FeatureMaxLength = 40;

    private UpgradeRequest(UpgradeRequestId id, TenantId tenantId, string feature, DateTimeOffset requestedAt)
        : base(id)
    {
        TenantId = tenantId;
        Feature = feature;
        RequestedAt = requestedAt;
    }

    public TenantId TenantId { get; private set; }

    public string Feature { get; private set; }

    public string? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public static UpgradeRequest Open(TimeProvider clock, TenantId tenant, string feature, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        var request = new UpgradeRequest(EntityId.New<UpgradeRequestId>(clock), tenant, feature, now) { RequestedBy = actor };
        request.Raise(new UpgradeRequested(request.Id.Value, feature, actor) { OccurredAt = now });
        return request;
    }

    /// <summary>Sales has dealt with it; closing again changes nothing.</summary>
    public void Close(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (ClosedAt is not null)
        {
            return;
        }

        ClosedAt = clock.GetUtcNow();
        Raise(new UpgradeRequestClosed(Id.Value, Feature, actor) { OccurredAt = ClosedAt.Value });
    }
}
