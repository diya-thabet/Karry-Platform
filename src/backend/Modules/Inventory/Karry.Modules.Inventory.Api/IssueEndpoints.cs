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

/// <summary>Parts leaving a store for a work order or a machine, over HTTP (US-P5-INV-05).</summary>
internal static class IssueEndpoints
{
    private const string Issues = "/warehouses/{warehouseId:guid}/issues";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Issues, ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListStockIssues");
        endpoints.MapPost(Issues, IssueAsync)
            .RequirePermission(InventoryPermissions.StockIssue)
            .RequiresFeature(Features.Inventory)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("IssueParts");
    }

    private static async Task<Results<Ok<StockIssueListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] StockIssuing issuing, CancellationToken cancellationToken)
    {
        var result = await issuing.IssuesAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new StockIssueListResponse([.. result.Value.Select(StockIssueResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<StockIssueResponse>, ProblemHttpResult>> IssueAsync(
        Guid warehouseId, StockIssueRequest request, [FromServices] StockIssuing issuing, CancellationToken cancellationToken)
    {
        var result = await issuing.IssueAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/issues", StockIssueResponse.Of(result.Value))
            : result.Error.ToProblem();
    }
}

public sealed record StockIssueListResponse(IReadOnlyList<StockIssueResponse> Items);

/// <summary>A line as it was issued, with what it cost out of the store.</summary>
public sealed record StockIssueLineResponse : ISiteScoped
{
    /// <summary>The store's site: masking reads it on each object, not on the issue around it.</summary>
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public static StockIssueLineResponse Of(IssueLine line, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new() { SiteId = siteId, ItemId = line.ItemId, ItemCode = line.ItemCode, Quantity = line.Quantity, Unit = line.Unit, Value = line.Value, BinId = line.BinId, Lot = line.Lot, Serials = line.Serials };
    }
}

public sealed record StockIssueResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public Guid? WorkOrderId { get; init; }

    public required Guid AssetId { get; init; }

    public string? Reason { get; init; }

    public required IReadOnlyList<StockIssueLineResponse> Lines { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset IssuedAt { get; init; }

    public string? IssuedBy { get; init; }

    /// <summary>The issue signed on the store tablet that this posts; null for one made in the portal.</summary>
    public Guid? SignedIssueId { get; init; }

    public static StockIssueResponse Of(StoreIssue stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (issue, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = issue.Id.Value,
            WorkOrderId = issue.WorkOrderId,
            AssetId = issue.AssetId,
            Reason = issue.Reason,
            Lines = [.. issue.Lines.Select(line => StockIssueLineResponse.Of(line, siteId))],
            Total = issue.Total,
            Currency = issue.Currency,
            IssuedAt = issue.IssuedAt,
            IssuedBy = issue.IssuedBy,
            SignedIssueId = issue.SignedIssueId?.Value,
        };
    }
}
