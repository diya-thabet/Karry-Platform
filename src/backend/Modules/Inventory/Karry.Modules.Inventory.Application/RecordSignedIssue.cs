using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>A signed issue and why it was not posted, when it was not.</summary>
public sealed record SignedUnposted(UnpostedIssue Unposted, SignedIssue Issue);

/// <summary>Persistence port of signed issues (append-only) and those not posted, in the caller's unit of work.</summary>
public interface ISignedIssueStore
{
    /// <summary>Joins the upload's transaction.</summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<SignedIssue?> FindAsync(SignedIssueId id, CancellationToken cancellationToken);

    /// <summary>The issues of the store that were not posted, open ones first, newest first.</summary>
    Task<IReadOnlyList<SignedUnposted>> UnpostedAsync(WarehouseId store, CancellationToken cancellationToken);

    /// <summary>An issue not posted, tracked so that settling changes it.</summary>
    Task<SignedUnposted?> FindUnpostedAsync(SignedIssueId id, CancellationToken cancellationToken);

    void Add(SignedIssue issue);

    void Add(UnpostedIssue unposted);
}

/// <summary>
/// <c>inventory.issue.record.v1</c> (US-P5-INV-05 AC1, AC4; ADR-0059): parts handed over with two signatures. Kept
/// whatever is off, then posted; when the stock cannot say where the parts came from, it waits for a person.
/// Refused for good are only a wrong shape, an envelope bound to another record or that Trust refuses, a store the
/// company does not have, and an ID used again with other content.
/// </summary>
public sealed class RecordSignedIssue(ISignedIssueStore issues, IWarehouseStore stores, IStockStore stock, IssuePosting posting, IssueEvidence evidence, TimeProvider clock) : ISyncCommandHandler
{
    public const string Name = "inventory.issue.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("inventory.issue_record_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("inventory.envelope_mismatch", Retryable: false);

    public static readonly HandlerOutcome.Rejected Exists = new("inventory.issue_record_exists", Retryable: false);

    public static readonly HandlerOutcome.Rejected StoreUnknown = new("inventory.store_unknown", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (signed, problem) = Bind(command);
        if (signed is null)
        {
            return problem!;
        }

        await issues.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await issues.FindAsync(new SignedIssueId(signed.Record.IssueId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return IsSame(stored, signed) ? OutcomeOf(stored) : Exists;
        }

        if (await stores.FindAsync(new WarehouseId(signed.Record.WarehouseId), cancellationToken).ConfigureAwait(false) is not { } store)
        {
            return StoreUnknown;
        }

        if (await evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var off = await evidence.FlagsAsync(signed.Signers, new HandedOver(command.SiteId, signed.Record.At), store, cancellationToken).ConfigureAwait(false);
        var kept = await stock.PostingAsync(() => KeepAsync(store, signed, (command, off), cancellationToken), cancellationToken).ConfigureAwait(false);
        return kept.IsSuccess ? OutcomeOf(kept.Value) : throw new InvalidOperationException($"Signed issue {signed.Record.IssueId} was not kept: {kept.Error.Code}.");
    }

    /// <summary>The same envelope over the same content; it is answered as it was the first time.</summary>
    private static bool IsSame(SignedIssue stored, Bound signed) =>
        stored.IssuerEnvelopeId == signed.Signers.IssuerEnvelope && stored.RecordHash == HashOf(signed.Payload.First);

    private static HandlerOutcome OutcomeOf(SignedIssue issue) =>
        issue.Flags.Count == 0 ? new HandlerOutcome.Accepted(issue.Id.Value) : new HandlerOutcome.Conflict(issue.Id.Value, issue.Flags);

    /// <summary>The record and both its envelopes, bound to each other; a final rejection when any is not right.</summary>
    private static (Bound? Signed, HandlerOutcome.Rejected? Problem) Bind(VerifiedCommand command)
    {
        if (RecordIn(command.Payload) is not { } record)
        {
            return (null, Invalid);
        }

        var (signed, problem) = SignedPayloads.ReadCoSigned(command.Payload, new SignedRecordKey(SignedIssueRecord.Type, record.IssueId, 1));
        if (signed is null)
        {
            return (null, problem == SignedPayloadProblem.EnvelopeMismatch ? EnvelopeMismatch : Invalid);
        }

        var signers = new IssueSigners(SignerOf(signed.First), SignerOf(signed.Second), EnvelopeOf(signed.First), EnvelopeOf(signed.Second));
        return (new Bound(record, signed, signers), null);
    }

    private static SignedIssueRecord? RecordIn(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("record", out var json) ? SignedIssueRecord.Read(json) : null;

    // Read before Trust has judged the envelope: what is not an ID reads as empty, and Trust then refuses the envelope.
    private static Guid EnvelopeOf(SignedPayload payload) => IdIn(payload.Envelope, "envelopeId");

    private static string? HashOf(SignedPayload payload) =>
        payload.Envelope.TryGetProperty("payloadHash", out var hash) && hash.ValueKind == JsonValueKind.String ? hash.GetString() : null;

    private static Guid SignerOf(SignedPayload payload) => payload.Envelope.TryGetProperty("signer", out var signer) ? IdIn(signer, "userId") : Guid.Empty;

    private static Guid IdIn(JsonElement json, string member) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(member, out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

    /// <summary>Tries to post it, and keeps the signed issue either way; what a failed try had taken is forgotten first.</summary>
    private async Task<Result<SignedIssue>> KeepAsync(Warehouse store, Bound signed, (VerifiedCommand Command, IReadOnlyList<string> Off) arrived, CancellationToken cancellationToken)
    {
        var (id, content, command) = (new SignedIssueId(signed.Record.IssueId), signed.Record.Content(), arrived.Command);
        var flags = new List<string>(arrived.Off);
        var posted = await PostAsync(store, signed, flags, cancellationToken).ConfigureAwait(false);
        if (!posted.IsSuccess)
        {
            stock.Forget();
            flags.Add(SignedIssueFlags.NotPosted);
        }

        var arrival = new SignedArrival(command.SiteId, command.DeviceId, command.CommandId, HashOf(signed.Payload.First)!);
        var issue = SignedIssue.Keep(clock, (store.TenantId, id), content, new SignedEvidence(signed.Signers, arrival, flags));
        issues.Add(issue);
        if (!posted.IsSuccess)
        {
            issues.Add(UnpostedIssue.Open(issue, posted.Error.Code));
        }

        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? issue : BuildingBlocks.Persistence.RecordVersions.Conflict;
    }

    private async Task<Result<StockIssue>> PostAsync(Warehouse store, Bound signed, List<string> flags, CancellationToken cancellationToken)
    {
        if (Unusable(store) is { } closed)
        {
            return closed;
        }

        var content = signed.Record.Content();
        var found = await posting.FindAsync(content.Target, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        if (found.Value.Unusable is not null)
        {
            flags.Add(content.Target.WorkOrderId is null ? SignedIssueFlags.MachineOutOfService : SignedIssueFlags.WorkOrderClosed);
        }

        var word = new IssueWord(signed.Signers.Issuer.ToString("D", CultureInfo.InvariantCulture), new SignedIssueId(signed.Record.IssueId));
        return await posting.PostAsync(store, (found.Value.Target, content.Lines), word, cancellationToken).ConfigureAwait(false);
    }

    private static Error? Unusable(Warehouse store)
    {
        if (store.Status == WarehouseStatus.Archived)
        {
            return Warehouse.IsArchived;
        }

        return store.Kind == WarehouseKind.Quarantine ? Warehouse.IsQuarantine : null;
    }

    private sealed record Bound(SignedIssueRecord Record, CoSignedPayload Payload, IssueSigners Signers);
}
