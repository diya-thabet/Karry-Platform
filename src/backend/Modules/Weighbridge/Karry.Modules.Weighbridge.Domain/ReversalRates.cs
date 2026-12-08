namespace Karry.Modules.Weighbridge.Domain;

/// <summary>A weighmaster's tickets at a site over a period, and how many of them have an effective reversal (US-P3-WB-02 AC3).</summary>
public sealed record WeighmasterReversals(Guid Weighmaster, int Tickets, int Reversed)
{
    /// <summary>The share of the tickets that were reversed; 0 without a ticket.</summary>
    public decimal Rate => Tickets == 0 ? 0m : (decimal)Reversed / Tickets;
}

/// <summary>RULE-WB-06: who reverses far more than the site's usual.</summary>
public static class ReversalRates
{
    /// <summary>The middle rate of the site's weighmasters (the mean of the two middle ones for an even count).</summary>
    public static decimal Median(IReadOnlyList<WeighmasterReversals> weighmasters)
    {
        ArgumentNullException.ThrowIfNull(weighmasters);
        var rates = weighmasters.Select(w => w.Rate).Order().ToList();
        return rates.Count == 0 ? 0m : (rates[(rates.Count - 1) / 2] + rates[rates.Count / 2]) / 2;
    }

    /// <summary>
    /// The weighmasters whose rate is above <paramref name="factor"/> times the site's median, with at least
    /// <paramref name="minReversals"/> reversals: one mistake of someone who weighs little says nothing.
    /// </summary>
    public static IEnumerable<WeighmasterReversals> Anomalies(IReadOnlyList<WeighmasterReversals> weighmasters, decimal factor, decimal minReversals)
    {
        var usual = Median(weighmasters) * factor;
        return weighmasters.Where(w => w.Reversed >= minReversals && w.Rate > usual);
    }
}
