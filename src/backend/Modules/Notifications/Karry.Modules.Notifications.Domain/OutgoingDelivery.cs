using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

/// <summary>Where a delivery stands: waiting (first try or a retry), sent, or given up.</summary>
public enum DeliveryStatus
{
    Pending = 0,
    Sent = 1,
    Failed = 2,

    /// <summary>The provider says it arrived.</summary>
    Delivered = 3,
}

/// <summary>
/// One thing to send to one person outside the app, and its attempts: a failure is tried again with backoff and never
/// blocks the in-app notice. It keeps the person (an Identity user), not the address or number, which is looked up at
/// each attempt (T-18).
/// </summary>
public abstract class OutgoingDelivery : ITenantOwned
{
    /// <summary>Waits before each retry: 1, 5, 15, 60, 240 minutes; after the sixth failed attempt it is given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(4)];

    public const int MaxAttempts = 6;

    public TenantId TenantId { get; protected set; }

    public Guid RecipientId { get; protected set; }

    /// <summary>Unique per company: the same thing is never queued twice.</summary>
    public string Key { get; protected set; } = null!;

    public string Text { get; protected set; } = null!;

    public DeliveryStatus Status { get; protected set; }

    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; protected set; }

    /// <summary>Why the last attempt failed, as a code (<c>smtp_failed</c>, <c>not_configured</c>, <c>no_address</c>), never a message.</summary>
    public string? LastError { get; protected set; }

    public DateTimeOffset CreatedAt { get; protected set; }

    public DateTimeOffset? SentAt { get; private set; }

    public void Sent(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Attempts++;
        Status = DeliveryStatus.Sent;
        SentAt = clock.GetUtcNow();
        LastError = null;
    }

    /// <summary>
    /// An attempt failed: tried again after the backoff, or given up after <see cref="MaxAttempts"/>; a person with
    /// nowhere to send to (<paramref name="final"/>) is given up at once.
    /// </summary>
    public void Failed(TimeProvider clock, string reason, bool final = false)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Attempts++;
        LastError = reason;
        if (final || Attempts >= MaxAttempts)
        {
            Status = DeliveryStatus.Failed;
            return;
        }

        NextAttemptAt = clock.GetUtcNow() + Backoff[Math.Min(Attempts - 1, Backoff.Count - 1)];
    }
}
