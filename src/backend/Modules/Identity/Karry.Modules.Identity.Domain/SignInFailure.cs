using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Domain;

/// <summary>Keycloak's event ID: the same failure imported twice is the same row.</summary>
public readonly record struct SignInFailureId(Guid Value) : IEntityId<SignInFailureId>
{
    public static SignInFailureId From(Guid value) => new(value);
}

/// <summary>A refused sign-in of a known user, for the tenant's audit ledger (US-P1-IAM-01 AC4). IDs and reason only.</summary>
[EventType("identity.sign_in_failed.v1")]
[AuditSubject("user", nameof(UserId))]
public sealed record SignInFailed(Guid UserId, string Reason, bool Locked) : DomainEvent;

/// <summary>A failure as Keycloak reports it: its event ID, its own error code, and the address it came from.</summary>
public sealed record ReportedFailure(Guid EventId, string? Error, string? IpAddress, DateTimeOffset OccurredAt);

/// <summary>
/// A failed or refused sign-in reported by Keycloak (wrong password, wrong second factor, account locked by the
/// brute-force protection). The client IP is kept here, not in the immutable ledger (personal data must stay erasable).
/// </summary>
public sealed class SignInFailure : AggregateRoot<SignInFailureId>, ITenantOwned
{
    public const int ReasonMaxLength = 40;

    /// <summary>Keycloak error codes Karry records as they are; anything else becomes <c>other</c>.</summary>
    public static readonly IReadOnlySet<string> KnownReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "invalid_user_credentials", "user_temporarily_disabled", "user_disabled", "invalid_authentication_session", "expired_code",
    };

    public const string LockedReason = "user_temporarily_disabled";

    private SignInFailure(SignInFailureId id)
        : base(id)
    {
    }

    public TenantId TenantId { get; private set; }

    public UserId UserId { get; private set; }

    public string Reason { get; private set; } = null!;

    public string? IpAddress { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public bool Locked => Reason == LockedReason;

    public static SignInFailure Record(UserAccount user, ReportedFailure reported)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(reported);
        var failure = new SignInFailure(new SignInFailureId(reported.EventId))
        {
            TenantId = user.TenantId,
            UserId = user.Id,
            Reason = reported.Error is not null && KnownReasons.Contains(reported.Error) ? reported.Error : "other",
            IpAddress = reported.IpAddress is { Length: > 0 and <= 45 } ? reported.IpAddress : null,
            OccurredAt = reported.OccurredAt,
        };
        failure.Raise(new SignInFailed(user.Id.Value, failure.Reason, failure.Locked) { EventId = reported.EventId, OccurredAt = reported.OccurredAt });
        return failure;
    }
}
