using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>The company's items over HTTP (US-P5-INV-02).</summary>
internal static class ItemEndpoints
{
    private const string Route = "/items";

    private const string One = Route + "/{stockItemId:guid}";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Reading(endpoints.MapGet(Route, ListAsync), "ListStockItems");
        Reading(endpoints.MapGet(One, GetAsync), "GetStockItem").ProducesProblem(StatusCodes.Status404NotFound);

        Managing(endpoints.MapPost(Route, CreateAsync), "CreateStockItem")
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        Managing(endpoints.MapPut(One, ChangeAsync), "ChangeStockItem")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        Managing(endpoints.MapPost(One + "/archive", ArchiveAsync), "ArchiveStockItem").ProducesProblem(StatusCodes.Status404NotFound);
        Managing(endpoints.MapPost(One + "/restore", RestoreAsync), "RestoreStockItem").ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapPost(Route + "/labels/sheet", LabelSheetAsync)
            .RequirePermission(InventoryPermissions.ItemsManage)
            .RequiresFeature(Features.Inventory)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("PrintStockItemLabels");
    }

    private static RouteHandlerBuilder Reading(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.ItemsRead)
        .RequiresFeature(Features.Inventory)
        .WithName(name);

    private static RouteHandlerBuilder Managing(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.ItemsManage)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Ok<StockItemListResponse>> ListAsync(
        [FromServices] ItemCatalog catalog, CancellationToken cancellationToken, bool includeArchived = false)
    {
        var items = await catalog.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new StockItemListResponse([.. items.Select(StockItemResponse.From)]));
    }

    private static async Task<Results<Ok<StockItemResponse>, ProblemHttpResult>> GetAsync([AsParameters] ItemCall call) =>
        call.Answer(await call.Catalog.GetAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Created<StockItemResponse>, ProblemHttpResult>> CreateAsync(
        ItemInput request, [FromServices] ItemCatalog catalog, CancellationToken cancellationToken)
    {
        var result = await catalog.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/items/{result.Value.Id}", StockItemResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> LabelSheetAsync(
        ItemLabelInput request, [FromServices] ItemLabels labels, CancellationToken cancellationToken)
    {
        var result = await labels.SheetAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.File(result.Value, "application/pdf", "item-labels.pdf") : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>version</c> the form was filled from; a newer item is a 409.</summary>
    private static async Task<Results<Ok<StockItemResponse>, ProblemHttpResult>> ChangeAsync(
        ItemInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] ItemCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? call.Answer(await call.Catalog.ChangeAsync(call.Id, request, expected.Value, call.Aborted).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<StockItemResponse>, ProblemHttpResult>> ArchiveAsync([AsParameters] ItemCall call) =>
        call.Answer(await call.Catalog.ArchiveAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Ok<StockItemResponse>, ProblemHttpResult>> RestoreAsync([AsParameters] ItemCall call) =>
        call.Answer(await call.Catalog.RestoreAsync(call.Id, call.Aborted).ConfigureAwait(false));
}

/// <summary>A call about one item.</summary>
internal sealed class ItemCall
{
    [FromRoute]
    public Guid StockItemId { get; set; }

    [FromServices]
    public ItemCatalog Catalog { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public StockItemId Id => new(StockItemId);

    public CancellationToken Aborted => Context.RequestAborted;

    /// <summary>The item with its <c>ETag</c>, or why not.</summary>
    public Results<Ok<StockItemResponse>, ProblemHttpResult> Answer(Result<StockItem> result)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        Context.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(StockItemResponse.From(result.Value));
    }
}

public sealed record StockItemListResponse(IReadOnlyList<StockItemResponse> Items);

public sealed record StockItemResponse
{
    public required Guid Id { get; init; }

    public required ItemSheet Sheet { get; init; }

    public required bool Archived { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    public required string Version { get; init; }

    public static StockItemResponse From(StockItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new()
        {
            Id = item.Id.Value,
            Sheet = item.Sheet,
            Archived = item.IsArchived,
            ChangedAt = item.ChangedAt,
            Version = RecordVersionHttp.ETag(item.Version),
        };
    }
}
