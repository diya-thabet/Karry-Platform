namespace Karry.Modules.Materials.Contracts;

/// <summary>
/// The loose density version of a material in force on a day (engine §10.1, ADR-0010): the version's first day, the dry
/// loose density in t/m³ and the moisture (a mass fraction). The weighbridge keeps it on a ticket invoiced in loose m³.
/// </summary>
public sealed record LooseDensity(Guid MaterialId, DateOnly EffectiveFrom, decimal TonnesPerCubicMetre, decimal Moisture);

/// <summary>The current tenant's material densities, for other modules; read in the caller's unit of work (RLS).</summary>
public interface IDensityBook
{
    /// <summary>
    /// The loose density in force on <paramref name="day"/> (the company's clock); null when the material is unknown, has
    /// no version in force that day, or that version has no loose density.
    /// </summary>
    Task<LooseDensity?> LooseOnAsync(Guid materialId, DateOnly day, CancellationToken cancellationToken);
}
