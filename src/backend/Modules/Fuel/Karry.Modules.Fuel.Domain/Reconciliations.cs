namespace Karry.Modules.Fuel.Domain;

/// <summary>
/// One storage's litres over a period, each exact to 0.01 L as the records hold them (ADR-0046 §2): what it held at the
/// start, what came in, what went out (refuels and other uses) and what it held at the end, with what the dipstick cannot
/// tell apart and the tenant's tolerance.
/// </summary>
public sealed record ReconciliationFigures
{
    public required decimal Opening { get; init; }

    public required decimal Delivered { get; init; }

    public required decimal Dispensed { get; init; }

    public required decimal Closing { get; init; }

    /// <summary>The litres of one dip step at the opening and at the closing level, added (zero when a level was not a dip).</summary>
    public decimal DipUncertainty { get; init; }

    /// <summary>The tenant's tolerance in percent of <see cref="ReconciliationResult.BaseLitres"/> (0.5 by default).</summary>
    public required decimal TolerancePercent { get; init; }
}

/// <summary>What a period's figures say (ADR-0046 §3).</summary>
public sealed record ReconciliationResult
{
    /// <summary>Opening + delivered − dispensed − closing: positive is fuel that cannot be accounted for.</summary>
    public required decimal Variance { get; init; }

    /// <summary>What the percentage is of: the period's dispensed volume, or the opening when nothing was dispensed.</summary>
    public required decimal BaseLitres { get; init; }

    /// <summary>The variance in percent of the base to 0.001, or none when the base is zero.</summary>
    public required decimal? VariancePercent { get; init; }

    public required decimal ToleranceLitres { get; init; }

    /// <summary>RULE-FUEL-04: the variance is larger than the tolerance and larger than the dip uncertainty.</summary>
    public required bool Exceeds { get; init; }
}

/// <summary>The reconciliation of a storage for a period (US-P3-FUEL-04 AC2, GE-16).</summary>
public static class Reconciliation
{
    public static ReconciliationResult Of(ReconciliationFigures figures)
    {
        ArgumentNullException.ThrowIfNull(figures);
        var variance = figures.Opening + figures.Delivered - figures.Dispensed - figures.Closing;
        var basis = figures.Dispensed > 0 ? figures.Dispensed : figures.Opening;
        var tolerance = basis * figures.TolerancePercent / 100m;
        var size = Math.Abs(variance);
        return new ReconciliationResult
        {
            Variance = variance,
            BaseLitres = basis,
            VariancePercent = basis > 0 ? Math.Round(variance / basis * 100m, 3, MidpointRounding.ToEven) : null,
            ToleranceLitres = tolerance,
            Exceeds = size > tolerance && size > figures.DipUncertainty,
        };
    }
}
