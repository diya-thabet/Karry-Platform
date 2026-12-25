using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Billing.Domain;

public readonly record struct SubscriptionId(Guid Value) : IEntityId<SubscriptionId>
{
    public static SubscriptionId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Business model §2.5. What each state allows is enforced in the API (US-P1-BIL-05, ADR-0023).</summary>
public enum SubscriptionStatus
{
    Trial = 1,
    Active = 2,
    PastDue = 3,
    Restricted = 4,
    Suspended = 5,
    Cancelled = 6,
    Expired = 7,
    Deleted = 8,
}

/// <summary>
/// What a tenant buys on top of a plan version: sites (1 by default), extra assets, add-ons, extra features and limit
/// overrides (a limit set here replaces the plan's).
/// </summary>
public sealed record SubscriptionOptions
{
    public int Sites { get; init; } = 1;

    public int ExtraAssets { get; init; }

    public IReadOnlyDictionary<string, int>? AddOns { get; init; }

    public IEnumerable<string>? ExtraFeatures { get; init; }

    public IReadOnlyDictionary<string, int>? LimitOverrides { get; init; }
}

/// <summary>
/// What the tenant bought: a plan version, the period, the quantities, add-ons and what sales granted on top
/// (<c>ExtraFeatures</c>, <c>LimitOverrides</c>: a limit set here replaces the plan's). Written to the ledger as is.
/// </summary>
public sealed record SubscriptionTerms
{
    public const int MaxSites = 10_000;

    // The order of the properties is the order of the stored JSON (SubscriptionTermsJsonTests).
    public required Guid PlanId { get; init; }

    public required string PlanCode { get; init; }

    public required int PlanVersion { get; init; }

    public required BillingPeriod Period { get; init; }

    public required int Sites { get; init; }

    public required int ExtraAssets { get; init; }

    public required IReadOnlyDictionary<string, int> AddOns { get; init; }

    public required IReadOnlyList<string> ExtraFeatures { get; init; }

    public required IReadOnlyDictionary<string, int> LimitOverrides { get; init; }

    /// <summary>The terms of <paramref name="plan"/> for <paramref name="period"/>, with what the tenant bought on top (default: one site, nothing more).</summary>
    public static SubscriptionTerms Of(Plan plan, BillingPeriod period, SubscriptionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var bought = options ?? new SubscriptionOptions();
        return new SubscriptionTerms
        {
            PlanId = plan.Id.Value,
            PlanCode = plan.Code,
            PlanVersion = plan.Version,
            Period = period,
            Sites = bought.Sites,
            ExtraAssets = bought.ExtraAssets,
            AddOns = Sorted(bought.AddOns),
            ExtraFeatures = [.. (bought.ExtraFeatures ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            LimitOverrides = Sorted(bought.LimitOverrides),
        };
    }

    /// <summary>The shape rules; plan, add-on, feature and limit codes must be known.</summary>
    public Error? Validate()
    {
        if (!Enum.IsDefined(Period))
        {
            return Error.Validation("billing.period_invalid", "The billing period is monthly or annual.");
        }

        if (!QuantitiesFit())
        {
            return Error.Validation("billing.quantity_invalid", $"A subscription has 1–{MaxSites} sites and zero or more extra assets.");
        }

        return CodesProblem();
    }

    /// <summary>1 to <see cref="MaxSites"/> sites, and zero or more extra assets.</summary>
    private bool QuantitiesFit()
    {
        if (Sites is < 1 or > MaxSites)
        {
            return false;
        }

        return ExtraAssets >= 0;
    }

    /// <summary>The first unknown add-on (or a quantity below 1), feature, or limit (or a value below zero).</summary>
    private Error? CodesProblem()
    {
        if (AddOns.FirstOrDefault(a => !IsAddOn(a)) is { Key: not null } addOn)
        {
            return Error.Validation("billing.add_on_invalid", $"Unknown add-on '{addOn.Key}' or a quantity below 1.");
        }

        if (ExtraFeatures.FirstOrDefault(f => !Features.IsKnown(f)) is { } feature)
        {
            return Error.Validation("billing.feature_unknown", $"Unknown feature '{feature}'.");
        }

        return LimitOverrides.FirstOrDefault(l => !IsLimit(l)) is { Key: not null } limit
            ? Error.Validation("billing.limit_unknown", $"Unknown limit '{limit.Key}' or a value below zero.")
            : null;
    }

    private static bool IsAddOn(KeyValuePair<string, int> addOn) => SharedKernel.Entitlements.AddOns.IsKnown(addOn.Key) && addOn.Value >= 1;

    private static bool IsLimit(KeyValuePair<string, int> limit) => Limits.IsKnown(limit.Key) && limit.Value >= 0;

    private static Dictionary<string, int> Sorted(IReadOnlyDictionary<string, int>? values) =>
        (values ?? new Dictionary<string, int>()).OrderBy(v => v.Key, StringComparer.Ordinal).ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
}

[EventType("billing.subscription_started.v1")]
[AuditSubject("subscription", nameof(SubscriptionId))]
public sealed record SubscriptionStarted(Guid SubscriptionId, SubscriptionTerms Terms, string Status, DateTimeOffset? TrialEndsAt, string? Actor) : DomainEvent;

/// <summary><c>Reason</c>: <c>operator</c>, <c>payment_recorded</c>, or the time rule that moved it (e.g. <c>unpaid_14_days</c>).</summary>
[EventType("billing.subscription_status_changed.v1")]
[AuditSubject("subscription", nameof(SubscriptionId))]
public sealed record SubscriptionStatusChanged(Guid SubscriptionId, string From, string To, string Reason, string? Actor) : DomainEvent;

[EventType("billing.subscription_terms_changed.v1")]
[AuditSubject("subscription", nameof(SubscriptionId))]
public sealed record SubscriptionTermsChanged(Guid SubscriptionId, SubscriptionTerms Before, SubscriptionTerms After, string? Actor) : DomainEvent;

/// <summary>
/// The one subscription of a tenant (US-P1-BIL-02, ADR-0023) and its <b>closed</b> state machine (business model
/// §2.5): only the transitions of <see cref="Allowed"/> exist; anything else is refused (TC-P1-BIL-006). Operators
/// move it (activate, missed payment, payment, cancel) until the billing provider of Phase 10 does; the time rules
/// are applied by <see cref="Advance"/>, which a job calls. Deleted is only a state here: data deletion is built
/// with tenant offboarding.
/// </summary>
public sealed class Subscription : AggregateRoot<SubscriptionId>, ITenantOwned
{
    public const int TrialDays = 30;
    public const int RestrictedAfterUnpaidDays = 14;
    public const int SuspendedAfterUnpaidDays = 30;
    public const int CancelledAfterUnpaidDays = 60;
    public const int ReactivationDays = 60;
    public const int DeletedAfterExpiredDays = 60;
    public const int DeletedAfterCancelledDays = 90;

    /// <summary>The transitions of business model §2.5, and only those.</summary>
    public static readonly IReadOnlySet<(SubscriptionStatus From, SubscriptionStatus To)> Allowed = new HashSet<(SubscriptionStatus, SubscriptionStatus)>
    {
        (SubscriptionStatus.Trial, SubscriptionStatus.Active),
        (SubscriptionStatus.Trial, SubscriptionStatus.Expired),
        (SubscriptionStatus.Expired, SubscriptionStatus.Active),
        (SubscriptionStatus.Expired, SubscriptionStatus.Deleted),
        (SubscriptionStatus.Active, SubscriptionStatus.PastDue),
        (SubscriptionStatus.Active, SubscriptionStatus.Cancelled),
        (SubscriptionStatus.PastDue, SubscriptionStatus.Active),
        (SubscriptionStatus.PastDue, SubscriptionStatus.Restricted),
        (SubscriptionStatus.Restricted, SubscriptionStatus.Active),
        (SubscriptionStatus.Restricted, SubscriptionStatus.Suspended),
        (SubscriptionStatus.Suspended, SubscriptionStatus.Active),
        (SubscriptionStatus.Suspended, SubscriptionStatus.Cancelled),
        (SubscriptionStatus.Cancelled, SubscriptionStatus.Deleted),
    };

    private Subscription(SubscriptionId id, TenantId tenantId, SubscriptionTerms terms, DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        Terms = terms;
        Status = SubscriptionStatus.Trial;
        StatusSince = createdAt;
        TrialEndsAt = createdAt.AddDays(TrialDays);
        CreatedAt = createdAt;
    }

    public TenantId TenantId { get; private set; }

    public SubscriptionTerms Terms { get; private set; }

    public SubscriptionStatus Status { get; private set; }

    public DateTimeOffset StatusSince { get; private set; }

    public DateTimeOffset? TrialEndsAt { get; private set; }

    /// <summary>When the first unpaid payment was recorded (PastDue and later); null once paid.</summary>
    public DateTimeOffset? UnpaidSince { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// The record version (PostgreSQL <c>xmin</c>): changes with every save. The operator's form sends it back as
    /// <c>If-Match</c>, and the hourly lifecycle run never overwrites a change saved after it loaded (H-C1).
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>A new tenant's subscription: a <see cref="TrialDays"/>-day trial on the given plan, one site, monthly.</summary>
    public static Subscription StartTrial(TimeProvider clock, TenantId tenant, Plan plan, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        var subscription = new Subscription(EntityId.New<SubscriptionId>(clock), tenant, SubscriptionTerms.Of(plan, BillingPeriod.Monthly), now);
        subscription.Raise(new SubscriptionStarted(subscription.Id.Value, subscription.Terms, Name(subscription.Status), subscription.TrialEndsAt, actor)
        {
            OccurredAt = now,
        });
        return subscription;
    }

    public static string Name(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.PastDue => "past_due",
        _ => status.ToString().ToLowerInvariant(),
    };

    /// <summary>The trial converts, or an expired trial comes back within <see cref="ReactivationDays"/> days (data kept).</summary>
    public Result<bool> Activate(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status is not (SubscriptionStatus.Trial or SubscriptionStatus.Expired))
        {
            // PastDue → Active exists, but through a payment, not by activating.
            return Invalid(Status, SubscriptionStatus.Active);
        }

        if (Status == SubscriptionStatus.Expired && clock.GetUtcNow() >= StatusSince.AddDays(ReactivationDays))
        {
            return Error.BusinessRule("billing.reactivation_window_passed", $"An expired trial can be reactivated within {ReactivationDays} days only.");
        }

        return MoveTo(new Move(SubscriptionStatus.Active, "operator", clock.GetUtcNow()), actor);
    }

    /// <summary>A payment failed or an invoice is overdue: Active → PastDue, and the unpaid days start counting.</summary>
    public Result<bool> RecordMissedPayment(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var moved = MoveTo(new Move(SubscriptionStatus.PastDue, "operator", clock.GetUtcNow()), actor);
        if (moved.IsSuccess)
        {
            UnpaidSince = clock.GetUtcNow();
        }

        return moved;
    }

    /// <summary>The tenant paid: back to Active from PastDue, Restricted or Suspended; nothing to do when Active or Trial.</summary>
    public Result<bool> RecordPayment(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status is SubscriptionStatus.Active or SubscriptionStatus.Trial)
        {
            return false;
        }

        if (Status is not (SubscriptionStatus.PastDue or SubscriptionStatus.Restricted or SubscriptionStatus.Suspended))
        {
            // Expired → Active exists, but by reactivating the trial, not by a payment.
            return Invalid(Status, SubscriptionStatus.Active);
        }

        var moved = MoveTo(new Move(SubscriptionStatus.Active, "payment_recorded", clock.GetUtcNow()), actor);
        if (moved.IsSuccess)
        {
            UnpaidSince = null;
        }

        return moved;
    }

    /// <summary>The customer cancels (Active), or an operator ends a suspended subscription.</summary>
    public Result<bool> Cancel(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return Status is SubscriptionStatus.Active or SubscriptionStatus.Suspended
            ? MoveTo(new Move(SubscriptionStatus.Cancelled, "operator", clock.GetUtcNow()), actor)
            : Invalid(Status, SubscriptionStatus.Cancelled);
    }

    /// <summary>
    /// Applies the time rules of §2.5 up to now (several at once when the job was down): trial end, unpaid days,
    /// and the retention periods before deletion. Returns whether anything changed.
    /// </summary>
    public bool Advance(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        var changed = false;
        while (Due(now) is { } next)
        {
            MoveTo(next, actor: null);
            changed = true;
        }

        return changed;
    }

    /// <summary>New terms (plan version, period, quantities, add-ons, overrides) while the subscription is in use.</summary>
    public Result<bool> ChangeTerms(TimeProvider clock, SubscriptionTerms terms, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(terms);
        if (terms.Validate() is { } invalid)
        {
            return invalid;
        }

        if (Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Expired or SubscriptionStatus.Deleted)
        {
            return Error.BusinessRule("billing.subscription_closed", "The terms of a cancelled, expired or deleted subscription cannot change.");
        }

        if (Equivalent(Terms, terms))
        {
            return false;
        }

        var before = Terms;
        Terms = terms;
        Raise(new SubscriptionTermsChanged(Id.Value, before, terms, actor) { OccurredAt = clock.GetUtcNow() });
        return true;
    }

    /// <summary>A change of status: to which one, why, and from when.</summary>
    private readonly record struct Move(SubscriptionStatus To, string Reason, DateTimeOffset At);

    /// <summary>What unpaid days lead to, from each status waiting for money.</summary>
    private static readonly Dictionary<SubscriptionStatus, (SubscriptionStatus To, int Days)> UnpaidMoves = new()
    {
        [SubscriptionStatus.PastDue] = (SubscriptionStatus.Restricted, RestrictedAfterUnpaidDays),
        [SubscriptionStatus.Restricted] = (SubscriptionStatus.Suspended, SuspendedAfterUnpaidDays),
        [SubscriptionStatus.Suspended] = (SubscriptionStatus.Cancelled, CancelledAfterUnpaidDays),
    };

    /// <summary>The time rule's next move, once its instant has come.</summary>
    private Move? Due(DateTimeOffset now) => Next() is { } due && now >= due.At ? due : null;

    /// <summary>The move the time rules make next from the current status, and when; none for a status they leave alone.</summary>
    private Move? Next() => Status switch
    {
        SubscriptionStatus.Trial when TrialEndsAt is { } end => new Move(SubscriptionStatus.Expired, "trial_ended", end),
        SubscriptionStatus.Expired => DeletedAfter("expired", DeletedAfterExpiredDays),
        SubscriptionStatus.Cancelled => DeletedAfter("cancelled", DeletedAfterCancelledDays),
        _ => UnpaidMoves.TryGetValue(Status, out var unpaid)
            ? new Move(unpaid.To, $"unpaid_{unpaid.Days}_days", (UnpaidSince ?? StatusSince).AddDays(unpaid.Days))
            : null,
    };

    private Move DeletedAfter(string status, int days) => new(SubscriptionStatus.Deleted, $"{status}_{days}_days", StatusSince.AddDays(days));

    private Result<bool> MoveTo(Move move, string? actor)
    {
        var to = move.To;
        if (!Allowed.Contains((Status, to)))
        {
            return Invalid(Status, to);
        }

        var from = Status;
        Status = to;
        StatusSince = move.At;
        if (to == SubscriptionStatus.Active)
        {
            TrialEndsAt = null;
        }

        Raise(new SubscriptionStatusChanged(Id.Value, Name(from), Name(to), move.Reason, actor) { OccurredAt = move.At });
        return true;
    }

    private static Error Invalid(SubscriptionStatus from, SubscriptionStatus to) =>
        Error.BusinessRule("billing.transition_invalid", $"A subscription cannot go from {Name(from)} to {Name(to)}.");

    private static bool Equivalent(SubscriptionTerms a, SubscriptionTerms b) =>
        a.PlanId == b.PlanId && a.Period == b.Period && a.Sites == b.Sites && a.ExtraAssets == b.ExtraAssets
        && a.AddOns.OrderBy(x => x.Key, StringComparer.Ordinal).SequenceEqual(b.AddOns.OrderBy(x => x.Key, StringComparer.Ordinal))
        && a.ExtraFeatures.SequenceEqual(b.ExtraFeatures, StringComparer.Ordinal)
        && a.LimitOverrides.OrderBy(x => x.Key, StringComparer.Ordinal).SequenceEqual(b.LimitOverrides.OrderBy(x => x.Key, StringComparer.Ordinal));
}
