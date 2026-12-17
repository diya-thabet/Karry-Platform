using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>One part to be replaced in the period looked at.</summary>
public sealed record Replacing
{
    public required AssetSummary Machine { get; init; }

    public required Installation Part { get; init; }

    /// <summary>The day its replacement is scheduled, else the day its life runs out.</summary>
    public required DateOnly Date { get; init; }

    public required bool Scheduled { get; init; }

    public Guid? WorkOrder { get; init; }

    /// <summary>The last day to order it; null without a figure of days left.</summary>
    public DateOnly? OrderBy { get; init; }
}

/// <summary>The replacements of the period, soonest first, and how many parts have no date.</summary>
public sealed record Outlook(DateOnly Today, IReadOnlyList<Replacing> Replacements, int Undated);

/// <summary>What is asked: the machines of one type and on one site, or all the caller sees.</summary>
public sealed record OutlookQuery(string? AssetType, Guid? SiteId);

/// <summary>US-P4-ANA-02 AC1: the parts to be replaced in the next 90 days, those already planned included.</summary>
public sealed class ReplacementOutlook(FittedMachines machines, PartCandidates parts, OrderDates orders, PlanDay day)
{
    public async Task<Outlook> OfAsync(OutlookQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var today = day.Today;
        var found = new List<Replacing>();
        var undated = 0;
        foreach (var (machine, _) in (await machines.SeenAsync([], cancellationToken).ConfigureAwait(false)).Where(m => Asked(query, m.Machine, m.SiteId)))
        {
            foreach (var part in await parts.DatedAsync(machine.AssetId, cancellationToken).ConfigureAwait(false))
            {
                var days = part.Life.Limiting?.Days;
                if (DateOf(part, days, today) is not { } date)
                {
                    undated++;
                }
                else if (date.DayNumber - today.DayNumber <= StopProposals.HorizonDays)
                {
                    found.Add(new Replacing
                    {
                        Machine = machine,
                        Part = part.Part,
                        Date = date,
                        Scheduled = part.Planned,
                        WorkOrder = part.Replacing?.Id.Value,
                        OrderBy = await orders.OfAsync(part.Part, days, today, cancellationToken).ConfigureAwait(false),
                    });
                }
            }
        }

        return new Outlook(today, [.. found.OrderBy(r => r.Date).ThenBy(r => r.Machine.Code, StringComparer.Ordinal)], undated);
    }

    private static bool Asked(OutlookQuery query, AssetSummary machine, Guid? site) =>
        (string.IsNullOrWhiteSpace(query.AssetType) || machine.Type == query.AssetType) && (query.SiteId is null || site == query.SiteId);

    private static DateOnly? DateOf(DatedPart part, int? days, DateOnly today)
    {
        if (part is { Planned: true, Replacing.Plan.Start: var start })
        {
            return DateOnly.FromDateTime(start.UtcDateTime);
        }

        return days is { } left ? today.AddDays(Math.Min(left, StopProposals.HorizonDays + 1)) : null;
    }
}
