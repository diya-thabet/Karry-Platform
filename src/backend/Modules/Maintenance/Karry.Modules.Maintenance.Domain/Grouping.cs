namespace Karry.Modules.Maintenance.Domain;

/// <summary>Something on a machine that needs a stop: a plan task or a fitted part.</summary>
/// <param name="Key">What it is, to find it again.</param>
/// <param name="DueInDays">Days until it is due; negative when it is overdue.</param>
/// <param name="LifeDays">Its whole life in days (a task's interval, a part's rated life); null when not known.</param>
/// <param name="Minutes">How long the work takes; null when not known.</param>
public sealed record StopItem(Guid Key, int DueInDays, int? LifeDays, int? Minutes);

/// <summary>An item on a stop: how many days before its due date it would be done, and the share of its life given up.</summary>
public sealed record PlacedItem(StopItem Item, int DaysEarly, decimal? SacrificedPercent);

/// <summary>One stop of a machine that does several things.</summary>
public sealed record GroupedStop(int InDays, IReadOnlyList<PlacedItem> Items)
{
    /// <summary>The stops avoided against doing each item on its own.</summary>
    public int StopsSaved => Items.Count - 1;

    /// <summary>The work of the items whose duration is known.</summary>
    public int KnownMinutes => Items.Sum(i => i.Item.Minutes ?? 0);

    public int ItemsOfUnknownDuration => Items.Count(i => i.Item.Minutes is null);
}

/// <summary>
/// The fewest stops that do every item no later than it is due and no earlier than the tolerance before
/// (<c>grp-1</c>, docs/03-domain/maintenance-grouping.md).
/// </summary>
public static class Grouping
{
    public const string Version = "grp-1";

    public const int DefaultTolerance = 5;

    public const int MaxTolerance = 30;

    /// <summary>The stops of one machine, soonest first; a stop of a single item is one too.</summary>
    public static IReadOnlyList<GroupedStop> Of(IEnumerable<StopItem> items, int tolerance)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        var stops = new List<GroupedStop>();
        var placed = new List<PlacedItem>();
        var day = 0;
        foreach (var item in items.OrderBy(Today).ThenBy(i => i.Key))
        {
            if (placed.Count > 0 && Today(item) - day > tolerance)
            {
                stops.Add(new GroupedStop(day, placed));
                placed = [];
            }

            day = placed.Count == 0 ? Today(item) : day;
            placed.Add(Place(item, Today(item) - day));
        }

        if (placed.Count > 0)
        {
            stops.Add(new GroupedStop(day, placed));
        }

        return stops;
    }

    /// <summary>An overdue item is due today.</summary>
    private static int Today(StopItem item) => Math.Max(0, item.DueInDays);

    private static PlacedItem Place(StopItem item, int early) => new(
        item, early,
        item.LifeDays is { } life and > 0 ? Math.Round(Math.Min(100m, 100m * early / life), 1, MidpointRounding.AwayFromZero) : null);
}
