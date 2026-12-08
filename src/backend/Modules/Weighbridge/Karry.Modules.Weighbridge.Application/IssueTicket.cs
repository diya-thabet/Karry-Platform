using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>A pass as the weighmaster signs it: whole kg, when, <c>manual</c> or <c>stored_tare</c>, the indicator photo's hash.</summary>
public sealed record PassRecord
{
    public required long Kg { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Source { get; init; }

    public string? Photo { get; init; }
}

/// <summary>Who allowed a blocked customer, and why (RULE-WB-07).</summary>
public sealed record OverrideRecord
{
    public required string By { get; init; }

    public required string Reason { get; init; }
}

/// <summary>
/// The ticket record a weighmaster signs at the desk (ADR-0044 §3): its ID, its number (final, or provisional offline),
/// the direction, the parties and the two passes, an override for a blocked customer, and the customer's or driver's
/// signature (optional, ADR-0045 §14). The envelope's hash covers
/// exactly this; the price is not in it, because the server freezes the price list's (ADR-0042).
/// </summary>
public sealed partial record TicketRecord
{
    /// <summary>The record type the envelope names (version 1: a ticket is never changed, only reversed).</summary>
    public const string Type = "weighbridge.scale_ticket";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid TicketId { get; init; }

    public long? Number { get; init; }

    public string? ProvisionalNumber { get; init; }

    public required string Direction { get; init; }

    public required Guid TruckId { get; init; }

    public string? Driver { get; init; }

    public Guid? CustomerId { get; init; }

    public required Guid ProductId { get; init; }

    public required PassRecord FirstPass { get; init; }

    public required PassRecord SecondPass { get; init; }

    public OverrideRecord? Override { get; init; }

    /// <summary>The hash (<c>sha256:</c>) of the customer's or driver's signature, a PNG the envelope names as evidence.</summary>
    public string? CustomerSignature { get; init; }

    /// <summary>The original ticket and its effective reversal, when this ticket corrects one (ADR-0051 §3).</summary>
    public TicketCorrection? Corrects { get; init; }

    /// <summary>The sales order the ticket delivers against, if any (ADR-0051 §5); earlier records have none.</summary>
    public Guid? OrderId { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right), else null.</summary>
    public static TicketRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<TicketRecord>(Strict) : null;
            return record is not null && record.IsWellFormed() ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The draft the issuing service takes: what the record says, and who signed it, how it came.</summary>
    public TicketDraft Draft(TicketOrigin origin, Guid weighmaster, long commandSequence) => new()
    {
        Origin = origin,
        CommandSequence = commandSequence,
        Number = new TicketNumber(Number, ProvisionalNumber),
        Weighmaster = weighmaster,
        Parties = new TicketParties { TruckId = TruckId, Driver = Driver, CustomerId = CustomerId, ProductId = ProductId, OrderId = OrderId, CustomerSignature = CustomerSignature },
        Weighing = new TicketWeighing(Direction == "inbound" ? TicketDirection.Inbound : TicketDirection.Outbound, Pass(FirstPass), Pass(SecondPass)),
        Override = Override is { } given ? new CustomerOverride(given.By, given.Reason) : null,
        Corrects = Corrects,
    };

    /// <summary>
    /// One number (final, or provisional), a known direction, passes of a known source with a well-formed photo hash, and
    /// a well-formed signature hash if any.
    /// </summary>
    private bool IsWellFormed()
    {
        var oneNumber = Number is null != ProvisionalNumber is null;
        var direction = Direction is "inbound" or "outbound";
        return new[] { oneNumber, direction, IsPass(FirstPass), IsPass(SecondPass), IsHashOrNone(CustomerSignature) }.All(holds => holds);
    }

    private static bool IsPass(PassRecord pass)
    {
        var source = pass.Source is "manual" or "stored_tare";
        return source && IsHashOrNone(pass.Photo);
    }

    private static bool IsHashOrNone(string? hash) => hash is null || EvidenceHash().IsMatch(hash);

    private static Pass Pass(PassRecord pass) =>
        new(pass.Kg, pass.At, pass.Source == "stored_tare" ? WeightSource.StoredTare : WeightSource.Manual, pass.Photo);

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceHash();
}

/// <summary>
/// <c>weighbridge.ticket.issue.v1</c> (US-P3-WB-01, ADR-0044): a desk's signed ticket. Its envelope is recorded by Trust
/// and the ticket issued in the upload's transaction; the ticket is the record's, so a command sent again stores nothing
/// new. Unlike a field fact (ADR-0031 §3), a ticket breaking a rule at issue is refused for good (ADR-0044 §2): a blocked
/// customer without an override, a number the desk does not hold, a price that is missing.
/// </summary>
public sealed class IssueTicket(TicketIssuing issuing, ITicketStore tickets, TicketEvidence evidence, TicketChecks checks) : ISyncCommandHandler
{
    public const string Name = "weighbridge.ticket.issue.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("weighbridge.ticket_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("weighbridge.envelope_mismatch", Retryable: false);

    /// <summary>Another signed record already has this ticket's ID.</summary>
    public static readonly HandlerOutcome.Rejected TicketExists = new("weighbridge.ticket_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (signed, problem) = Signed(command.Payload);
        if (signed is null)
        {
            return problem!;
        }

        await tickets.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await tickets.FindAsync(new ScaleTicketId(signed.Record.TicketId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == signed.EnvelopeId ? Outcome(stored) : TicketExists;
        }

        var refused = await evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false);
        return refused ?? await IssuedAsync(new SignedTicketCall(signed, command, transaction), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The ticket record and its envelope, bound to each other; a final rejection when either is not right.</summary>
    private static (SignedTicket? Signed, HandlerOutcome.Rejected? Problem) Signed(JsonElement payload)
    {
        if (!payload.TryGetProperty("record", out var json) || TicketRecord.Read(json) is not { } record)
        {
            return (null, Invalid);
        }

        var (signed, problem) = SignedPayloads.Read(payload, new SignedRecordKey(TicketRecord.Type, record.TicketId, 1));
        return problem switch
        {
            SignedPayloadProblem.None => (new SignedTicket(record, signed!), null),
            SignedPayloadProblem.EnvelopeMismatch => (null, EnvelopeMismatch),
            _ => (null, Invalid),
        };
    }

    /// <summary>The ticket issued, and put up for review with the signed record's hash.</summary>
    private async Task<HandlerOutcome> IssuedAsync(SignedTicketCall call, CancellationToken cancellationToken)
    {
        var (signed, command, transaction) = call;
        var origin = new TicketOrigin(new ScaleTicketId(signed.Record.TicketId), signed.EnvelopeId, command.CommandId);
        var order = await checks.CheckAsync(command.SiteId, signed.Record, cancellationToken).ConfigureAwait(false);
        if (!order.IsSuccess)
        {
            return new HandlerOutcome.Rejected(order.Error.Code, Retryable: false);
        }

        var refused = await evidence.SignerRefusedAsync(signed.Signer, command.SiteId, cancellationToken).ConfigureAwait(false);
        var draft = signed.Record.Draft(origin, signed.Signer, command.Sequence) with { SignerRefused = refused, Order = order.Value };
        var desk = new DeviceCaller(command.DeviceId, command.SiteId, Revoked: false);
        var issued = await issuing.IssueAsync(desk, draft, cancellationToken).ConfigureAwait(false);
        if (!issued.IsSuccess)
        {
            return new HandlerOutcome.Rejected(issued.Error.Code, Retryable: false);
        }

        var rules = await checks.JudgeAsync(issued.Value, command.Payload, transaction, cancellationToken).ConfigureAwait(false);
        await evidence.SubmitAsync(transaction, new TicketForReview(issued.Value, signed.PayloadHash, rules), cancellationToken).ConfigureAwait(false);
        return Outcome(issued.Value);
    }

    /// <summary>Accepted, or stored with its flags for a look (a stored tare, a blocked customer's override).</summary>
    private static HandlerOutcome Outcome(ScaleTicket ticket) =>
        ticket.Flags.Count == 0 ? new HandlerOutcome.Accepted(ticket.Id.Value) : new HandlerOutcome.Conflict(ticket.Id.Value, ticket.Flags);

    /// <summary>A ticket record with its signed payload; the envelope's members are read once Trust's rules are known to hold.</summary>
    private sealed record SignedTicket(TicketRecord Record, SignedPayload Payload)
    {
        /// <summary>The envelope's ID (empty while it may still be malformed: then it matches no stored ticket).</summary>
        public Guid EnvelopeId =>
            Payload.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

        /// <summary>The hash the envelope gives the record (Trust checked it is the record's).</summary>
        public string PayloadHash => Payload.Envelope.GetProperty("payloadHash").GetString()!;

        public Guid Signer => Guid.Parse(Payload.Envelope.GetProperty("signer").GetProperty("userId").GetString()!);
    }

    private sealed record SignedTicketCall(SignedTicket Signed, VerifiedCommand Command, ISyncTransaction Transaction);
}
