using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Domain;

public readonly record struct NumberBlockId(Guid Value) : IEntityId<NumberBlockId>
{
    public static NumberBlockId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public readonly record struct NumberingSettingsId(Guid Value) : IEntityId<NumberingSettingsId>
{
    public static NumberingSettingsId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// What a desk may do when it has no ticket number left (ADR-0043 §2), chosen by the company. <see cref="OnlineOnly"/> is
/// the default until the legal memo on provisional numbers (WP-P0-06).
/// </summary>
public enum NumberingPolicy
{
    /// <summary>A desk without a number left in a block cannot issue a ticket: it says so and asks to reconnect.</summary>
    OnlineOnly = 1,

    /// <summary>An offline desk with no number left issues a provisional number, replaced by a final one on sync.</summary>
    ProvisionalAllowed = 2,
}

public enum NumberBlockStatus
{
    /// <summary>Numbers left to issue, in order.</summary>
    Open = 1,

    /// <summary>Every number issued.</summary>
    Used = 2,

    /// <summary>Closed with numbers left: those are a signed void range, never issued.</summary>
    Voided = 3,
}

/// <summary>Where the number of the next ticket of a desk comes from (ADR-0043 §2).</summary>
public enum NumberSource
{
    /// <summary>The next number of the desk's block.</summary>
    Block = 1,

    /// <summary>A provisional number, replaced by a final one on sync.</summary>
    Provisional = 2,

    /// <summary>No ticket: the desk has no number left and the company does not allow provisional numbers.</summary>
    Refused = 3,
}

[EventType("weighbridge.number_block_reserved.v1")]
[AuditSubject("number_block", nameof(BlockId))]
public sealed record NumberBlockReserved(Guid BlockId, Guid SiteId, Guid DeviceId, long First, long Last, string? Actor) : DomainEvent;

/// <summary>Numbers of a block that will never be issued (ADR-0043 §1): the sequence stays explainable, with no unexplained gap.</summary>
[EventType("weighbridge.number_range_voided.v1")]
[AuditSubject("number_block", nameof(BlockId))]
public sealed record NumberRangeVoided(Guid BlockId, Guid SiteId, long First, long Last, string Reason, string? Actor) : DomainEvent;

[EventType("weighbridge.numbering_policy_changed.v1")]
[AuditSubject("numbering", nameof(TenantId))]
public sealed record NumberingPolicyChanged(Guid TenantId, string From, string To, string? Actor) : DomainEvent;

/// <summary>The company allowed, or no longer allows, a ticket on a single pass with the truck's registered tare (ADR-0044 §2).</summary>
[EventType("weighbridge.stored_tare_policy_changed.v1")]
[AuditSubject("numbering", nameof(TenantId))]
public sealed record StoredTarePolicyChanged(Guid TenantId, bool Allowed, string? Actor) : DomainEvent;

/// <summary>
/// The company's numbering settings (ADR-0043 §2): the policy for a desk with no number left. A company without a row has
/// the default, <see cref="NumberingPolicy.OnlineOnly"/>.
/// </summary>
public sealed class NumberingSettings : AggregateRoot<NumberingSettingsId>, ITenantOwned
{
    private NumberingSettings(NumberingSettingsId id)
        : base(id)
    {
    }

    // EF Core
    private NumberingSettings()
        : base(default)
    {
    }

    /// <summary>One row per company (unique).</summary>
    public TenantId TenantId { get; private set; }

    public NumberingPolicy Policy { get; private set; } = NumberingPolicy.OnlineOnly;

    /// <summary>
    /// Whether a desk may issue a ticket on a single pass with the truck's registered tare (US-P3-WB-01 AC2, flagged
    /// <c>STORED_TARE</c>); off by default.
    /// </summary>
    public bool StoredTareAllowed { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public uint Version { get; private set; }

    public static NumberingSettings Default(TimeProvider clock, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new(EntityId.New<NumberingSettingsId>(clock)) { TenantId = tenant, ChangedAt = clock.GetUtcNow() };
    }

    /// <summary>A new policy; false when it is the one in force (no ledger entry).</summary>
    public bool Change(TimeProvider clock, NumberingPolicy policy, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (policy == Policy)
        {
            return false;
        }

        var before = Policy;
        Policy = policy;
        ChangedAt = clock.GetUtcNow();
        Raise(new NumberingPolicyChanged(TenantId.Value, NumberingRules.PolicyCode(before), NumberingRules.PolicyCode(policy), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Allows a single pass on the stored tare, or stops it; false when it is the setting in force (no ledger entry).</summary>
    public bool AllowStoredTare(TimeProvider clock, bool allowed, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (allowed == StoredTareAllowed)
        {
            return false;
        }

        StoredTareAllowed = allowed;
        ChangedAt = clock.GetUtcNow();
        Raise(new StoredTarePolicyChanged(TenantId.Value, allowed, actor) { OccurredAt = ChangedAt });
        return true;
    }
}

/// <summary>The numbers of a block never issued, and why (a desk retired, the day closed with numbers left).</summary>
public sealed record VoidRange(NumberBlockId Block, Guid SiteId, long First, long Last, string Reason);

/// <summary>
/// A site's ticket counter (ADR-0043 §1): the first number no block holds yet. Blocks are taken from it in a row, under a
/// row lock, so two desks never hold the same number.
/// </summary>
public sealed class SiteTicketCounter : ITenantOwned
{
    public const int DefaultBlockSize = 50;

    public const int MaxBlockSize = 500;

    private SiteTicketCounter()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>The next number to hand out in a block; numbers start at 1.</summary>
    public long Next { get; private set; } = 1;

    public static SiteTicketCounter Start(TenantId tenant, Guid siteId) => new() { TenantId = tenant, SiteId = siteId };

    /// <summary>The site's next numbers, as many as the request asks, for one desk.</summary>
    public Result<NumberBlock> Reserve(TimeProvider clock, BlockRequest request)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Size is < 1 or > MaxBlockSize)
        {
            return NumberingRules.SizeInvalid;
        }

        var block = NumberBlock.Open(clock, this, request);
        Next = block.Last + 1;
        return block;
    }
}

/// <summary>A block a desk asks for: the desk (an enrolled device), how many numbers, and who asks.</summary>
public sealed record BlockRequest(Guid DeviceId, int Size, string? Actor);

/// <summary>
/// A run of ticket numbers held by one desk of one site (ADR-0043 §1): consumed strictly in order, never released for
/// reuse; what is left when it closes is a void range.
/// </summary>
public sealed class NumberBlock : AggregateRoot<NumberBlockId>, ITenantOwned
{
    private NumberBlock(NumberBlockId id)
        : base(id)
    {
    }

    // EF Core
    private NumberBlock()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid DeviceId { get; private set; }

    public long First { get; private set; }

    public long Last { get; private set; }

    /// <summary>The next number to issue; past <see cref="Last"/> once the block is used.</summary>
    public long Next { get; private set; }

    public NumberBlockStatus Status { get; private set; }

    public DateTimeOffset ReservedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public uint Version { get; private set; }

    /// <summary>The numbers still to issue (0 once used or voided).</summary>
    public long Remaining => Status == NumberBlockStatus.Open ? Last - Next + 1 : 0;

    internal static NumberBlock Open(TimeProvider clock, SiteTicketCounter counter, BlockRequest request)
    {
        var at = clock.GetUtcNow();
        var block = new NumberBlock(EntityId.New<NumberBlockId>(clock))
        {
            TenantId = counter.TenantId,
            SiteId = counter.SiteId,
            DeviceId = request.DeviceId,
            First = counter.Next,
            Last = counter.Next + request.Size - 1,
            Next = counter.Next,
            Status = NumberBlockStatus.Open,
            ReservedAt = at,
        };
        block.Raise(new NumberBlockReserved(block.Id.Value, block.SiteId, block.DeviceId, block.First, block.Last, request.Actor) { OccurredAt = at });
        return block;
    }

    /// <summary>
    /// Records that <paramref name="number"/> was issued by this block's desk: it must be the block's next number (numbers
    /// are consumed in order, each once).
    /// </summary>
    public Result<long> Consume(TimeProvider clock, Guid deviceId, long number)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (deviceId != DeviceId)
        {
            return NumberingRules.OtherDevice;
        }

        if (Status != NumberBlockStatus.Open || number != Next)
        {
            return NumberingRules.OutOfOrder(Next);
        }

        Next++;
        if (Next > Last)
        {
            Status = NumberBlockStatus.Used;
            ClosedAt = clock.GetUtcNow();
        }

        return number;
    }

    /// <summary>Closes an open block: the numbers left become a void range (none when the block was used); nothing is released.</summary>
    public Result<VoidRange> VoidRest(TimeProvider clock, string? reason, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var why = reason?.Trim();
        if (string.IsNullOrEmpty(why) || why.Length > NumberingRules.ReasonMaxLength)
        {
            return NumberingRules.ReasonInvalid;
        }

        if (Status != NumberBlockStatus.Open)
        {
            return NumberingRules.NotOpen;
        }

        var range = new VoidRange(Id, SiteId, Next, Last, why);
        Status = NumberBlockStatus.Voided;
        ClosedAt = clock.GetUtcNow();
        Next = Last + 1;
        Raise(new NumberRangeVoided(Id.Value, SiteId, range.First, range.Last, why, actor) { OccurredAt = ClosedAt.Value });
        return range;
    }
}
