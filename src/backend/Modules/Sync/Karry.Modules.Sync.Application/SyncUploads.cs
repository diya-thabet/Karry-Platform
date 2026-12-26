using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Sync.Domain;
using Karry.SharedKernel.Canonical;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Sync.Application;

/// <summary>
/// A command as the tablet's outbox holds it (ADR-0028 §6, <c>@karry/offline</c> <c>OutboxRecord</c>):
/// <paramref name="Signature"/> is ES256 (IEEE P1363, base64url) over the RFC 8785 form of the other five members.
/// </summary>
public sealed record UploadedCommand(string? CommandId, long Sequence, string? Type, JsonElement Payload, string? DeviceTime, string? Signature);

public sealed record UploadBatch(IReadOnlyList<UploadedCommand>? Commands);

/// <summary>
/// What happened to one command: <c>accepted</c>, <c>conflict</c> (stored and flagged, <see cref="Flags"/>),
/// <c>duplicate</c>, <c>waiting</c> (kept until an earlier number comes) or <c>rejected</c> (with <see cref="Code"/>;
/// <see cref="Retryable"/> when sending it again later can succeed). Every status but <c>rejected</c> means the server
/// has the command: the tablet marks it sent.
/// </summary>
public sealed record CommandReceipt(Guid CommandId, string Status, string? Code, bool Retryable, IReadOnlyList<string> Flags);

/// <summary>
/// The answer to a batch, in its order; <see cref="LastSequence"/> is the device's last stored sequence number and
/// <see cref="ServerTime"/> the server's clock when it answered (the tablet measures its offset from it, ADR-0031 §6).
/// </summary>
/// <see cref="MissingSequences"/> lists the numbers to send again so that waiting commands can be handled (ADR-0031 §4).
public sealed record BatchReceipt(IReadOnlyList<CommandReceipt> Results, long LastSequence, IReadOnlyList<long> MissingSequences, DateTimeOffset ServerTime);

/// <summary>
/// One upload of a tablet, in one database transaction (ADR-0031 §2). Opening it takes the tablet's lock, so crossing
/// uploads of one tablet run one after the other and each decides against what the previous one stored.
/// </summary>
public interface IInboxSession : IAsyncDisposable
{
    /// <summary>The batch's commands the device has already uploaded (received or quarantined).</summary>
    IReadOnlySet<CommandId> Stored { get; }

    /// <summary>The batch's commands already kept as unhandled (their type was unknown when they came).</summary>
    IReadOnlySet<CommandId> Unhandled { get; }

    /// <summary>The highest sequence number among the device's received commands; 0 before its first.</summary>
    long LastSequence { get; }

    /// <summary>The device's commands waiting for an earlier number (at most <see cref="InboxRules.MaxWaiting"/>).</summary>
    IReadOnlyList<WaitingCommand> Waiting { get; }

    /// <summary>The transaction command handlers join.</summary>
    ISyncTransaction Transaction { get; }

    Task SavepointAsync(string name, CancellationToken cancellationToken);

    Task ReleaseAsync(string name, CancellationToken cancellationToken);

    /// <summary>Undoes everything done since the savepoint, also after a failed statement.</summary>
    Task RollbackToAsync(string name, CancellationToken cancellationToken);

    void Add(InboxCommand command);

    void Add(ProcessedCommand processed);

    void Add(UnhandledCommand unhandled);

    void Add(WaitingCommand waiting);

    void Add(CommandEvidence evidence);

    /// <summary>Keeps the tablet's latest clock offset (ADR-0031 §6).</summary>
    void MeasureClock(TenantId tenant, int offsetMs, DateTimeOffset measuredAt);

    /// <summary>
    /// Writes what was added and commits, with the handlers' work; false (nothing kept) if a row was stored by an upload
    /// that did not take the tablet's lock, which should never happen.
    /// </summary>
    Task<bool> CommitAsync(CancellationToken cancellationToken);
}

public interface IInboxStore
{
    /// <summary>Starts the upload's transaction, takes the tablet's lock and reads what the batch is decided against.</summary>
    Task<IInboxSession> OpenAsync(Guid deviceId, IReadOnlyCollection<CommandId> ids, CancellationToken cancellationToken);
}

/// <summary>The bytes a tablet signs for a command: RFC 8785 of <c>{commandId, deviceTime, payload, sequence, type}</c>.</summary>
public static class CommandBody
{
    /// <summary>The canonical text, or null when the payload is not an object or holds a number a double cannot carry exactly.</summary>
    public static string? Canonical(UploadedCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var unsigned = new JsonObject
        {
            ["commandId"] = command.CommandId,
            ["sequence"] = command.Sequence,
            ["type"] = command.Type,
            ["payload"] = JsonNode.Parse(command.Payload.GetRawText()),
            ["deviceTime"] = command.DeviceTime,
        };
        try
        {
            return Encoding.UTF8.GetString(JsonCanonicalizer.Canonicalize(unsigned.ToJsonString()));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public sealed class UploadBatchValidator : AbstractValidator<UploadBatch>
{
    public UploadBatchValidator()
    {
        RuleFor(b => b.Commands).Must(c => c is { Count: >= 1 and <= InboxRules.MaxCommands })
            .WithMessage($"Send 1 to {InboxRules.MaxCommands} commands.");
        RuleForEach(b => b.Commands).NotNull().ChildRules(command =>
        {
            command.RuleFor(c => c.CommandId).Must(id => InboxRules.TryParseCommandId(id, out _)).WithMessage("A lowercase UUIDv7 is required.");
            command.RuleFor(c => c.Sequence).GreaterThanOrEqualTo(1);
            command.RuleFor(c => c.Type).Must(InboxRules.IsCommandType).WithMessage("A versioned command type is required, e.g. production.trip_recorded.v1.");
            command.RuleFor(c => c.DeviceTime).Must(t => InboxRules.TryParseDeviceTime(t, out _)).WithMessage("An ISO 8601 time with an offset is required.");
            command.RuleFor(c => c.Signature).NotEmpty().MaximumLength(100);
            command.RuleFor(c => c.Payload).Must((c, _) => CommandBody.Canonical(c) is { } body && Encoding.UTF8.GetByteCount(body) <= InboxRules.MaxBodyBytes)
                .WithMessage($"The payload must be a JSON object of at most {InboxRules.MaxBodyBytes / 1024} KB whose numbers are exact (amounts as strings).");
        });
    }
}

/// <summary>
/// Uploads from tablets (ADR-0028 §6, ADR-0031): each command is checked against the device's key and its place in
/// the device's sequence, handled by the module that owns its type, and stored in the inbox, all in one transaction;
/// the answer gives each command's final status. A revoked device's commands are stored quarantined, never handled,
/// and the device is told it is revoked (§3).
/// </summary>
public sealed partial class SyncUploads(
    IInboxStore store, IDeviceDirectory devices, SyncCommandRunner runner, IIntegrityFlags integrity, ITenantContext tenant, TimeProvider clock,
    ILogger<SyncUploads> logger)
{
    public static readonly Error Revoked = Error.Forbidden(PermissionMiddleware.RevokedDeviceCode, "This tablet has been revoked.");

    /// <summary>The subject of a revoked tablet's flag: the command it uploaded, kept quarantined.</summary>
    public const string QuarantinedCommand = "sync_command";

    public static readonly Error BatchConflict = Error.Conflict("sync.batch_conflict", "Another upload of this tablet was stored at the same time; send the batch again.");

    public async Task<Result<BatchReceipt>> UploadAsync(DeviceCaller caller, UploadBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var tenantId = tenant.Current ?? throw new InvalidOperationException("A device request always runs for its tenant.");
        var uploaded = batch.Commands!;
        var commands = uploaded.Select(c => Signed(c)).ToList();
        await using var session = await store.OpenAsync(caller.DeviceId, [.. commands.Select(c => c.Id)], cancellationToken).ConfigureAwait(false);
        var upload = new Upload(session, caller, tenantId, clock.GetUtcNow(), [.. session.Unhandled]);
        if (caller.Revoked)
        {
            return await QuarantineAsync(upload, commands, cancellationToken).ConfigureAwait(false);
        }

        var key = await devices.FindAsync(caller.DeviceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An authenticated device has a key.");
        var offset = OffsetOf(caller, upload.Now);
        session.MeasureClock(tenantId, offset, upload.Now);
        var earlier = session.Waiting.ToDictionary(w => w.Id);
        var plan = await InboxRules.DecideAsync(
            new DeviceInbox(session.LastSequence, session.Stored, [.. earlier.Values.Select(w => new UploadCandidate(w.Id, w.Sequence, SignatureValid: true))]),
            commands.Select(c => new UploadCandidate(c.Id, c.Sequence, Verify(key, c))),
            c => runner.HandleAsync(
                upload, c.Index >= 0 ? new Arrival(commands[c.Index], uploaded[c.Index].Payload, upload.Now, offset) : Arrival.Of(earlier[c.Id]), cancellationToken))
            .ConfigureAwait(false);
        foreach (var held in plan.Held)
        {
            session.Add(new WaitingCommand(new CommandSource(tenantId, caller.DeviceId), commands[held.Index], upload.Now, offset));
        }

        if (!await session.CommitAsync(cancellationToken).ConfigureAwait(false))
        {
            return BatchConflict;
        }

        LogPlan(caller.DeviceId, plan);
        return ReceiptOf(plan);
    }

    /// <summary>
    /// The tablet's clock against ours: the time it signed this request (whole seconds, so within a second plus the
    /// network time). Assertions are refused beyond 5 minutes of skew, so the offset stays within that.
    /// </summary>
    private static int OffsetOf(DeviceCaller caller, DateTimeOffset now) => caller.IssuedAt is { } signedAt ? DeviceClock.OffsetOf(signedAt, now) : 0;

    private BatchReceipt ReceiptOf(UploadPlan plan) => new(
        [.. plan.Decisions.Select(d => new CommandReceipt(d.Id.Value, d.Outcome.ToString().ToLowerInvariant(), d.Code, d.Retryable, d.Flags ?? []))],
        plan.LastSequence, plan.MissingSequences, clock.GetUtcNow());

    /// <summary>
    /// A revoked tablet's new commands are stored quarantined, never handled (ADR-0031 §3). RULE-FO-07 (a security rule,
    /// never switched off): each is a flag, in the same transaction as its quarantine, linked to the tablet.
    /// </summary>
    private async Task<Result<BatchReceipt>> QuarantineAsync(Upload upload, IReadOnlyList<SignedCommand> commands, CancellationToken cancellationToken)
    {
        var (session, caller) = (upload.Session, upload.Caller);
        var kept = commands.Where(c => !session.Stored.Contains(c.Id)).DistinctBy(c => c.Id).ToList();
        kept.ForEach(c => session.Add(InboxCommand.Quarantine(upload.Tenant, caller.DeviceId, c, upload.Now)));
        foreach (var command in kept)
        {
            await FlagRevokedAsync(upload, command, cancellationToken).ConfigureAwait(false);
        }

        if (!await session.CommitAsync(cancellationToken).ConfigureAwait(false))
        {
            return BatchConflict;
        }

        LogQuarantined(logger, caller.DeviceId, kept.Count);
        return Revoked;
    }

    private Task FlagRevokedAsync(Upload upload, SignedCommand command, CancellationToken cancellationToken)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = command.Type,
            ["deviceTime"] = command.DeviceTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        var finding = new Finding("revoked", [new FlagSubject("device", upload.Caller.DeviceId)], [], details);
        var transaction = upload.Session.Transaction;
        return integrity.SyncAsync(
            transaction.Connection, transaction.Transaction,
            new RuleFindings(new FlagSubject(QuarantinedCommand, command.Id.Value), IntegrityRules.RevokedDevice, upload.Caller.SiteId, [finding]), cancellationToken);
    }

    private void LogPlan(Guid deviceId, UploadPlan plan)
    {
        if (plan.Promoted.Count > 0)
        {
            var handled = plan.Promoted.Count(d => d.Stored);
            LogPromoted(logger, deviceId, handled, plan.Promoted.Count);
        }

        var invalid = plan.Decisions.Count(d => d.Code == InboxRules.SignatureInvalid);
        if (invalid > 0)
        {
            LogBadSignatures(logger, deviceId, invalid);
        }
    }

    /// <summary>The command as stored; the validator has already checked every part.</summary>
    private static SignedCommand Signed(UploadedCommand command) =>
        InboxRules.TryParseCommandId(command.CommandId, out var id) && InboxRules.TryParseDeviceTime(command.DeviceTime, out var deviceTime)
            ? new SignedCommand(id, command.Sequence, command.Type!, deviceTime, CommandBody.Canonical(command)!, command.Signature!)
            : throw new InvalidOperationException("The batch was not validated.");

    /// <summary>Base64url of exactly 64 bytes (r and s), and nothing after them.</summary>
    private static bool TryDecode(string text, Span<byte> signature) =>
        Base64Url.DecodeFromChars(text, signature, out var consumed, out var written) == System.Buffers.OperationStatus.Done
        && consumed == text.Length && written == 64;

    private static bool Verify(DeviceKey key, SignedCommand command)
    {
        Span<byte> signature = stackalloc byte[75];
        if (!TryDecode(command.Signature, signature))
        {
            return false;
        }

        using var ecdsa = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key.X, Y = key.Y } });
        return ecdsa.VerifyData(Encoding.UTF8.GetBytes(command.Body), signature[..64], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    [LoggerMessage(EventId = 7201, Level = LogLevel.Warning, Message = "Revoked device {DeviceId} uploaded commands; {Count} new one(s) quarantined")]
    private static partial void LogQuarantined(ILogger logger, Guid deviceId, int count);

    [LoggerMessage(EventId = 7202, Level = LogLevel.Warning, Message = "Device {DeviceId} uploaded {Count} command(s) whose signature does not verify")]
    private static partial void LogBadSignatures(ILogger logger, Guid deviceId, int count);

    [LoggerMessage(EventId = 7205, Level = LogLevel.Information, Message = "Device {DeviceId}: {Stored} of {Count} waiting command(s) handled after their gap closed")]
    private static partial void LogPromoted(ILogger logger, Guid deviceId, int stored, int count);
}

/// <summary>
/// One upload of a tablet: its session, the tablet, its company, the server's time when it came, and the commands
/// kept as unhandled so far (each is kept once).
/// </summary>
internal sealed record Upload(IInboxSession Session, DeviceCaller Caller, TenantId Tenant, DateTimeOffset Now, HashSet<CommandId> KeptUnhandled);

/// <summary>
/// A command as it came: now, or earlier for one that waited for an earlier number, which keeps the time and clock
/// offset of its arrival (ADR-0031 §4, §6).
/// </summary>
internal sealed record Arrival(SignedCommand Command, JsonElement Payload, DateTimeOffset ReceivedAt, int ClockOffsetMs)
{
    public static Arrival Of(WaitingCommand waiting) => new(waiting.Command, PayloadOf(waiting.Body), waiting.ReceivedAt, waiting.ClockOffsetMs);

    /// <summary>The payload of a stored command, from the text the tablet signed.</summary>
    private static JsonElement PayloadOf(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("payload").Clone();
    }
}

/// <summary>
/// Hands one command of an upload to its type's handler (ADR-0031 §2–§3), after checking the blobs it names (ADR-0032):
/// a savepoint per command, so a handler that throws or rejects leaves nothing behind and the batch goes on.
/// </summary>
public sealed partial class SyncCommandRunner(
    SyncCommandTypes handlers, IServiceScopeFactory scopes, IEvidenceStore evidenceStore, SyncBlobMetrics blobMetrics, ILogger<SyncCommandRunner> logger)
{
    /// <summary>A command being handled: its upload, how it came, and the blobs it names (checked).</summary>
    private sealed record Handling(Upload Upload, Arrival Arrival, IReadOnlyList<EvidenceRef> Evidence)
    {
        public SignedCommand Command => Arrival.Command;

        public string Savepoint => $"command_{Command.Sequence}";
    }

    /// <summary>
    /// Hands a command that is next in the device's sequence to its type's handler, inside a savepoint: if the handler
    /// throws or rejects, nothing of the command remains and the batch goes on (ADR-0031 §2–§3).
    /// </summary>
    internal async Task<UploadDecision> HandleAsync(Upload upload, Arrival arrival, CancellationToken cancellationToken)
    {
        if (handlers.HandlerOf(arrival.Command.Type) is not { } handlerType)
        {
            return Unknown(upload, arrival);
        }

        var (evidence, refused) = await CheckEvidenceAsync(upload, arrival, cancellationToken).ConfigureAwait(false);
        if (refused is { } refusal)
        {
            return Rejection(upload, arrival, refusal.Code, refusal.Retryable);
        }

        var handling = new Handling(upload, arrival, evidence);
        return await RunHandlerAsync(handling, handlerType, cancellationToken).ConfigureAwait(false) is { } outcome
            ? await SettleAsync(handling, outcome, cancellationToken).ConfigureAwait(false)
            : UploadDecision.Rejected(arrival.Command.Id, InboxRules.HandlerFailed, retryable: true);
    }

    /// <summary>No module handles the type (yet): the command is kept as unhandled, and the tablet sends it again later.</summary>
    private UploadDecision Unknown(Upload upload, Arrival arrival)
    {
        var command = arrival.Command;
        if (upload.KeptUnhandled.Add(command.Id))
        {
            upload.Session.Add(new UnhandledCommand(new CommandSource(upload.Tenant, upload.Caller.DeviceId), command, InboxRules.TypeUnknown, arrival.ReceivedAt));
        }

        LogTypeUnknown(logger, upload.Caller.DeviceId, command.Type);
        return UploadDecision.Rejected(command.Id, InboxRules.TypeUnknown, retryable: true);
    }

    /// <summary>The handler's outcome, inside the command's savepoint; null (rolled back and logged) when the handler failed.</summary>
    private async Task<HandlerOutcome?> RunHandlerAsync(Handling handling, Type handlerType, CancellationToken cancellationToken)
    {
        var (upload, command) = (handling.Upload, handling.Command);
        var verified = new VerifiedCommand(command.Id.Value, upload.Caller.DeviceId, upload.Caller.SiteId, command.Sequence, command.Type,
            handling.Arrival.Payload.Clone(), command.DeviceTime, handling.Arrival.ReceivedAt, handling.Arrival.ClockOffsetMs, command.Body);
        await upload.Session.SavepointAsync(handling.Savepoint, cancellationToken).ConfigureAwait(false);
        try
        {
            // A scope per command: a handler that failed leaves nothing tracked behind for the next one.
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(upload.Tenant);
            var handler = (ISyncCommandHandler)scope.ServiceProvider.GetRequiredService(handlerType);
            if (handler.Type != command.Type)
            {
                throw new InvalidOperationException($"{handlerType.FullName} is registered for {command.Type} but handles {handler.Type}.");
            }

            return await handler.HandleAsync(verified, upload.Session.Transaction, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await upload.Session.RollbackToAsync(handling.Savepoint, cancellationToken).ConfigureAwait(false);
            LogHandlerFailed(logger, ex, upload.Caller.DeviceId, command.Type, command.Id.Value);
            return null;
        }
    }

    /// <summary>Keeps what the handler did (accepted or conflict), or undoes it (rejected).</summary>
    private async Task<UploadDecision> SettleAsync(Handling handling, HandlerOutcome outcome, CancellationToken cancellationToken)
    {
        var (session, command) = (handling.Upload.Session, handling.Command);
        switch (outcome)
        {
            case HandlerOutcome.Accepted accepted:
                await session.ReleaseAsync(handling.Savepoint, cancellationToken).ConfigureAwait(false);
                Store(handling, UploadOutcome.Accepted, accepted.RecordId, []);
                return UploadDecision.Accepted(command.Id);
            case HandlerOutcome.Conflict conflict:
                await session.ReleaseAsync(handling.Savepoint, cancellationToken).ConfigureAwait(false);
                Store(handling, UploadOutcome.Conflict, conflict.RecordId, conflict.Flags);
                return new UploadDecision(command.Id, UploadOutcome.Conflict, null, Flags: conflict.Flags);
            case HandlerOutcome.Rejected rejected:
                await session.RollbackToAsync(handling.Savepoint, cancellationToken).ConfigureAwait(false);
                return Rejection(handling.Upload, handling.Arrival, rejected.Code, rejected.Retryable);
            default:
                throw new InvalidOperationException($"Unknown handler outcome {outcome}.");
        }
    }

    private UploadDecision Rejection(Upload upload, Arrival arrival, string code, bool retryable) =>
        retryable ? UploadDecision.Rejected(arrival.Command.Id, code, retryable: true) : KeepRejected(upload, arrival, code);

    /// <summary>
    /// A final rejection takes its place in the sequence, kept with its code, so the tablet's later commands are not
    /// blocked behind a command it can never change (ADR-0031 §3). Nothing of it was handled.
    /// </summary>
    private UploadDecision KeepRejected(Upload upload, Arrival arrival, string code)
    {
        var (command, deviceId) = (arrival.Command, upload.Caller.DeviceId);
        upload.Session.Add(InboxCommand.Receive(upload.Tenant, deviceId, command, arrival.ReceivedAt));
        upload.Session.Add(ProcessedCommand.Rejected(new CommandSource(upload.Tenant, deviceId), command.Id, code, upload.Now));
        LogKeptRejected(logger, deviceId, command.Id.Value, code);
        return UploadDecision.RejectedAndKept(command.Id, code);
    }

    private static void Store(Handling handling, UploadOutcome stored, Guid? recordId, IReadOnlyList<string> flags)
    {
        var (upload, command) = (handling.Upload, handling.Command);
        var (tenantId, deviceId) = (upload.Tenant, upload.Caller.DeviceId);
        upload.Session.Add(InboxCommand.Receive(tenantId, deviceId, command, handling.Arrival.ReceivedAt));
        var from = new CommandSource(tenantId, deviceId);
        upload.Session.Add(new ProcessedCommand(from, command.Id, new CommandOutcome(stored, recordId, flags), upload.Now));
        foreach (var blob in handling.Evidence)
        {
            upload.Session.Add(new CommandEvidence(from, command.Id, new EvidenceContent(blob.Sha256, blob.Size, blob.ContentType), upload.Now));
        }
    }

    /// <summary>
    /// The blobs the command's signed payload names must be in the store, under this tablet's keys, exactly as named
    /// (ADR-0032 §2): a missing one is retryable (the tablet uploads it and sends again); other content under the key
    /// (only possible by writing to the store around the API) is refused for good and logged as a security event.
    /// </summary>
    private async Task<(IReadOnlyList<EvidenceRef> Evidence, (string Code, bool Retryable)? Refused)> CheckEvidenceAsync(
        Upload upload, Arrival arrival, CancellationToken cancellationToken)
    {
        if (CommandEvidenceRefs.Read(arrival.Payload) is not { } evidence)
        {
            return ([], (SyncBlobRules.EvidenceInvalid, false));
        }

        if (evidence.Count == 0)
        {
            return (evidence, null);
        }

        if (!evidenceStore.Available)
        {
            blobMetrics.Count(SyncBlobMetrics.Unavailable);
            return (evidence, (SyncBlobRules.UnavailableCode, true));
        }

        foreach (var blob in evidence)
        {
            if (await BlobProblemAsync(upload, arrival.Command, blob, cancellationToken).ConfigureAwait(false) is { } problem)
            {
                return (evidence, problem);
            }
        }

        return (evidence, null);
    }

    /// <summary>What is wrong with one named blob in the store (counted), or null when it is there exactly as named.</summary>
    private async Task<(string Code, bool Retryable)?> BlobProblemAsync(Upload upload, SignedCommand command, EvidenceRef blob, CancellationToken cancellationToken)
    {
        BlobHead? head;
        try
        {
            head = await evidenceStore.HeadAsync(EvidenceKeys.For(upload.Tenant.Value, upload.Caller.DeviceId, blob.Sha256), cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectStoreUnavailableException)
        {
            blobMetrics.Count(SyncBlobMetrics.Unavailable);
            return (SyncBlobRules.UnavailableCode, true);
        }

        if (head is null)
        {
            blobMetrics.Count(SyncBlobMetrics.Missing);
            return (SyncBlobRules.BlobMissing, true);
        }

        if (!Holds(head, blob))
        {
            blobMetrics.Count(SyncBlobMetrics.Mismatch);
            LogBlobMismatch(logger, upload.Caller.DeviceId, command.Id.Value, blob.Sha256);
            return (SyncBlobRules.BlobMismatch, false);
        }

        blobMetrics.Count(SyncBlobMetrics.Verified);
        return null;
    }

    /// <summary>The stored object is the named blob: same size, checksum and type.</summary>
    private static bool Holds(BlobHead head, EvidenceRef blob) =>
        (head.Size, head.Sha256, head.ContentType) == (blob.Size, SyncBlobRules.ToBase64(blob.Sha256), blob.ContentType);

    [LoggerMessage(EventId = 7209, Level = LogLevel.Warning, Message = "Command {CommandId} of tablet {DeviceId} was rejected for good ({Code}) and kept in its sequence")]
    private static partial void LogKeptRejected(ILogger logger, Guid deviceId, Guid commandId, string code);

    [LoggerMessage(EventId = 7208, Level = LogLevel.Warning,
        Message = "Security: command {CommandId} of tablet {DeviceId} names blob {Sha256}, but the store holds other content under its key")]
    private static partial void LogBlobMismatch(ILogger logger, Guid deviceId, Guid commandId, string sha256);

    [LoggerMessage(EventId = 7203, Level = LogLevel.Warning, Message = "Device {DeviceId} sent a command of type {Type}, which no module handles; kept unhandled")]
    private static partial void LogTypeUnknown(ILogger logger, Guid deviceId, string type);

    [LoggerMessage(EventId = 7204, Level = LogLevel.Error, Message = "The handler of {Type} failed on command {CommandId} of device {DeviceId}; the tablet will send it again")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, Guid deviceId, string type, Guid commandId);
}
