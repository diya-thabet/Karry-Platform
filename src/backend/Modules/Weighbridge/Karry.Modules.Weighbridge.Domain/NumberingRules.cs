using System.Globalization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Domain;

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
