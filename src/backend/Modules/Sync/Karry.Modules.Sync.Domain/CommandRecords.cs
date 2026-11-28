using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sync.Domain;

/// <summary>
/// What the handler made of a stored command (ADR-0031 §2), written in the same transaction as the handler's rows.
/// Append-only: a later review changes the record, not this row.
/// </summary>
public sealed class ProcessedCommand : ITenantOwned
{
    public ProcessedCommand(TenantId tenantId, Guid deviceId, CommandId commandId, UploadOutcome outcome, Guid? recordId, IReadOnlyList<string> flags, DateTimeOffset handledAt)
        : this(tenantId, deviceId, commandId, outcome, recordId, flags, handledAt, null)
    {
    }

    private ProcessedCommand(TenantId tenantId, Guid deviceId, CommandId commandId, UploadOutcome outcome, Guid? recordId, IReadOnlyList<string> flags, DateTimeOffset handledAt, string? code)
    {
        ArgumentNullException.ThrowIfNull(flags);
        if (outcome is not (UploadOutcome.Accepted or UploadOutcome.Conflict) && !(outcome == UploadOutcome.Rejected && code is not null))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Only a stored command is processed.");
        }

        TenantId = tenantId;
        DeviceId = deviceId;
        CommandId = commandId;
        Outcome = outcome;
        RecordId = recordId;
        Flags = [.. flags];
        HandledAt = handledAt;
        Code = code;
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
    public static ProcessedCommand Rejected(TenantId tenantId, Guid deviceId, CommandId commandId, string code, DateTimeOffset handledAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(tenantId, deviceId, commandId, UploadOutcome.Rejected, null, [], handledAt, code);
    }

    public List<string> Flags { get; private set; } = [];

    public DateTimeOffset HandledAt { get; private set; }
}

/// <summary>
/// A command whose type the server has no handler for (ADR-0031 §5: a newer app talking to an older server). Kept as
/// the tablet signed it, outside the device's sequence, so nothing is lost; the tablet sends it again after the
/// update, and then it is handled. Append-only.
/// </summary>
public sealed class UnhandledCommand : ITenantOwned
{
    public UnhandledCommand(TenantId tenantId, Guid deviceId, SignedCommand command, string reason, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(command);
        TenantId = tenantId;
        DeviceId = deviceId;
        Id = command.Id;
        Sequence = command.Sequence;
        Type = command.Type;
        DeviceTime = command.DeviceTime;
        Body = command.Body;
        Signature = command.Signature;
        Reason = reason;
        ReceivedAt = receivedAt;
    }

    // EF Core
    private UnhandledCommand()
    {
    }

    public CommandId Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public long Sequence { get; private set; }

    public string Type { get; private set; } = null!;

    public DateTimeOffset DeviceTime { get; private set; }

    public string Body { get; private set; } = null!;

    public string Signature { get; private set; } = null!;

    /// <summary>Why it was not handled, e.g. <see cref="InboxRules.TypeUnknown"/>.</summary>
    public string Reason { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }
}

/// <summary>
/// A command that came before an earlier number of its device (ADR-0031 §4): kept as the tablet signed it, outside the
/// sequence, and handled as soon as the numbers before it are in. A row whose command is in the inbox has been handled.
/// Append-only.
/// </summary>
public sealed class WaitingCommand : ITenantOwned
{
    public WaitingCommand(TenantId tenantId, Guid deviceId, SignedCommand command, DateTimeOffset receivedAt, int clockOffsetMs)
    {
        ArgumentNullException.ThrowIfNull(command);
        ClockOffsetMs = clockOffsetMs;
        TenantId = tenantId;
        DeviceId = deviceId;
        Id = command.Id;
        Sequence = command.Sequence;
        Type = command.Type;
        DeviceTime = command.DeviceTime;
        Body = command.Body;
        Signature = command.Signature;
        ReceivedAt = receivedAt;
    }

    // EF Core
    private WaitingCommand()
    {
    }

    public CommandId Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public long Sequence { get; private set; }

    public string Type { get; private set; } = null!;

    public DateTimeOffset DeviceTime { get; private set; }

    public string Body { get; private set; } = null!;

    public string Signature { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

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
    public CommandEvidence(TenantId tenantId, Guid deviceId, CommandId commandId, string sha256, long size, string contentType, DateTimeOffset recordedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        TenantId = tenantId;
        DeviceId = deviceId;
        CommandId = commandId;
        Sha256 = sha256;
        Size = size;
        ContentType = contentType;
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
