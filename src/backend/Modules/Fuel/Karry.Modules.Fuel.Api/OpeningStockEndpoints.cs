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

/// <summary>The stock a storage starts from (US-P3-FUEL-01 AC2): declared after a fresh sign-in.</summary>
internal static class OpeningStockEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/storages/{storageId:guid}/opening-stock", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelOpeningStocks");

        endpoints.MapPost("/storages/{storageId:guid}/opening-stock", RecordAsync)
            .RequirePermission(FuelPermissions.StockOpen)
            .RequireRecentSignIn()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RecordFuelOpeningStock");
    }

    private static async Task<Results<Ok<OpeningStockListResponse>, ProblemHttpResult>> ListAsync([AsParameters] OpeningStockCall call)
    {
        var history = await call.Openings.HistoryAsync(call.Id, call.Aborted).ConfigureAwait(false);
        return history.IsSuccess
            ? TypedResults.Ok(new OpeningStockListResponse([.. history.Value.Select(OpeningStockResponse.From)]))
            : history.Error.ToProblem();
    }

    private static async Task<Results<Created<OpeningStockResponse>, ProblemHttpResult>> RecordAsync(
        OpeningStockInput request, [AsParameters] OpeningStockCall call)
    {
        var recorded = await call.Openings.RecordAsync(call.Id, request, call.Aborted).ConfigureAwait(false);
        return recorded.IsSuccess
            ? TypedResults.Created($"/api/v1/fuel/storages/{call.StorageId}/opening-stock", OpeningStockResponse.From(recorded.Value))
            : recorded.Error.ToProblem();
    }
}

/// <summary>A call about one storage's opening stock.</summary>
internal sealed class OpeningStockCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public OpeningStockOperations Openings { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public StorageId Id => new(StorageId);

    public CancellationToken Aborted => Context.RequestAborted;
}

/// <summary>Oldest first; the last one counts.</summary>
public sealed record OpeningStockListResponse(IReadOnlyList<OpeningStockResponse> Items);

public sealed record OpeningStockResponse
{
    public required int Number { get; init; }

    public required DateOnly On { get; init; }

    public required decimal DipCm { get; init; }

    public required decimal Litres { get; init; }

    public required int CalibrationNumber { get; init; }

    public string? Reason { get; init; }

    public string? RecordedBy { get; init; }

    public required DateTimeOffset RecordedAt { get; init; }

    public static OpeningStockResponse From(OpeningStock opening)
    {
        ArgumentNullException.ThrowIfNull(opening);
        return new()
        {
            Number = opening.Number,
            On = opening.On,
            DipCm = opening.DipCm,
            Litres = opening.Litres,
            CalibrationNumber = opening.CalibrationNumber,
            Reason = opening.Reason,
            RecordedBy = opening.RecordedBy,
            RecordedAt = opening.RecordedAt,
        };
    }
}
