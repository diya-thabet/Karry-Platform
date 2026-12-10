namespace Karry.Modules.Fuel.Domain;

/// <summary>One refuel as the totals count it: the day on its site's clock, the machine and where it was filled.</summary>
public sealed record FuelUse
{
    public required DateOnly Day { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetType { get; init; }

    public required Guid SiteId { get; init; }

    public required decimal Litres { get; init; }

    /// <summary>What the machine worked since its previous refuel, when both readings are known.</summary>
    public decimal? Usage { get; init; }

    /// <summary><c>hours</c> or <c>km</c>: what <see cref="Usage"/> counts. The two are never added together.</summary>
    public string? MeterKind { get; init; }
}

/// <summary>The length of a total: a day, a week from Monday, or a calendar month.</summary>
public enum TotalPeriod
{
    Day,
    Week,
    Month,
}

/// <summary>What a total is of: a machine, a machine type or a site.</summary>
public enum TotalGroup
{
    Asset,
    Type,
    Site,
}

/// <summary>The fuel one machine, type or site took in one period.</summary>
public sealed record ConsumptionTotal
{
    /// <summary>The first day of the period.</summary>
    public required DateOnly From { get; init; }

    /// <summary>The machine's or site's ID, or the type's code.</summary>
    public required string Key { get; init; }

    public required decimal Litres { get; init; }

    public required int Refuels { get; init; }

    public required decimal Hours { get; init; }

    public required decimal Kilometres { get; init; }
}

/// <summary>Adds refuels up by period and group (US-P3-FUEL-06 AC2).</summary>
public static class ConsumptionTotals
{
    public static IReadOnlyList<ConsumptionTotal> Of(IEnumerable<FuelUse> uses, TotalPeriod period, TotalGroup group)
    {
        ArgumentNullException.ThrowIfNull(uses);
        return [.. uses
            .GroupBy(u => (From: StartOf(u.Day, period), Key: KeyOf(u, group)))
            .OrderBy(g => g.Key.From).ThenBy(g => g.Key.Key, StringComparer.Ordinal)
            .Select(g => new ConsumptionTotal
            {
                From = g.Key.From,
                Key = g.Key.Key,
                Litres = g.Sum(u => u.Litres),
                Refuels = g.Count(),
                Hours = g.Where(u => u.MeterKind == "hours").Sum(u => u.Usage ?? 0m),
                Kilometres = g.Where(u => u.MeterKind == "km").Sum(u => u.Usage ?? 0m),
            })];
    }

    private static DateOnly StartOf(DateOnly day, TotalPeriod period) => period switch
    {
        TotalPeriod.Week => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        TotalPeriod.Month => new DateOnly(day.Year, day.Month, 1),
        _ => day,
    };

    private static string KeyOf(FuelUse use, TotalGroup group) => group switch
    {
        TotalGroup.Type => use.AssetType,
        TotalGroup.Site => use.SiteId.ToString("D"),
        _ => use.AssetId.ToString("D"),
    };
}
