using Karry.SharedKernel.Results;
using Karry.SharedKernel.Units;

namespace Karry.Modules.Materials.Domain;

/// <summary>Densities as they are given (t/m³ by state, moisture as a mass fraction), not checked yet.</summary>
public sealed record DensityFigures(decimal? Bank, decimal? Loose, decimal? Compacted, decimal? Moisture);

/// <summary>What a density version must be (ADR-0025), within the ranges of <see cref="MaterialRules"/>.</summary>
public static class DensityRules
{
    /// <summary>The version of these figures from a date, or what is wrong with them first.</summary>
    public static Result<DensityVersion> Version(DateOnly effectiveFrom, DensityFigures figures)
    {
        ArgumentNullException.ThrowIfNull(figures);
        if (DensityProblem(figures) is { } problem)
        {
            return problem;
        }

        if (figures.Moisture is not { } moisture || !IsMoisture(moisture))
        {
            return MaterialRules.MoistureInvalid;
        }

        var version = new DensityVersion(effectiveFrom, Normal(figures.Bank), Normal(figures.Loose), Normal(figures.Compacted), Normal(moisture)!.Value);
        return version.Densities().Swell is { } swell && !Within(swell, MaterialRules.MinSwell, MaterialRules.MaxSwell) ? MaterialRules.SwellInvalid(swell) : version;
    }

    /// <summary>No density at all, or the first one out of range.</summary>
    private static Error? DensityProblem(DensityFigures figures)
    {
        (MaterialState State, decimal? Density)[] given =
            [(MaterialState.Bank, figures.Bank), (MaterialState.Loose, figures.Loose), (MaterialState.Compacted, figures.Compacted)];
        return given.All(d => d.Density is null)
            ? MaterialRules.DensityRequired
            : given.Where(d => d.Density is { } density && !IsDensity(density)).Select(d => MaterialRules.DensityInvalid(d.State)).FirstOrDefault();
    }

    private static bool Within(decimal value, decimal min, decimal max) => value >= min && value <= max;

    /// <summary>A density in t/m³ within the plausible range, to at most <see cref="MaterialRules.Decimals"/> decimals.</summary>
    private static bool IsDensity(decimal value) => Within(value, MaterialRules.MinDensity, MaterialRules.MaxDensity) && value.Scale <= MaterialRules.Decimals;

    /// <summary>A moisture fraction from 0 to <see cref="MaterialRules.MaxMoisture"/>, to at most <see cref="MaterialRules.Decimals"/> decimals.</summary>
    private static bool IsMoisture(decimal value) => Within(value, 0m, MaterialRules.MaxMoisture) && value.Scale <= MaterialRules.Decimals;

    // 1.50 and 1.5 are the same density: one representation, so "unchanged" is detected and the ledger is stable.
    private static decimal? Normal(decimal? value) => value / 1.000000000000000000000000000000000m;
}
