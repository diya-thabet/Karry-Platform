using System.Globalization;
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

/// <summary>A ticket a desk issued offline with a provisional number: the desk's own sequence orders it (ADR-0043 §2).</summary>
public sealed record ProvisionalTicket(Guid DeviceId, long DeviceSequence, string ProvisionalNumber);

/// <summary>A provisional ticket and the final number it gets on sync; the provisional number stays on the ticket.</summary>
public sealed record Renumbered(ProvisionalTicket Ticket, long Number);

/// <summary>The numbering rules of ADR-0043: where a desk's next number comes from, provisional numbers and their renumbering.</summary>
public static class NumberingRules
{
    public const int ReasonMaxLength = 200;

    public static readonly Error SizeInvalid = Error.Validation(
        "weighbridge.block_size_invalid", $"A block holds 1 to {SiteTicketCounter.MaxBlockSize} numbers.");

    public static readonly Error OtherDevice = Error.Forbidden("weighbridge.block_other_device", "This block belongs to another desk.");

    public static readonly Error NotOpen = Error.Conflict("weighbridge.block_closed", "This block is already used or voided.");

    public static readonly Error ReasonInvalid = Error.Validation(
        "weighbridge.void_reason_invalid", $"Say why the numbers are voided (1 to {ReasonMaxLength} characters).");

    public static readonly Error NoNumber = Error.Conflict(
        "weighbridge.no_ticket_number", "This desk has no ticket number left. Reconnect to get a new block of numbers.");

    public static readonly Error PolicyInvalid = Error.Validation(
        "weighbridge.numbering_policy_invalid", "The numbering policy is online_only or provisional_allowed.");

    public static readonly Error StoredTareInvalid = Error.Validation(
        "weighbridge.stored_tare_invalid", "Say whether a single pass on the stored tare is allowed (true or false).");

    public static string PolicyCode(NumberingPolicy policy) => policy == NumberingPolicy.ProvisionalAllowed ? "provisional_allowed" : "online_only";

    public static Result<NumberingPolicy> Policy(string? code) => code switch
    {
        "online_only" => NumberingPolicy.OnlineOnly,
        "provisional_allowed" => NumberingPolicy.ProvisionalAllowed,
        _ => PolicyInvalid,
    };

    public static string StatusCode(NumberBlockStatus status) => status.ToString().ToLowerInvariant();

    public static Error OutOfOrder(long next) =>
        Error.Conflict("weighbridge.number_out_of_order", "Ticket numbers of a block are issued in order, each once.")
            .With("next", next.ToString(CultureInfo.InvariantCulture));

    /// <summary>The source of a desk's next ticket number: its block when it has a number left, else what the policy allows.</summary>
    public static NumberSource SourceFor(NumberingPolicy policy, long numbersLeft)
    {
        if (numbersLeft > 0)
        {
            return NumberSource.Block;
        }

        return policy == NumberingPolicy.ProvisionalAllowed ? NumberSource.Provisional : NumberSource.Refused;
    }

    /// <summary>A provisional number, <c>P-{desk}-{sequence}</c>: the desk is the first 8 hex digits of its device ID.</summary>
    public static string Provisional(Guid deviceId, long deviceSequence) =>
        string.Create(CultureInfo.InvariantCulture, $"P-{deviceId.ToString("N")[..8].ToUpperInvariant()}-{deviceSequence}");

    /// <summary>
    /// Final numbers for a desk's provisional tickets, given on sync (ADR-0043 §2): one block of exactly as many numbers,
    /// consumed in the desk's issue order (its sequence), so the site's sequence has no gap.
    /// </summary>
    public static Result<(NumberBlock Block, IReadOnlyList<Renumbered> Numbers)> Renumber(
        TimeProvider clock, SiteTicketCounter counter, IReadOnlyList<ProvisionalTicket> tickets)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentNullException.ThrowIfNull(tickets);
        if (tickets.Count == 0 || tickets.Select(t => t.DeviceId).Distinct().Count() != 1)
        {
            return Error.Validation("weighbridge.renumber_invalid", "Renumbering takes the provisional tickets of one desk.");
        }

        var reserved = counter.Reserve(clock, new BlockRequest(tickets[0].DeviceId, tickets.Count, "sync"));
        if (!reserved.IsSuccess)
        {
            return reserved.Error;
        }

        var block = reserved.Value;
        var numbers = tickets.OrderBy(t => t.DeviceSequence)
            .Select(t => new Renumbered(t, block.Consume(clock, t.DeviceId, block.Next).Value))
            .ToList();
        return (block, numbers);
    }
}
