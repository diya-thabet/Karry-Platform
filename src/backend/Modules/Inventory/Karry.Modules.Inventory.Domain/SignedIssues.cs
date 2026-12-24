using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct SignedIssueId(Guid Value) : IEntityId<SignedIssueId>
{
    public static SignedIssueId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Where the parts went, as it was signed: a work order, or a machine with a reason. Whether they exist is not known yet.</summary>
public sealed record SignedTarget(Guid? WorkOrderId, Guid? AssetId, string? Reason);

/// <summary>What two people signed on the store tablet: from which store, to where, what, and when.</summary>
public sealed record SignedContent(WarehouseId Store, SignedTarget Target, IReadOnlyList<IssueLineInput> Lines, DateTimeOffset SignedAt);

/// <summary>Who signed an issue: the person who gave the parts and the one who took them, each with their envelope.</summary>
public sealed record IssueSigners(Guid Issuer, Guid Receiver, Guid IssuerEnvelope, Guid ReceiverEnvelope);

/// <summary>What brought a signed issue: the tablet, its site, its command, and the hash both envelopes hold.</summary>
public sealed record SignedArrival(Guid SiteId, Guid DeviceId, Guid CommandId, string RecordHash);

/// <summary>What is off about a signed issue, for a person to look at (ADR-0059 §3).</summary>
public static class SignedIssueFlags
{
    public const string SignerNotAllowed = "SIGNER_NOT_ALLOWED";

    /// <summary>The store had named keepers that day, and the person who gave the parts was not one.</summary>
    public const string SignerNotKeeper = "SIGNER_NOT_KEEPER";

    public const string ReceiverNotAllowed = "RECEIVER_NOT_ALLOWED";

    public const string ReceiverIsIssuer = "RECEIVER_IS_ISSUER";

    public const string StoreNotOnSite = "STORE_NOT_ON_SITE";

    public const string WorkOrderClosed = "WORK_ORDER_CLOSED";

    public const string MachineOutOfService = "MACHINE_OUT_OF_SERVICE";

    /// <summary>The stock could not say where the parts came from: it waits for a person.</summary>
    public const string NotPosted = "NOT_POSTED";
}

[EventType("inventory.issue_signed.v1")]
[AuditSubject("signed_issue", nameof(SignedIssueId))]
public sealed record IssueSigned(Guid SignedIssueId, SignedContent Content, IssueSigners Signers, IReadOnlyList<string> Flags) : DomainEvent;

/// <summary>
/// Parts handed over with two signatures on the store tablet, maybe with no network (US-P5-INV-05 AC1, AC4; ADR-0059):
/// kept as signed whether or not the stock could be posted, and never changed. Tenant-owned (RLS), append-only.
/// </summary>
public sealed class SignedIssue : AggregateRoot<SignedIssueId>, ITenantOwned
{
    private SignedIssue(SignedIssueId id)
        : base(id)
    {
    }

    // EF Core
    private SignedIssue()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public Guid? WorkOrderId { get; private set; }

    public Guid? AssetId { get; private set; }

    public string? Reason { get; private set; }

    public IReadOnlyList<IssueLineInput> Lines { get; private set; } = [];

    /// <summary>When the parts were handed over, by the tablet's clock; what is posted has the time it was posted.</summary>
    public DateTimeOffset SignedAt { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public Guid IssuerId { get; private set; }

    public Guid ReceiverId { get; private set; }

    public Guid IssuerEnvelopeId { get; private set; }

    public Guid ReceiverEnvelopeId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public SignedTarget Target => new(WorkOrderId, AssetId, Reason);

    public static SignedIssue Keep(TimeProvider clock, (TenantId Company, SignedIssueId Id) key, SignedContent content, SignedEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(evidence);
        var (signers, arrival, flags) = evidence;
        var at = clock.GetUtcNow();
        var issue = new SignedIssue(key.Id)
        {
            TenantId = key.Company,
            WarehouseId = content.Store,
            WorkOrderId = content.Target.WorkOrderId,
            AssetId = content.Target.AssetId,
            Reason = content.Target.Reason,
            Lines = content.Lines,
            SignedAt = content.SignedAt.ToUniversalTime(),
            ReceivedAt = at,
            IssuerId = signers.Issuer,
            ReceiverId = signers.Receiver,
            IssuerEnvelopeId = signers.IssuerEnvelope,
            ReceiverEnvelopeId = signers.ReceiverEnvelope,
            SiteId = arrival.SiteId,
            DeviceId = arrival.DeviceId,
            CommandId = arrival.CommandId,
            RecordHash = arrival.RecordHash,
            Flags = flags,
        };
        issue.Raise(new IssueSigned(key.Id.Value, content, signers, flags) { OccurredAt = at });
        return issue;
    }
}

/// <summary>What a signed issue rests on, and what is off about it.</summary>
public sealed record SignedEvidence(IssueSigners Signers, SignedArrival Arrival, IReadOnlyList<string> Flags);
