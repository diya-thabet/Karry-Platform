using Karry.SharedKernel.Results;

namespace Karry.SharedKernel.Units;

/// <summary>
/// The physical properties a conversion uses (engine §10.1): dry density in t/m³ for each state the material has (a
/// product never in the bench has no bank density), and the moisture content as a mass fraction. The swell factor is
/// not stored: it is <c>ρ_bank / ρ_loose − 1</c>, so a state change through mass always agrees with it.
/// </summary>
public sealed record MaterialDensities(decimal? Bank, decimal? Loose, decimal? Compacted)
{
    public required decimal Moisture { get; init; }

    /// <summary>The same densities with the moisture of a measured sample; unchanged when none was measured.</summary>
    public MaterialDensities WithMoisture(decimal? measured) => measured is { } moisture ? this with { Moisture = moisture } : this;

    public decimal? Of(MaterialState state) => state switch
    {
        MaterialState.Bank => Bank,
        MaterialState.Loose => Loose,
        MaterialState.Compacted => Compacted,
        _ => null,
    };

    /// <summary><c>s = ρ_bank / ρ_loose − 1</c>, when the material has both.</summary>
    public decimal? Swell => Bank is { } bank && Loose is { } loose ? (bank / loose) - 1m : null;
}

/// <summary>A factor a conversion used, to show the person how the number was obtained (US-P1-UNI-01 AC4).</summary>
public sealed record ConversionFactor(string Name, decimal Value, string Unit);

/// <summary>A converted quantity and the factors behind it.</summary>
public sealed record Conversion(Quantity Result, IReadOnlyList<ConversionFactor> Factors);

/// <summary>
/// Volume ↔ mass ↔ volume in another state with a material's densities (US-P1-UNI-01 AC2–AC3, ADR-0010):
/// <c>M = V_state × ρ_state × (1 + w)</c> and <c>V_state = M / (ρ_state × (1 + w))</c>. A state change goes through
/// mass, which equals <c>V_loose = V_bank × (1 + s)</c>. Units of one dimension convert without a material. Decimal
/// arithmetic, nothing rounded.
/// </summary>
public static class MaterialConversion
{
    public static readonly Error NotConvertible =
        Error.Validation("units.not_convertible", "These units cannot be converted into each other.");

    public static Error DensityMissing(MaterialState state) =>
        Error.Validation("units.density_missing", "The material has no density for this state.").With("state", MaterialStates.Code(state));

    /// <summary>
    /// <paramref name="quantity"/> in <paramref name="unit"/> (and <paramref name="state"/> for m³). A different
    /// moisture than the material's default (a measured sample) is given with <see cref="MaterialDensities.WithMoisture"/>.
    /// </summary>
    public static Result<Conversion> Convert(Quantity quantity, Unit unit, MaterialState? state, MaterialDensities densities)
    {
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(densities);
        if (unit.HasState != state.HasValue)
        {
            return NotConvertible;
        }

        if (quantity.Unit.Dimension == unit.Dimension && quantity.State == state)
        {
            return new Conversion(quantity.To(unit), []);
        }

        return Physical(quantity.Unit.Dimension) && Physical(unit.Dimension) ? ThroughMass(quantity, unit, state, densities) : NotConvertible;
    }

    private static Result<Conversion> ThroughMass(Quantity quantity, Unit unit, MaterialState? state, MaterialDensities densities)
    {
        var converting = new Converting(quantity, densities);
        var tonnes = Tonnes(converting);
        if (!tonnes.IsSuccess)
        {
            return tonnes.Error;
        }

        if (unit.Dimension != Dimension.Mass)
        {
            return ToVolume(converting, tonnes.Value, unit, state);
        }

        converting.Factors.Add(Moisture(converting.Moisture));
        return new Conversion(Quantity.Tonnes(tonnes.Value).To(unit), converting.Factors);
    }

    /// <summary>A conversion under way: what is converted, with which densities and moisture, and the factors used so far.</summary>
    private sealed record Converting(Quantity Quantity, MaterialDensities Densities)
    {
        public decimal Moisture => Densities.Moisture;

        public List<ConversionFactor> Factors { get; } = [];
    }

    /// <summary>Only volumes and masses convert into each other through a material.</summary>
    private static bool Physical(Dimension dimension) => dimension is Dimension.Volume or Dimension.Mass;

    /// <summary>The quantity as dry-plus-moisture mass in tonnes: <c>M = V_state × ρ_state × (1 + w)</c> for a volume.</summary>
    private static Result<decimal> Tonnes(Converting converting)
    {
        var quantity = converting.Quantity;
        if (quantity.Unit.Dimension == Dimension.Mass)
        {
            return quantity.To(Unit.Tonne).Value;
        }

        var source = quantity.State!.Value;
        if (converting.Densities.Of(source) is not { } density)
        {
            return DensityMissing(source);
        }

        converting.Factors.Add(Density(source, density));
        return quantity.Value * density * (1m + converting.Moisture);
    }

    /// <summary>The mass as a volume in <paramref name="state"/>: <c>V_state = M / (ρ_state × (1 + w))</c>.</summary>
    private static Result<Conversion> ToVolume(Converting converting, decimal tonnes, Unit unit, MaterialState? state)
    {
        if (state is not { } target)
        {
            return NotConvertible; // unreachable: a volume unit always has a state (checked above)
        }

        if (converting.Densities.Of(target) is not { } targetDensity)
        {
            return DensityMissing(target);
        }

        converting.Factors.Add(Density(target, targetDensity));
        converting.Factors.Add(Moisture(converting.Moisture));
        if (converting.Densities.Swell is { } swell && SwellApplies(converting.Quantity, target))
        {
            converting.Factors.Add(new ConversionFactor("swell", swell, "fraction"));
        }

        return new Conversion(new Quantity(tonnes / (targetDensity * (1m + converting.Moisture)), unit, target), converting.Factors);
    }

    /// <summary>A volume moving between bank and loose: the swell is the factor people know for it.</summary>
    private static bool SwellApplies(Quantity quantity, MaterialState target)
    {
        if (quantity.Unit.Dimension != Dimension.Volume || quantity.State == target)
        {
            return false;
        }

        return BankOrLoose(target) && BankOrLoose(quantity.State);
    }

    private static bool BankOrLoose(MaterialState? state) => state is MaterialState.Bank or MaterialState.Loose;

    private static ConversionFactor Moisture(decimal moisture) => new("moisture", moisture, "fraction");

    private static ConversionFactor Density(MaterialState state, decimal value) => new($"density.{MaterialStates.Code(state)}", value, "t/m3");
}
