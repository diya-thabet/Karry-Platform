using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct SignedDeliveryId(Guid Value) : IEntityId<SignedDeliveryId>
{
    public static SignedDeliveryId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Who sent the goods and on which paper, as it was written on the tablet.</summary>
public sealed record DeliveryPaper(string Supplier, string Reference, string? Note);

/// <summary>What a storekeeper signed when goods arrived: into which store, from whom, what, and when. Never a price.</summary>
public sealed record DeliveryContent(WarehouseId Store, DeliveryPaper Paper, IReadOnlyList<IssueLineInput> Lines, DateTimeOffset SignedAt);

/// <summary>Who signed a delivery, what brought it, and what is off about it.</summary>
public sealed record DeliveryEvidence((Guid Person, Guid Envelope) Signer, SignedArrival Arrival, IReadOnlyList<string> Flags);

[EventType("inventory.delivery_signed.v1")]
[AuditSubject("signed_delivery", nameof(SignedDeliveryId))]
public sealed record DeliverySigned(Guid SignedDeliveryId, DeliveryContent Content, Guid SignerId, IReadOnlyList<string> Flags) : DomainEvent;

/// <summary>
/// Goods taken in on the store tablet, maybe with no network (US-P5-INV-04 AC1; ADR-0059 §11): kept as signed, never
/// changed, and in no stock until someone gives the prices. Tenant-owned (RLS), append-only.
/// </summary>
public sealed class SignedDelivery : AggregateRoot<SignedDeliveryId>, ITenantOwned
{
    private SignedDelivery(SignedDeliveryId id)
        : base(id)
    {
    }

    // EF Core
    private SignedDelivery()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public string Supplier { get; private set; } = null!;

    public string Reference { get; private set; } = null!;

    public string? Note { get; private set; }

    public IReadOnlyList<IssueLineInput> Lines { get; private set; } = [];

    /// <summary>When the goods were taken in, by the tablet's clock.</summary>
    public DateTimeOffset SignedAt { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public Guid SignerId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public static SignedDelivery Keep(TimeProvider clock, (TenantId Company, SignedDeliveryId Id) key, DeliveryContent content, DeliveryEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(evidence);
        var (signer, arrival, flags) = evidence;
        var at = clock.GetUtcNow();
        var delivery = new SignedDelivery(key.Id)
        {
            TenantId = key.Company,
            WarehouseId = content.Store,
            Supplier = content.Paper.Supplier,
            Reference = content.Paper.Reference,
            Note = content.Paper.Note,
            Lines = content.Lines,
            SignedAt = content.SignedAt.ToUniversalTime(),
            ReceivedAt = at,
            SignerId = signer.Person,
            EnvelopeId = signer.Envelope,
            SiteId = arrival.SiteId,
            DeviceId = arrival.DeviceId,
            CommandId = arrival.CommandId,
            RecordHash = arrival.RecordHash,
            Flags = flags,
        };
        delivery.Raise(new DeliverySigned(key.Id.Value, content, signer.Person, flags) { OccurredAt = at });
        return delivery;
    }
}
