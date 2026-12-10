namespace Karry.Modules.Integrity.Contracts;

/// <summary>What the dashboard counts over: the sites the caller sees (null: the whole company) and the period.</summary>
public sealed record DashboardScope
{
    public IReadOnlySet<Guid>? Sites { get; init; }

    public required DateTimeOffset Now { get; init; }

    /// <summary>The start of the period the dashboard looks back over.</summary>
    public required DateTimeOffset Since { get; init; }
}

/// <summary>One number of the integrity dashboard that is not a flag (US-P3-INT-01 AC1).</summary>
public sealed record DashboardCount(string Tile, int Count);

/// <summary>The dashboard numbers a module owns, counted in its own records (ADR-0048).</summary>
public interface IDashboardCounts
{
    Task<DashboardCount> CountAsync(DashboardScope scope, CancellationToken cancellationToken);
}

/// <summary>The tiles modules count.</summary>
public static class DashboardTiles
{
    public const string OverdueReviews = "overdue_reviews";
    public const string Reversals = "reversals";
    public const string UnsyncedDevices = "unsynced_devices";
}
