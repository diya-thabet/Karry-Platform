using System.Security.Cryptography;
using System.Text;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Domain;

public readonly record struct DeviceId(Guid Value) : IEntityId<DeviceId>
{
    public static DeviceId From(Guid value) => new(value);
}

public readonly record struct DeviceEnrollmentId(Guid Value) : IEntityId<DeviceEnrollmentId>
{
    public static DeviceEnrollmentId From(Guid value) => new(value);
}

public enum DeviceStatus
{
    Active = 1,
    Revoked = 2,
}

/// <summary>An enrollment code was created for a site (US-P1-OFF-02 AC1). The code itself is never recorded.</summary>
[EventType("identity.device_enrollment_created.v1")]
[AuditSubject("device_enrollment", nameof(EnrollmentId))]
public sealed record DeviceEnrollmentCreated(Guid EnrollmentId, Guid SiteId, DateTimeOffset ExpiresAt, string? Actor) : DomainEvent
{
    /// <summary>What the device will be (<see cref="DeviceRoles"/>); events written before roles existed read as <c>field</c>.</summary>
    public string Role { get; init; } = DeviceRoles.Field;
}

/// <summary>Where an enrolled device will work and what for (ADR-0045 §1).</summary>
public sealed record EnrollmentTarget(Guid SiteId, string Role);

/// <summary>A tablet enrolled with a code: bound to the tenant and the code's site.</summary>
[EventType("identity.device_enrolled.v1")]
[AuditSubject("device", nameof(DeviceId))]
public sealed record DeviceEnrolled(Guid DeviceId, Guid SiteId, Guid EnrollmentId, string Name, string? Model, string? Platform, string? AppVersion) : DomainEvent
{
    public string Role { get; init; } = DeviceRoles.Field;
}

/// <summary>A tablet was revoked (US-P1-OFF-02 AC2): it can no longer call the API; what it uploads later is quarantined.</summary>
[EventType("identity.device_revoked.v1")]
[AuditSubject("device", nameof(DeviceId))]
public sealed record DeviceRevoked(Guid DeviceId, string? Actor) : DomainEvent;

/// <summary>
/// The code a tablet types or scans to enrol (ADR-0028 §2): 80 random bits as 16 Crockford base-32 characters,
/// shown as <c>XXXX-XXXX-XXXX-XXXX</c>. Typing is forgiving: case, dashes and spaces are ignored and the letters
/// people confuse with digits (O, I, L) read as those digits. Only the SHA-256 of the normalized code is stored.
/// </summary>
public static class EnrollmentCode
{
    public const int Length = 16;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string New()
    {
        Span<byte> random = stackalloc byte[10];
        RandomNumberGenerator.Fill(random);
        var bits = new System.Numerics.BigInteger(random, isUnsigned: true, isBigEndian: true);
        var code = new StringBuilder(Length + 3);
        for (var i = Length - 1; i >= 0; i--)
        {
            code.Append(Alphabet[(int)((bits >> (5 * i)) & 31)]);
            if (i is 12 or 8 or 4)
            {
                code.Append('-');
            }
        }

        return code.ToString();
    }

    /// <summary>The code as compared (16 characters of the alphabet), or null when what was typed cannot be one.</summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null)
        {
            return null;
        }

        var code = new StringBuilder(Length);
        foreach (var read in typed.ToUpperInvariant().Select(AsTyped).Where(c => c != Separator))
        {
            if (!Fits(code, read))
            {
                return null;
            }

            code.Append(read);
        }

        return code.Length == Length ? code.ToString() : null;
    }

    private const char Separator = '\0';

    /// <summary>A typed character as the code reads it: O is 0, I and L are 1, hyphens and spaces separate.</summary>
    private static char AsTyped(char c) => c switch
    {
        'O' => '0',
        'I' or 'L' => '1',
        '-' or ' ' => Separator,
        _ => c,
    };

    /// <summary>A character of the alphabet, while the code is not full.</summary>
    private static bool Fits(StringBuilder code, char read) => Alphabet.Contains(read, StringComparison.Ordinal) && code.Length < Length;

    public static string Hash(string normalized) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(normalized)));
}

/// <summary>A code to enrol one tablet on one site: valid 15 minutes, single use (US-P1-OFF-02 AC1, TC-P1-OFF-002).</summary>
public sealed class DeviceEnrollment : AggregateRoot<DeviceEnrollmentId>, ITenantOwned
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public static readonly Error Expired = Error.BusinessRule("devices.enrollment_expired", "This enrollment code has expired or was already used. Create a new one.");

    private DeviceEnrollment(DeviceEnrollmentId id)
        : base(id)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>What the device enrolled with this code will be (<see cref="DeviceRoles"/>).</summary>
    public string Role { get; private set; } = DeviceRoles.Field;

    public string CodeHash { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public string? CreatedBy { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public DeviceId? DeviceId { get; private set; }

    public static readonly Error RoleInvalid = Error.Validation("devices.role_invalid", "A device is a field tablet (field), a weighbridge desk (weighbridge) or a store tablet (store).");

    public static Result<(DeviceEnrollment Enrollment, string Code)> Create(TimeProvider clock, TenantId tenant, EnrollmentTarget target, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(target);
        if (!DeviceRoles.All.Contains(target.Role))
        {
            return RoleInvalid;
        }

        var siteId = target.SiteId;
        var code = EnrollmentCode.New();
        var now = clock.GetUtcNow();
        var enrollment = new DeviceEnrollment(EntityId.New<DeviceEnrollmentId>(clock))
        {
            TenantId = tenant,
            SiteId = siteId,
            CodeHash = EnrollmentCode.Hash(EnrollmentCode.Normalize(code)!),
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
            CreatedBy = actor,
            Role = target.Role,
        };
        enrollment.Raise(new DeviceEnrollmentCreated(enrollment.Id.Value, siteId, enrollment.ExpiresAt, actor) { OccurredAt = enrollment.CreatedAt, Role = target.Role });
        return (enrollment, code);
    }

    /// <summary>Uses the code for <paramref name="device"/>; refused once used or after 15 minutes.</summary>
    public Result<DeviceEnrollment> Use(TimeProvider clock, DeviceId device)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        if (UsedAt is not null || now >= ExpiresAt)
        {
            return Expired;
        }

        UsedAt = now;
        DeviceId = device;
        return this;
    }
}

/// <summary>
/// The key a tablet presents to enrol: the P-256 point (x, y) and its proof of possession, a signature over
/// <c>karry-enroll:&lt;code as typed&gt;</c> (<paramref name="TypedCode"/>).
/// </summary>
public sealed record TabletKey(string TypedCode, byte[] X, byte[] Y, byte[] Proof);

/// <summary>What a tablet says about itself at enrollment: the name it is given, and its model, platform and app version.</summary>
public sealed record TabletDetails(string? Name, string? Model, string? Platform, string? AppVersion);

/// <summary>
/// An enrolled tablet (US-P1-OFF-02, ADR-0028): bound to a tenant and a site, identified by the public half of a key
/// it cannot export. <see cref="PinKey"/> is the per-tablet key of the offline PIN verifiers (ADR-0028 §4).
/// </summary>
public sealed class Device : AggregateRoot<DeviceId>, ITenantOwned
{
    public const int NameMaxLength = 60;

    public const int DetailMaxLength = 80;

    public const int AppVersionMaxLength = 30;

    /// <summary>"Last seen" is written at most this often (not on every request).</summary>
    public static readonly TimeSpan SeenGranularity = TimeSpan.FromMinutes(1);

    private Device(DeviceId id)
        : base(id)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>What the device is for (<see cref="DeviceRoles"/>), from its enrollment code; never changed (enrol again).</summary>
    public string Role { get; private set; } = DeviceRoles.Field;

    public string Name { get; private set; } = null!;

    public string? Model { get; private set; }

    public string? Platform { get; private set; }

    public string? AppVersion { get; private set; }

    public byte[] PublicKeyX { get; private set; } = null!;

    public byte[] PublicKeyY { get; private set; } = null!;

    public byte[] PinKey { get; private set; } = null!;

    public DeviceStatus Status { get; private set; }

    public DateTimeOffset EnrolledAt { get; private set; }

    public DateTimeOffset? LastSeenAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public string? RevokedBy { get; private set; }

    /// <summary>
    /// Enrols a tablet with a valid code: the public key must be a P-256 point and its proof the signature (IEEE P1363)
    /// over <c>karry-enroll:&lt;code as typed&gt;</c>, so the caller holds the private key.
    /// </summary>
    public static Result<Device> Enrol(TimeProvider clock, DeviceEnrollment enrollment, TabletKey key, TabletDetails details)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(enrollment);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(details);
        if (!ProvesKey(key.X, key.Y, key.Proof, $"karry-enroll:{key.TypedCode}"))
        {
            return Error.Validation("devices.key_invalid", "The tablet's key or its proof is not valid.");
        }

        var cleanName = details.Name?.Trim();
        if (string.IsNullOrEmpty(cleanName) || cleanName.Length > NameMaxLength)
        {
            return Error.Validation("devices.name_invalid", $"Give the tablet a name of at most {NameMaxLength} characters.");
        }

        var device = new Device(EntityId.New<DeviceId>(clock))
        {
            TenantId = enrollment.TenantId,
            SiteId = enrollment.SiteId,
            Role = enrollment.Role,
            Name = cleanName,
            Model = Clip(details.Model, DetailMaxLength),
            Platform = Clip(details.Platform, DetailMaxLength),
            AppVersion = Clip(details.AppVersion, AppVersionMaxLength),
            PublicKeyX = key.X,
            PublicKeyY = key.Y,
            PinKey = RandomNumberGenerator.GetBytes(32),
            EnrolledAt = clock.GetUtcNow(),
            Status = DeviceStatus.Active,
        };
        var used = enrollment.Use(clock, device.Id);
        if (!used.IsSuccess)
        {
            return used.Error;
        }

        device.LastSeenAt = device.EnrolledAt;
        device.Raise(new DeviceEnrolled(device.Id.Value, device.SiteId, enrollment.Id.Value, device.Name, device.Model, device.Platform, device.AppVersion)
        {
            OccurredAt = device.EnrolledAt,
            Role = device.Role,
        });
        return device;
    }

    public Result<Device> Revoke(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == DeviceStatus.Revoked)
        {
            return Error.Conflict("devices.already_revoked", "This tablet is already revoked.");
        }

        Status = DeviceStatus.Revoked;
        RevokedAt = clock.GetUtcNow();
        RevokedBy = actor;
        Raise(new DeviceRevoked(Id.Value, actor) { OccurredAt = RevokedAt.Value });
        return this;
    }

    /// <summary>Records that the tablet called the API; false when the last record is recent enough to skip the write.</summary>
    public bool Seen(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        if (LastSeenAt is { } last && now - last < SeenGranularity)
        {
            return false;
        }

        LastSeenAt = now;
        return true;
    }

    /// <summary>Two 32-byte coordinates (P-256).</summary>
    private static bool IsPoint(byte[] x, byte[] y) => x is { Length: 32 } && y is { Length: 32 };

    private static bool ProvesKey(byte[] x, byte[] y, byte[] proof, string text)
    {
        if (!IsPoint(x, y) || proof is not { Length: 64 })
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } });
            return key.VerifyData(Encoding.UTF8.GetBytes(text), proof, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception exception) when (exception is CryptographicException or NotSupportedException)
        {
            // Not a point of the curve: OpenSSL (Linux) throws CryptographicException, Windows CNG
            // PlatformNotSupportedException ("the curve or its parameters are not valid").
            return false;
        }
    }

    private static string? Clip(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Trim()[..Math.Min(text.Trim().Length, max)];
}
