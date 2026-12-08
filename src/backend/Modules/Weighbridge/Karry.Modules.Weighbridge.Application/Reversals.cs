using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>The company's ticket reversals (RLS): added by desks, decided once in the portal.</summary>
public interface ITicketReversalStore
{
    /// <summary>The reversal, tracked so a decision saves it.</summary>
    Task<TicketReversal?> FindAsync(TicketReversalId id, CancellationToken cancellationToken);

    /// <summary>Whether the ticket has a reversal pending or effective (a declined one leaves it reversible).</summary>
    Task<bool> OpenOfAsync(ScaleTicketId ticket, CancellationToken cancellationToken);

    /// <summary>Reversals of a site, a ticket or a status (null: any), newest first.</summary>
    Task<IReadOnlyList<TicketReversal>> ListAsync(ReversalQuery query, CancellationToken cancellationToken);

    /// <summary>Adds the reversal with its events; false when the ticket already has an open one.</summary>
    Task<bool> TryAddAsync(TicketReversal reversal, CancellationToken cancellationToken);

    /// <summary>Saves a decision with its events; false when someone decided first.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves a decision with its events, then runs <paramref name="alsoInTransaction"/> in the same transaction (the
    /// reversal rate's flags), all or nothing; false when someone decided first.
    /// </summary>
    Task<bool> TrySaveAsync(Func<DbConnection, DbTransaction, Task> alsoInTransaction, CancellationToken cancellationToken);

    /// <summary>Which of the tickets have an effective reversal.</summary>
    Task<IReadOnlySet<ScaleTicketId>> EffectiveAmongAsync(IReadOnlyCollection<ScaleTicketId> tickets, CancellationToken cancellationToken);

    /// <summary>Per weighmaster of the site's tickets made since <paramref name="since"/>: how many, and how many reversed.</summary>
    Task<IReadOnlyList<WeighmasterReversals>> RatesAsync(Guid siteId, DateTimeOffset since, CancellationToken cancellationToken);
}

/// <summary>Which reversals: of one site, one ticket, one status (null: any), at most <c>Take</c>.</summary>
public sealed record ReversalQuery
{
    public Guid? SiteId { get; init; }

    public Guid? TicketId { get; init; }

    public ReversalStatus? Status { get; init; }

    public required int Take { get; init; }
}

/// <summary>Where reversals and the tickets they reverse are kept.</summary>
public sealed record ReversalStores(ITicketReversalStore Reversals, ITicketStore Tickets, ReversalRateJudging Rates);

/// <summary>
/// The reversal record a weighmaster signs at the desk (ADR-0051 §1): its ID, the original ticket, and why. The envelope's
/// hash covers exactly this.
/// </summary>
public sealed record ReversalRecord
{
    /// <summary>The record type the envelope names (version 1).</summary>
    public const string Type = "weighbridge.ticket_reversal";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid ReversalId { get; init; }

    public required Guid TicketId { get; init; }

    public required string Reason { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right), else null.</summary>
    public static ReversalRecord? Read(JsonElement json)
    {
        try
        {
            return json.ValueKind == JsonValueKind.Object ? json.Deserialize<ReversalRecord>(Strict) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// <c>weighbridge.ticket.reverse.v1</c> (US-P3-WB-02, ADR-0051 §1): a desk's signed reversal. Its envelope is recorded by
/// Trust and the reversal stored pending, in the upload's transaction; a command sent again stores nothing new. A
/// reversal of a ticket of another site, unknown, or already reversed (or waiting for a controller) is refused for good.
/// </summary>
public sealed class ReverseTicket(ReversalStores stores, TicketEvidence evidence, ITenantContext tenant, TimeProvider clock) : ISyncCommandHandler
{
    public const string Name = "weighbridge.ticket.reverse.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("weighbridge.reversal_invalid", Retryable: false);

    /// <summary>Another signed record already has this reversal's ID.</summary>
    public static readonly HandlerOutcome.Rejected ReversalExists = new("weighbridge.reversal_exists", Retryable: false);

    public static readonly HandlerOutcome.Rejected TicketUnknown = new(TicketReading.NotFound.Code, Retryable: false);

    public static readonly HandlerOutcome.Rejected AlreadyReversed = new(ReversalRules.AlreadyReversed.Code, Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Signed(command.Payload) is not { } signed)
        {
            return Invalid;
        }

        await stores.Tickets.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await stores.Reversals.FindAsync(new TicketReversalId(signed.Record.ReversalId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == signed.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : ReversalExists;
        }

        var refused = await evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false);
        return refused ?? await RequestedAsync(command, signed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The reversal record and its envelope, bound to each other; null when either is not right.</summary>
    private static SignedReversal? Signed(JsonElement payload)
    {
        if (!payload.TryGetProperty("record", out var json) || ReversalRecord.Read(json) is not { } record)
        {
            return null;
        }

        var (signed, problem) = SignedPayloads.Read(payload, new SignedRecordKey(ReversalRecord.Type, record.ReversalId, 1));
        return problem == SignedPayloadProblem.None ? new SignedReversal(record, signed!) : null;
    }

    /// <summary>The original checked (known, not reversed yet), then the reversal stored pending.</summary>
    private async Task<HandlerOutcome> RequestedAsync(VerifiedCommand command, SignedReversal signed, CancellationToken cancellationToken)
    {
        var originalId = new ScaleTicketId(signed.Record.TicketId);
        if (await stores.Tickets.FindAsync(originalId, cancellationToken).ConfigureAwait(false) is not { } original)
        {
            return TicketUnknown;
        }

        if (await stores.Reversals.OpenOfAsync(originalId, cancellationToken).ConfigureAwait(false))
        {
            return AlreadyReversed;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var requested = TicketReversal.Request(clock, company, signed.Request(command), original);
        if (!requested.IsSuccess)
        {
            return new HandlerOutcome.Rejected(requested.Error.Code, Retryable: false);
        }

        var added = await stores.Reversals.TryAddAsync(requested.Value, cancellationToken).ConfigureAwait(false);
        return added ? new HandlerOutcome.Accepted(requested.Value.Id.Value) : AlreadyReversed;
    }

    /// <summary>A reversal record with its signed payload; the envelope's members are read once Trust's rules are known to hold.</summary>
    private sealed record SignedReversal(ReversalRecord Record, SignedPayload Payload)
    {
        /// <summary>The envelope's ID (empty while it may still be malformed: then it matches no stored reversal).</summary>
        public Guid EnvelopeId =>
            Payload.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

        public ReversalRequest Request(VerifiedCommand command) => new()
        {
            Id = new TicketReversalId(Record.ReversalId),
            SiteId = command.SiteId,
            DeviceId = command.DeviceId,
            Reason = Record.Reason,
            Weighmaster = Guid.Parse(Payload.Envelope.GetProperty("signer").GetProperty("userId").GetString()!),
            EnvelopeId = EnvelopeId,
            CommandId = command.CommandId,
            RecordHash = Payload.Envelope.GetProperty("payloadHash").GetString()!,
        };
    }
}

/// <summary>What a controller says when declining a reversal.</summary>
public sealed record ReversalDeclineInput(string? Reason);

/// <summary>
/// The controller's decision on a reversal (ADR-0051 §2): with <see cref="WeighbridgePermissions.ReversalsCountersign"/> on
/// the reversal's site and a recent sign-in (the endpoint asks it), on the version read. Four eyes: the decider's field
/// account is neither the reversal's weighmaster nor the original ticket's (TC-P3-WB-021).
/// </summary>
public sealed class ReversalDecisions(ReversalStores stores, ICallerAccess caller, IReviewers reviewers, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("weighbridge.reversal_not_found", "No such reversal on your sites.");

    public Task<Result<TicketReversal>> CountersignAsync(Guid reversalId, uint? expectedVersion, CancellationToken cancellationToken) =>
        DecideAsync(new ReversalDecision(reversalId, expectedVersion, reversal => reversal.Countersign(clock, caller.Subject)), cancellationToken);

    public Task<Result<TicketReversal>> DeclineAsync(Guid reversalId, ReversalDeclineInput input, uint? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return DecideAsync(new ReversalDecision(reversalId, expectedVersion, reversal => reversal.Decline(clock, caller.Subject, input.Reason)), cancellationToken);
    }

    private async Task<Result<TicketReversal>> DecideAsync(ReversalDecision decision, CancellationToken cancellationToken)
    {
        // The reversal first: outside the caller's sites it does not exist, whatever the request says.
        var reversal = await stores.Reversals.FindAsync(new TicketReversalId(decision.ReversalId), cancellationToken).ConfigureAwait(false);
        if (reversal is null || !caller.Current.ScopeOf(WeighbridgePermissions.ReversalsCountersign).CoversSite(reversal.SiteId))
        {
            return NotFound;
        }

        if (!RecordVersions.Matches(reversal.Version, decision.ExpectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var original = await stores.Tickets.FindAsync(reversal.TicketId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A reversal names a stored ticket.");
        var refused = ReversalRules.FourEyes(await PersonAsync(cancellationToken).ConfigureAwait(false), reversal, original) ?? decision.Act(reversal);
        if (refused is not null)
        {
            return refused;
        }

        var saved = await stores.Reversals.TrySaveAsync(
            (connection, transaction) => stores.Rates.JudgeAsync(reversal.SiteId, connection, transaction, cancellationToken), cancellationToken).ConfigureAwait(false);
        return saved ? reversal : RecordVersions.Conflict;
    }

    /// <summary>The caller's linked field account; null for an office account, which signed nothing.</summary>
    private async Task<Guid?> PersonAsync(CancellationToken cancellationToken) =>
        caller.Subject is { } subject ? await reviewers.FieldAccountOfAsync(subject, cancellationToken).ConfigureAwait(false) : null;

    private sealed record ReversalDecision(Guid ReversalId, uint? ExpectedVersion, Func<TicketReversal, Error?> Act);
}

/// <summary>Reversals for the portal: only of the caller's sites; another site's reversal does not exist for them (404).</summary>
public sealed class ReversalReading(ITicketReversalStore store, ICallerAccess caller)
{
    public async Task<Result<TicketReversal>> GetAsync(TicketReversalId id, CancellationToken cancellationToken)
    {
        var reversal = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return reversal is not null && Sees(reversal.SiteId) ? reversal : ReversalDecisions.NotFound;
    }

    /// <summary>The newest reversals the query asks for, of the sites the caller sees, at most <see cref="TicketReading.MaxTake"/>.</summary>
    public async Task<IReadOnlyList<TicketReversal>> ListAsync(ReversalQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var found = await store.ListAsync(query with { Take = Math.Clamp(query.Take, 1, TicketReading.MaxTake) }, cancellationToken).ConfigureAwait(false);
        return [.. found.Where(r => Sees(r.SiteId))];
    }

    private bool Sees(Guid siteId) => caller.Current.ScopeOf(WeighbridgePermissions.TicketsRead).CoversSite(siteId);
}
