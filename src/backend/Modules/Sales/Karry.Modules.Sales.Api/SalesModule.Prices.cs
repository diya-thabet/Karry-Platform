using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Sales.Api;

/// <summary>Products (US-P3-SAL-02 AC1), price list versions (AC2) and the price on a date (ADR-0042 §2).</summary>
public sealed partial class SalesModule
{
    private static void MapProducts(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/products", ListProductsAsync)
            .RequirePermission(SalesPermissions.ProductsRead)
            .WithName("ListProducts");

        endpoints.MapGet("/products/{productId:guid}", GetProductAsync)
            .RequirePermission(SalesPermissions.ProductsRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProduct");

        endpoints.MapPost("/products", CreateProductAsync)
            .RequirePermission(SalesPermissions.ProductsManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateProduct");

        endpoints.MapPut("/products/{productId:guid}", ChangeProductAsync)
            .RequirePermission(SalesPermissions.ProductsManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeProduct");

        endpoints.MapPost("/products/{productId:guid}/archive", ArchiveProductAsync)
            .RequirePermission(SalesPermissions.ProductsManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ArchiveProduct");

        endpoints.MapPost("/products/{productId:guid}/restore", RestoreProductAsync)
            .RequirePermission(SalesPermissions.ProductsManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RestoreProduct");
    }

    private static void MapPriceLists(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/price-lists", ListPriceListsAsync)
            .RequirePermission(SalesPermissions.ProductsRead)
            .WithName("ListPriceLists");

        endpoints.MapGet("/price-lists/{priceListId:guid}", GetPriceListAsync)
            .RequirePermission(SalesPermissions.ProductsRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPriceList");

        endpoints.MapPost("/price-lists", CreatePriceListAsync)
            .RequirePermission(SalesPermissions.PricesManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreatePriceList");

        // Only a version not yet in force (a version in force priced tickets: a correction is a new version).
        endpoints.MapPut("/price-lists/{priceListId:guid}/lines", ChangePriceLinesAsync)
            .RequirePermission(SalesPermissions.PricesManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangePriceLines");

        endpoints.MapPost("/price-lists/{priceListId:guid}/withdraw", WithdrawPriceListAsync)
            .RequirePermission(SalesPermissions.PricesManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("WithdrawPriceList");

        // The portal's "price on date" preview; the weighbridge reads the same answer through IPriceBook.
        endpoints.MapGet("/prices", PriceAtAsync)
            .RequirePermission(SalesPermissions.ProductsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPriceAt");
    }

    private static async Task<Ok<ProductListResponse>> ListProductsAsync(
        [FromServices] ProductOperations products, CancellationToken cancellationToken, bool includeArchived = false)
    {
        var list = await products.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ProductListResponse([.. list.Select(ProductResponse.From)]));
    }

    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult>> GetProductAsync([AsParameters] ProductCall call) =>
        Respond(await call.Products.GetAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Created<ProductResponse>, ProblemHttpResult>> CreateProductAsync(
        ProductInput request, [FromServices] ProductOperations products, CancellationToken cancellationToken)
    {
        var result = await products.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/sales/products/{result.Value.Id}", ProductResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult>> ChangeProductAsync(
        [AsParameters] ProductCall call, ProductInput request, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? Respond(await call.Products.ChangeAsync(call.Id(), request, call.CancellationToken, expected.Value).ConfigureAwait(false), call.Response)
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult>> ArchiveProductAsync([AsParameters] ProductCall call) =>
        Respond(await call.Products.ArchiveAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult>> RestoreProductAsync([AsParameters] ProductCall call) =>
        Respond(await call.Products.RestoreAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Ok<PriceListListResponse>> ListPriceListsAsync(
        [AsParameters] PriceListsCall call, bool siteOnly = false)
    {
        var today = await call.Prices.TodayAsync(call.CancellationToken).ConfigureAwait(false);
        var list = await call.Prices.ListAsync(new PriceListFilter(call.SiteId, call.CustomerId, siteOnly), call.CancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new PriceListListResponse([.. list.Select(l => PriceListResponse.From(l, today))]));
    }

    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult>> GetPriceListAsync([AsParameters] PriceListCall call) =>
        await RespondAsync(await call.PriceLists.GetAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call)
            .ConfigureAwait(false);

    private static async Task<Results<Created<PriceListResponse>, ProblemHttpResult>> CreatePriceListAsync(
        PriceListInput request, [FromServices] PriceListOperations prices, CancellationToken cancellationToken)
    {
        var result = await prices.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var today = await prices.TodayAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"/api/v1/sales/price-lists/{result.Value.Id}", PriceListResponse.From(result.Value, today));
    }

    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult>> ChangePriceLinesAsync(
        [AsParameters] PriceListCall call, PriceLinesInput request, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.PriceLists.ChangeLinesAsync(call.Id(), request, call.CancellationToken, expected.Value).ConfigureAwait(false);
        return await RespondAsync(result, call).ConfigureAwait(false);
    }

    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult>> WithdrawPriceListAsync([AsParameters] PriceListCall call) =>
        await RespondAsync(await call.PriceLists.WithdrawAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call)
            .ConfigureAwait(false);

    /// <summary><c>at</c>: the instant (default now); its date on the company's clock picks the versions in force.</summary>
    private static async Task<Results<Ok<PriceQuoteResponse>, ProblemHttpResult>> PriceAtAsync([AsParameters] PriceAtCall call)
    {
        if (call.SiteId is not { } site || call.ProductId is not { } product)
        {
            return Error.Validation("sales.price_query_invalid", "Give siteId and productId (customerId and at are optional).").ToProblem();
        }

        var query = new PriceQuery(site, call.CustomerId, product, call.At ?? call.Clock.GetUtcNow());
        var quote = await call.Prices.QuoteAsync(query, call.CancellationToken).ConfigureAwait(false);
        return quote.IsSuccess ? TypedResults.Ok(quote.Value.ToResponse()) : quote.Error.ToProblem();
    }

    private static Results<Ok<ProductResponse>, ProblemHttpResult> Respond(Result<Product> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(ProductResponse.From(result.Value));
    }

    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult>> RespondAsync(
        Result<PriceList> result, PriceListCall call)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        call.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(PriceListResponse.From(result.Value, await call.PriceLists.TodayAsync(call.CancellationToken).ConfigureAwait(false)));
    }
}

/// <summary>What every call on one product needs: the product addressed, the response (its <c>ETag</c>), the operations.</summary>
internal sealed class ProductCall
{
    [FromRoute(Name = "productId")]
    public Guid ProductId { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public ProductOperations Products { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public ProductId Id() => new(ProductId);
}

/// <summary>What every call on one price list version needs: the price list version addressed, the response (its <c>ETag</c>), the operations.</summary>
internal sealed class PriceListCall
{
    [FromRoute(Name = "priceListId")]
    public Guid PriceListId { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public PriceListOperations PriceLists { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public PriceListId Id() => new(PriceListId);
}

/// <summary>The price on a date: a site and a product (needed), a customer and an instant (optional).</summary>
internal readonly record struct PriceAtCall(
    [property: FromServices] PriceListOperations Prices,
    [property: FromServices] TimeProvider Clock,
    [property: FromQuery(Name = "siteId")] Guid? SiteId,
    [property: FromQuery(Name = "productId")] Guid? ProductId,
    [property: FromQuery(Name = "customerId")] Guid? CustomerId,
    [property: FromQuery(Name = "at")] DateTimeOffset? At,
    CancellationToken CancellationToken);

/// <summary>The versions listed: a site's, a customer's (both optional).</summary>
internal readonly record struct PriceListsCall(
    [property: FromServices] PriceListOperations Prices,
    [property: FromQuery(Name = "siteId")] Guid? SiteId,
    [property: FromQuery(Name = "customerId")] Guid? CustomerId,
    CancellationToken CancellationToken);

public sealed record ProductListResponse(IReadOnlyList<ProductResponse> Items);

/// <summary>A product: <c>SaleUnit</c> is "t" or "m3-loose"; <c>Status</c> "active" or "archived".</summary>
public sealed record ProductResponse(
    Guid Id, string Code, string Name, Guid MaterialId, string SaleUnit, string Status, DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, string Version)
{
    public static ProductResponse From(Product product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return new(product.Id.Value, product.Code, product.Name, product.MaterialId, CustomerRules.BasisCode(product.SaleUnit),
            product.Status.ToString().ToLowerInvariant(), product.CreatedAt, product.ChangedAt, RecordVersionHttp.ETag(product.Version));
    }
}

/// <summary>A line of a version: <c>UnitPrice</c> is the sensitive field <c>sales.prices.unit-price</c>.</summary>
public sealed record PriceLineResponse(Guid ProductId, [property: Sensitive(SalesPermissions.UnitPriceField)] decimal? UnitPrice);

public sealed record PriceListListResponse(IReadOnlyList<PriceListResponse> Items);

/// <summary>
/// A price list version. <c>CustomerId</c> null: the site's prices. <c>Status</c> "active" or "withdrawn";
/// <c>InForce</c>: started on or before today on the company's clock (it then never changes).
/// </summary>
public sealed record PriceListResponse(
    Guid Id, Guid SiteId, Guid? CustomerId, string Currency, DateOnly EffectiveFrom, string Status, bool InForce, IReadOnlyList<PriceLineResponse> Lines,
    DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, string Version)
{
    public static PriceListResponse From(PriceList list, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new(list.Id.Value, list.SiteId, list.CustomerId, list.Currency, list.EffectiveFrom, list.Status.ToString().ToLowerInvariant(),
            list.Status == PriceListStatus.Active && list.InForceBy(today), [.. list.Lines.Select(l => new PriceLineResponse(l.ProductId, l.UnitPrice))],
            list.CreatedAt, list.ChangedAt, RecordVersionHttp.ETag(list.Version));
    }
}

/// <summary>The price on a date: per <c>SaleUnit</c>, from <c>PriceListId</c>; <c>Source</c> "customer" or "site".</summary>
public sealed record PriceQuoteResponse(
    Guid ProductId, [property: Sensitive(SalesPermissions.UnitPriceField)] decimal? UnitPrice, string Currency, string SaleUnit, Guid PriceListId,
    DateOnly EffectiveFrom, string Source);

internal static class PriceQuotes
{
    public static PriceQuoteResponse ToResponse(this PriceQuote quote) =>
        new(quote.ProductId, quote.UnitPrice, quote.Currency, quote.SaleUnit, quote.PriceListId, quote.EffectiveFrom, quote.Source);
}
