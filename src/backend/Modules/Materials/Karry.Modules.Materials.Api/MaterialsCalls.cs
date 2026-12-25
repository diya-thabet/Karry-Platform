using Karry.Modules.Materials.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Materials.Api;

/// <summary>What a change of a material needs: the material and the version of the form, the response (its <c>ETag</c>), the materials.</summary>
internal sealed class MaterialChangeCall
{
    [FromRoute(Name = "materialId")]
    public Guid MaterialId { get; init; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public MaterialOperations Materials { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

/// <summary>What a density version to set needs: the material, the day it starts, the materials.</summary>
internal sealed class DensityVersionCall
{
    [FromRoute(Name = "materialId")]
    public Guid MaterialId { get; init; }

    [FromRoute(Name = "effectiveFrom")]
    public DateOnly EffectiveFrom { get; init; }

    [FromServices]
    public MaterialOperations Materials { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}
