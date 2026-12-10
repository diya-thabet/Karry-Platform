using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Fuel.Api;

/// <summary>The company's fuel price per month (ADR-0053 §3).</summary>
internal static class FuelPriceEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/prices", ListAsync)
            .RequirePermission(FuelPermissions.PricesManage)
            .WithName("ListFuelPrices");

        endpoints.MapPost("/prices", SetAsync)
            .RequirePermission(FuelPermissions.PricesManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SetFuelPrice");
    }

    private static async Task<Ok<FuelPriceListResponse>> ListAsync([FromServices] FuelPriceOperations prices, CancellationToken cancellationToken)
    {
        var list = await prices.ListAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new FuelPriceListResponse([.. list.Select(FuelPriceResponse.From)]));
    }

    private static async Task<Results<Created<FuelPriceResponse>, ProblemHttpResult>> SetAsync(
        PriceDraft request, [FromServices] FuelPriceOperations prices, CancellationToken cancellationToken)
    {
        var set = await prices.SetAsync(request, cancellationToken).ConfigureAwait(false);
        return set.IsSuccess
            ? TypedResults.Created("/api/v1/fuel/prices", FuelPriceResponse.From(set.Value))
            : set.Error.ToProblem();
    }
}

/// <summary>The latest month first; within a month the first entry is the one that counts.</summary>
public sealed record FuelPriceListResponse(IReadOnlyList<FuelPriceResponse> Items);

public sealed record FuelPriceResponse
{
    public required DateOnly Month { get; init; }

    public required decimal PricePerLitre { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset SetAt { get; init; }

    public static FuelPriceResponse From(FuelPrice price)
    {
        ArgumentNullException.ThrowIfNull(price);
        return new() { Month = price.Month, PricePerLitre = price.PricePerLitre, Currency = price.Currency, SetAt = price.SetAt };
    }
}
