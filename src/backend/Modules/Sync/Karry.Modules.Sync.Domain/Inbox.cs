using System.Globalization;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sync.Domain;

/// <summary>A command's ID, chosen by the tablet when it records the command (UUIDv7).</summary>
public readonly record struct CommandId(Guid Value) : IEntityId<CommandId>
{
    public static CommandId From(Guid value) => new(value);
}

public enum InboxStatus
{
    /// <summary>Stored in the device's sequence, waiting for its handler (Phase 2).</summary>
    Received,

    /// <summary>Sent by a revoked device: kept for review, never processed (ADR-0028 §3).</summary>
    Quarantined,
}

/// <summary>
/// What a tablet signed: <see cref="Body"/> is the RFC 8785 canonical JSON of the command without its signature (the
/// exact bytes the signature covers, kept so the command can be verified again at any time).
/// </summary>
public sealed record SignedCommand(CommandId Id, long Sequence, string Type, DateTimeOffset DeviceTime, string Body, string Signature);

/// <summary>
/// One command a tablet uploaded (ADR-0028 §6), in schema <c>sync</c>. Immutable once stored: Phase 2 handlers add
/// their outcome next to it, the command itself never changes.
/// </summary>
public sealed class InboxCommand : StoredCommand
{
    private InboxCommand(CommandSource from, SignedCommand command, DateTimeOffset receivedAt)
        : base(from, command, receivedAt)
    {
    }

    // EF Core
    private InboxCommand()
    {
    }

    public InboxStatus Status { get; private set; }

    public static InboxCommand Receive(TenantId tenant, Guid deviceId, SignedCommand command, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new InboxCommand(new CommandSource(tenant, deviceId), command, at) { Status = InboxStatus.Received };
    }

    public static InboxCommand Quarantine(TenantId tenant, Guid deviceId, SignedCommand command, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new InboxCommand(new CommandSource(tenant, deviceId), command, at) { Status = InboxStatus.Quarantined };
    }
}

/// <summary>Who sent a command: the company and the tablet.</summary>
public readonly record struct CommandSource(TenantId Tenant, Guid DeviceId);

/// <summary>
/// A device's inbox before an upload: its last received sequence number, the command IDs already stored, and the commands
/// already waiting for an earlier number.
/// </summary>
public sealed record DeviceInbox(long LastSequence, IReadOnlySet<CommandId> Stored, IReadOnlyCollection<UploadCandidate> Waiting);

/// <summary>What a handler made of a stored command: the outcome, the record it created or changed, its flags.</summary>
public sealed record CommandOutcome(UploadOutcome Outcome, Guid? RecordId, IReadOnlyList<string> Flags)
{
    /// <summary>Why a kept command was rejected for good (<see cref="ProcessedCommand.Rejected"/> only).</summary>
    public string? Code { get; internal init; }
}

/// <summary>An evidence blob as a command names it: its SHA-256 (lowercase hex), its size and its content type.</summary>
public sealed record EvidenceContent(string Sha256, long Size, string ContentType);

/// <summary>
/// A command as the tablet signed it, stored as it came (the inbox, an unhandled type, one waiting for an earlier
/// number): who sent it, its fields and signature, and when it came. Not an entity of its own: each kind has its table.
/// </summary>
public abstract class StoredCommand : ITenantOwned
{
    protected StoredCommand(CommandSource from, SignedCommand command, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(command);
        TenantId = from.Tenant;
        DeviceId = from.DeviceId;
        Id = command.Id;
        Sequence = command.Sequence;
        Type = command.Type;
        DeviceTime = command.DeviceTime;
        Body = command.Body;
        Signature = command.Signature;
        ReceivedAt = receivedAt;
    }

    // EF Core
    protected StoredCommand()
    {
    }

    public CommandId Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary>The device's own counter: 1, 2, 3… without gaps among received commands.</summary>
    public long Sequence { get; private set; }

    public string Type { get; private set; } = null!;

    /// <summary>When the tablet recorded the command, by its own (corrected) clock.</summary>
    public DateTimeOffset DeviceTime { get; private set; }

    public string Body { get; private set; } = null!;

    /// <summary>ES256 over <see cref="Body"/>, IEEE P1363, base64url.</summary>
    public string Signature { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }
}

/// <summary>The rules of an upload (ADR-0028 §6): command shape, duplicates and the gap-free sequence of a device.</summary>
public static partial class InboxRules
{
    public const int MaxCommands = 100;

    /// <summary>The largest canonical command, in UTF-8 bytes.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public const int TypeMaxLength = 100;

    public const string SignatureInvalid = "sync.signature_invalid";

    /// <summary>
    /// A command whose sequence is past the next expected one, before P2.1 slice 2. Gaps are now held as waiting; the code
    /// stays reserved so an old answer is never reused with another meaning.
    /// </summary>
    public const string SequenceGap = "sync.sequence_gap";

    /// <summary>A new command with a sequence number another command already holds.</summary>
    public const string SequenceReused = "sync.sequence_reused";

    /// <summary>No handler for the command's type (an app newer than the server): kept, and handled when sent again after an update.</summary>
    public const string TypeUnknown = "sync.type_unknown";

    /// <summary>More than <see cref="MaxWaiting"/> commands would wait for an earlier number: send the missing ones first (threat T-12).</summary>
    public const string TooFarAhead = "sync.too_far_ahead";

    /// <summary>The most commands of one device waiting for an earlier number.</summary>
    public const int MaxWaiting = 500;

    /// <summary>The most missing numbers listed in one answer; the tablet asks again after sending them.</summary>
    public const int MaxMissingListed = 100;

    /// <summary>The handler failed; nothing of the command was kept, and sending it again is safe.</summary>
    public const string HandlerFailed = "sync.handler_failed";

    /// <summary>A versioned dotted name, e.g. <c>production.trip_recorded.v1</c>.</summary>
    public static bool IsCommandType(string? type) => type is not null && type.Length <= TypeMaxLength && CommandTypePattern().IsMatch(type);

    /// <summary>A UUIDv7 in its lowercase text form, the only form a tablet sends (so the signed text is unambiguous).</summary>
    public static bool TryParseCommandId(string? text, out CommandId id)
    {
        id = default;
        if (text is null || !LowercaseUuidPattern().IsMatch(text))
        {
            return false;
        }

        if (!Guid.TryParseExact(text, "D", out var value) || value.Version != 7)
        {
            return false;
        }

        id = new CommandId(value);
        return true;
    }

    /// <summary>An ISO 8601 date and time with an explicit offset (<c>Z</c> from <c>toISOString()</c>).</summary>
    public static bool TryParseDeviceTime(string? text, out DateTimeOffset at)
    {
        at = default;
        return text is not null && DeviceTimePattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    /// <summary>
    /// Decides each command in batch order (ADR-0031 §2, §4), given the device's inbox: its last received sequence, the
    /// IDs already stored and the commands already waiting for an earlier number. A known ID is a duplicate (or still waiting); else
    /// a valid signature is required. The next number goes to <paramref name="handle"/>; a number further on is held
    /// as waiting (at most <see cref="MaxWaiting"/> per device), and handled as soon as the numbers before it are in,
    /// in the same request. Only a stored command advances the sequence.
    /// </summary>
    public static async Task<UploadPlan> DecideAsync(DeviceInbox inbox, IEnumerable<UploadCandidate> commands, Func<UploadCandidate, Task<UploadDecision>> handle)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        ArgumentNullException.ThrowIfNull(inbox.Stored);
        ArgumentNullException.ThrowIfNull(inbox.Waiting);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(handle);
        var decider = new UploadDecider(inbox.LastSequence, inbox.Stored, inbox.Waiting, handle);
        var index = -1;
        foreach (var listed in commands)
        {
            await decider.DecideAsync(listed with { Index = ++index }).ConfigureAwait(false);
        }

        return decider.Plan();
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+\\.v[1-9][0-9]*$")]
    private static partial Regex CommandTypePattern();

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex LowercaseUuidPattern();

    [GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(\\.\\d{1,7})?(Z|[+-]\\d{2}:\\d{2})$")]
    private static partial Regex DeviceTimePattern();
}

/// <summary>
/// What the handler made of a stored command (ADR-0031 §2), written in the same transaction as the handler's rows.
/// Append-only: a later review changes the record, not this row.
/// </summary>
public sealed class ProcessedCommand : ITenantOwned
{
    public ProcessedCommand(CommandSource from, CommandId commandId, CommandOutcome outcome, DateTimeOffset handledAt)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(outcome.Flags);
        if (!Processed(outcome.Outcome, outcome.Code))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome.Outcome, "Only a stored command is processed.");
        }

        TenantId = from.Tenant;
        DeviceId = from.DeviceId;
        CommandId = commandId;
        Outcome = outcome.Outcome;
        RecordId = outcome.RecordId;
        Flags = [.. outcome.Flags];
        HandledAt = handledAt;
        Code = outcome.Code;
    }

    /// <summary>A stored command: accepted, a conflict, or rejected by its handler with a code.</summary>
    private static bool Processed(UploadOutcome outcome, string? code)
    {
        if (outcome is UploadOutcome.Accepted or UploadOutcome.Conflict)
        {
            return true;
        }

        return outcome == UploadOutcome.Rejected && code is not null;
    }

    // EF Core
    private ProcessedCommand()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public CommandId CommandId { get; private set; }

    public UploadOutcome Outcome { get; private set; }

    /// <summary>The record the command created or changed, when there is one.</summary>
    public Guid? RecordId { get; private set; }

    /// <summary>Why a kept command was rejected for good; null for an accepted or flagged one.</summary>
    public string? Code { get; private set; }

    /// <summary>A command rejected for good, kept with its code so the device's sequence goes on (ADR-0031 §3).</summary>
    public static ProcessedCommand Rejected(CommandSource from, CommandId commandId, string code, DateTimeOffset handledAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(from, commandId, new CommandOutcome(UploadOutcome.Rejected, null, []) { Code = code }, handledAt);
    }

    public List<string> Flags { get; private set; } = [];

    public DateTimeOffset HandledAt { get; private set; }
}

/// <summary>
/// A command whose type the server has no handler for (ADR-0031 §5: a newer app talking to an older server). Kept as
/// the tablet signed it, outside the device's sequence, so nothing is lost; the tablet sends it again after the
/// update, and then it is handled. Append-only.
/// </summary>
public sealed class UnhandledCommand : StoredCommand
{
    public UnhandledCommand(CommandSource from, SignedCommand command, string reason, DateTimeOffset receivedAt)
        : base(from, command, receivedAt)
    {
        Reason = reason;
    }

    // EF Core
    private UnhandledCommand()
    {
    }

    /// <summary>Why it was not handled, e.g. <see cref="InboxRules.TypeUnknown"/>.</summary>
    public string Reason { get; private set; } = null!;
}

/// <summary>
/// A command that came before an earlier number of its device (ADR-0031 §4): kept as the tablet signed it, outside the
/// sequence, and handled as soon as the numbers before it are in. A row whose command is in the inbox has been handled.
/// Append-only.
/// </summary>
public sealed class WaitingCommand : StoredCommand
{
    public WaitingCommand(CommandSource from, SignedCommand command, DateTimeOffset receivedAt, int clockOffsetMs)
        : base(from, command, receivedAt)
    {
        ClockOffsetMs = clockOffsetMs;
    }

    // EF Core
    private WaitingCommand()
    {
    }

    /// <summary>The tablet's clock offset measured when the command came (ADR-0031 §6): its handler, later, gets this one.</summary>
    public int ClockOffsetMs { get; private set; }

    public SignedCommand Command => new(Id, Sequence, Type, DeviceTime, Body, Signature);
}

/// <summary>
/// A tablet's clock against the server's (ADR-0031 §6), measured at each upload from the time the tablet signed the
/// request: positive when the tablet runs ahead. The last measurement is kept; it is not evidence, so it is updated.
/// </summary>
public sealed class DeviceClock : ITenantOwned
{
    public DeviceClock(TenantId tenantId, Guid deviceId, int offsetMs, DateTimeOffset measuredAt)
    {
        TenantId = tenantId;
        DeviceId = deviceId;
        Measure(offsetMs, measuredAt);
    }

    // EF Core
    private DeviceClock()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public int OffsetMs { get; private set; }

    public DateTimeOffset MeasuredAt { get; private set; }

    public void Measure(int offsetMs, DateTimeOffset measuredAt)
    {
        OffsetMs = offsetMs;
        MeasuredAt = measuredAt;
    }

    /// <summary>The offset of a request signed at <paramref name="signedAt"/> and received at <paramref name="receivedAt"/>, in milliseconds.</summary>
    public static int OffsetOf(DateTimeOffset signedAt, DateTimeOffset receivedAt) =>
        (int)Math.Clamp(Math.Round((signedAt - receivedAt).TotalMilliseconds), int.MinValue, int.MaxValue);
}

/// <summary>
/// An evidence blob a stored command references (ADR-0032): the registry of which command uses which content, kept with
/// the command. The blob itself is in the evidence bucket, under the key its tenant, device and hash make. Append-only.
/// </summary>
public sealed class CommandEvidence : ITenantOwned
{
    public CommandEvidence(CommandSource from, CommandId commandId, EvidenceContent content, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Sha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.ContentType);
        TenantId = from.Tenant;
        DeviceId = from.DeviceId;
        CommandId = commandId;
        Sha256 = content.Sha256;
        Size = content.Size;
        ContentType = content.ContentType;
        RecordedAt = recordedAt;
    }

    // EF Core
    private CommandEvidence()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public CommandId CommandId { get; private set; }

    /// <summary>The lowercase hex SHA-256 of the exact bytes (the last part of the key).</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public long Size { get; private set; }

    public string ContentType { get; private set; } = string.Empty;

    public DateTimeOffset RecordedAt { get; private set; }
}
