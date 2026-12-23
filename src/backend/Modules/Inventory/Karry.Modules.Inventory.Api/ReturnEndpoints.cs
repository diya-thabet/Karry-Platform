using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>Unused parts coming back to the store they left, over HTTP (US-P5-INV-06).</summary>
internal static class ReturnEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/warehouses/{warehouseId:guid}/returns", ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListStockReturns");
        endpoints.MapPost("/warehouses/{warehouseId:guid}/issues/{issueId:guid}/returns", ReturnAsync)
            .RequirePermission(InventoryPermissions.StockIssue)
            .RequiresFeature(Features.Inventory)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReturnParts");
    }

    private static async Task<Results<Ok<StockReturnListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] StockReturning returning, CancellationToken cancellationToken)
    {
        var result = await returning.ReturnsAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new StockReturnListResponse([.. result.Value.Select(StockReturnResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<StockReturnResponse>, ProblemHttpResult>> ReturnAsync(
        [AsParameters] ReturnedIssue issue, StockReturnRequest request, [FromServices] StockReturning returning, CancellationToken cancellationToken)
    {
        var result = await returning.ReturnAsync(new WarehouseId(issue.WarehouseId), new StockIssueId(issue.IssueId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{issue.WarehouseId}/returns", StockReturnResponse.Of(result.Value))
            : result.Error.ToProblem();
    }
}

/// <summary>The issue parts come back of, and its store.</summary>
internal readonly record struct ReturnedIssue([FromRoute] Guid WarehouseId, [FromRoute] Guid IssueId);

public sealed record StockReturnListResponse(IReadOnlyList<StockReturnResponse> Items);

/// <summary>A line as it came back, at what it cost when it was issued.</summary>
public sealed record StockReturnLineResponse : ISiteScoped
{
    /// <summary>The store's site: masking reads it on each object, not on the return around it.</summary>
    public required Guid? SiteId { get; init; }

    /// <summary>The place of the line in the issue, the first being 0.</summary>
    public required int Line { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];
}

public sealed record StockReturnResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required Guid IssueId { get; init; }

    public required IReadOnlyList<StockReturnLineResponse> Lines { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset ReturnedAt { get; init; }

    public string? ReturnedBy { get; init; }

    public static StockReturnResponse Of(StoreReturn stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (returned, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = returned.Id.Value,
            IssueId = returned.IssueId.Value,
            Lines = [.. returned.Lines.Select(line => new StockReturnLineResponse
            {
                SiteId = siteId,
                Line = line.Line,
                ItemId = line.ItemId,
                ItemCode = line.ItemCode,
                Quantity = line.Quantity,
                Unit = line.Unit,
                Value = line.Value,
                BinId = line.BinId,
                Lot = line.Lot,
                Serials = line.Serials,
            })],
            Total = returned.Total,
            Currency = returned.Currency,
            ReturnedAt = returned.ReturnedAt,
            ReturnedBy = returned.ReturnedBy,
        };
    }
}
