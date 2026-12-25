using Karry.BuildingBlocks.Api;
using Karry.Modules.Materials.Application;
using Karry.Modules.Materials.Domain;
using Karry.SharedKernel.Units;

namespace Karry.Modules.Materials.Api;

public sealed record MaterialListResponse(IReadOnlyList<MaterialResponse> Items);

/// <summary>A material; <c>Densities</c> lists its versions, oldest first (each valid until the next one).</summary>
public sealed record MaterialResponse(
    Guid Id, string Code, string Name, string Kind, IReadOnlyList<DensityVersionResponse> Densities, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, DateTimeOffset? ArchivedAt, string Version)
{
    public static MaterialResponse From(Material material)
    {
        ArgumentNullException.ThrowIfNull(material);
        return new(material.Id.Value, material.Code, material.Name, MaterialRules.KindCode(material.Kind),
            [.. material.Versions.Select(MaterialResponses.Of)], material.Status.ToString().ToLowerInvariant(),
            material.CreatedAt, material.ChangedAt, material.ArchivedAt, RecordVersionHttp.ETag(material.Version));
    }
}

/// <summary>Densities in t/m³ from <c>EffectiveFrom</c>; <c>Swell</c> = bank / loose − 1 when both are known.</summary>
public sealed record DensityVersionResponse(DateOnly EffectiveFrom, decimal? Bank, decimal? Loose, decimal? Compacted, decimal Moisture, decimal? Swell);

/// <summary>A quantity on the wire: <c>State</c> is bank, loose or compacted for m³ and null otherwise.</summary>
public sealed record QuantityResponse(decimal Value, string Unit, string? State)
{
    public static QuantityResponse From(Quantity quantity) =>
        new(quantity.Value, quantity.Unit.Code, quantity.State is { } state ? MaterialStates.Code(state) : null);
}

public sealed record ConversionFactorResponse(string Name, decimal Value, string Unit);

/// <summary>The converted quantity (full precision: round only for display), the factors used and the version's date.</summary>
public sealed record ConversionResponse(QuantityResponse Result, IReadOnlyList<ConversionFactorResponse> Factors, DateOnly DensitiesFrom)
{
    public static ConversionResponse From(MaterialConversionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(QuantityResponse.From(result.Conversion.Result),
            [.. result.Conversion.Factors.Select(f => new ConversionFactorResponse(f.Name, f.Value, f.Unit))], result.Version.EffectiveFrom);
    }
}

internal static class MaterialResponses
{
    public static DensityVersionResponse Of(DensityVersion version) =>
        new(version.EffectiveFrom, version.Bank, version.Loose, version.Compacted, version.Moisture,
            version.Densities().Swell is { } swell ? decimal.Round(swell, 6, MidpointRounding.AwayFromZero) : null);
}
