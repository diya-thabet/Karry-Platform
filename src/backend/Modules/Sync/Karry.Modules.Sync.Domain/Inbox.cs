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
public sealed class InboxCommand : ITenantOwned
{
    private InboxCommand(TenantId tenantId, Guid deviceId, SignedCommand command, InboxStatus status, DateTimeOffset receivedAt)
    {
        Id = command.Id;
        TenantId = tenantId;
        DeviceId = deviceId;
        Sequence = command.Sequence;
        Type = command.Type;
        DeviceTime = command.DeviceTime;
        Body = command.Body;
        Signature = command.Signature;
        Status = status;
        ReceivedAt = receivedAt;
    }

    // EF Core
    private InboxCommand()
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

    public InboxStatus Status { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public static InboxCommand Receive(TenantId tenant, Guid deviceId, SignedCommand command, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new InboxCommand(tenant, deviceId, command, InboxStatus.Received, at);
    }

    public static InboxCommand Quarantine(TenantId tenant, Guid deviceId, SignedCommand command, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new InboxCommand(tenant, deviceId, command, InboxStatus.Quarantined, at);
    }
}
