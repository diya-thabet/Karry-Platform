namespace Karry.Modules.Maintenance.Domain;

/// <summary>A work order still waiting: where, and since when.</summary>
public sealed record WaitingWork(Guid SiteId, DateTimeOffset RequestedAt);

/// <summary>The work waiting by age: up to 7 days, 8 to 30 days, older.</summary>
public sealed record Backlog(int Week, int Month, int Older)
{
    public static Backlog Of(IEnumerable<DateTimeOffset> requested, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var ages = requested.Select(at => (now - at).TotalDays).ToList();
        return new(ages.Count(d => d <= 7), ages.Count(d => d is > 7 and <= 30), ages.Count(d => d > 30));
    }
}
