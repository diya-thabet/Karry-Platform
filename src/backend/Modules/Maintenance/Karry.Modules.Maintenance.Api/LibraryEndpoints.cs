using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The parts Karry proposes, and taking one into the company's catalogue (US-P4-MNT-01 AC2).</summary>
internal static class LibraryEndpoints
{
    private const string Route = "/component-library";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, List)
            .RequirePermission(MaintenancePermissions.CatalogRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListLibraryParts");

        endpoints.MapPost(Route + "/{libraryKey}", AddAsync)
            .RequirePermission(MaintenancePermissions.CatalogManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddLibraryPart");
    }

    private static Ok<LibraryResponse> List() => TypedResults.Ok(new LibraryResponse(ComponentLibrary.All));

    private static async Task<Results<Created<ComponentTypeResponse>, ProblemHttpResult>> AddAsync(
        string libraryKey, FromLibraryInput request, [FromServices] ComponentCatalog catalog, CancellationToken cancellationToken)
    {
        var result = await catalog.AddFromLibraryAsync(libraryKey, request.Name, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/maintenance/component-types/{result.Value.Id}", ComponentTypeResponse.From(result.Value))
            : result.Error.ToProblem();
    }
}

public sealed record LibraryResponse(IReadOnlyList<LibraryPart> Items);

/// <summary>The name the company gives the part, in its own language.</summary>
public sealed record FromLibraryInput(string? Name);
