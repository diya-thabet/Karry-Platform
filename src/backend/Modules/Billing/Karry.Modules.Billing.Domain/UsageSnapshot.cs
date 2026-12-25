using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Billing.Domain;

/// <summary>A metric's count at an instant, and the limit that applied (null: unlimited).</summary>
public readonly record struct UsageCount(string Metric, long Value, long? Limit);

/// <summary>
/// One day's count of one metric for a tenant (US-P1-BIL-04 AC1), with the limit that applied: the history behind
/// "Plan &amp; usage" and the over-limit notice. Reporting only: limits are checked against the live count. Taken again the
/// same day, the value is replaced (the last run of the day wins).
/// </summary>
public sealed class UsageSnapshot : ITenantOwned
{
    private UsageSnapshot(TenantId tenantId, string metric, DateOnly day)
    {
        TenantId = tenantId;
        Metric = metric;
        Day = day;
    }

    public TenantId TenantId { get; private set; }

    public string Metric { get; private set; }

    /// <summary>The UTC day of the count.</summary>
    public DateOnly Day { get; private set; }

    public long Value { get; private set; }

    /// <summary>The tenant-wide limit on that day; null when unlimited.</summary>
    public long? Limit { get; private set; }

    public DateTimeOffset TakenAt { get; private set; }

    public string State => SoftLimit.State(Value, Limit);

    public static UsageSnapshot Take(TenantId tenant, DateTimeOffset at, UsageCount count)
    {
        if (!Metrics.IsKnown(count.Metric))
        {
            throw new ArgumentException($"Unknown metric '{count.Metric}'.", nameof(count));
        }

        var snapshot = new UsageSnapshot(tenant, count.Metric, DateOnly.FromDateTime(at.UtcDateTime));
        snapshot.Update(at, count.Value, count.Limit);
        return snapshot;
    }

    public void Update(DateTimeOffset at, long value, long? limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Value = value;
        Limit = limit;
        TakenAt = at;
    }
}
