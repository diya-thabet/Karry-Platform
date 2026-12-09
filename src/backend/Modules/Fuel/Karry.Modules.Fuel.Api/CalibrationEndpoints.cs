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

/// <summary>The calibration tables of a storage and what a dip reads (US-P3-FUEL-01 AC1, ADR-0046).</summary>
internal static class CalibrationEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/storages/{storageId:guid}/calibrations", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelCalibrations");

        endpoints.MapGet("/storages/{storageId:guid}/calibration", InForceAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetFuelCalibration");

        endpoints.MapGet("/storages/{storageId:guid}/litres", LitresAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ReadFuelDip");

        endpoints.MapPost("/storages/{storageId:guid}/calibrations", AddAsync)
            .RequirePermission(FuelPermissions.CalibrationsManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddFuelCalibration");
    }

    private static async Task<Results<Ok<CalibrationListResponse>, ProblemHttpResult>> ListAsync([AsParameters] CalibrationCall call)
    {
        var history = await call.Calibrations.HistoryAsync(call.Id, call.Aborted).ConfigureAwait(false);
        return history.IsSuccess ? TypedResults.Ok(CalibrationListResponse.From(history.Value)) : history.Error.ToProblem();
    }

    private static async Task<Results<Ok<CalibrationResponse>, ProblemHttpResult>> InForceAsync(
        [AsParameters] CalibrationCall call, DateOnly? on = null)
    {
        var version = await call.Calibrations.InForceAsync(call.Id, on, call.Aborted).ConfigureAwait(false);
        return version.IsSuccess ? TypedResults.Ok(CalibrationResponse.From(version.Value)) : version.Error.ToProblem();
    }

    private static async Task<Results<Ok<DipReading>, ProblemHttpResult>> LitresAsync(
        [AsParameters] CalibrationCall call, decimal? dipCm = null, DateOnly? on = null)
    {
        var reading = await call.Calibrations.ReadDipAsync(call.Id, dipCm, on, call.Aborted).ConfigureAwait(false);
        return reading.IsSuccess ? TypedResults.Ok(reading.Value) : reading.Error.ToProblem();
    }

    private static async Task<Results<Created<CalibrationResponse>, ProblemHttpResult>> AddAsync(
        CalibrationInput request, [AsParameters] CalibrationCall call)
    {
        var added = await call.Calibrations.AddAsync(call.Id, request, call.Aborted).ConfigureAwait(false);
        return added.IsSuccess
            ? TypedResults.Created($"/api/v1/fuel/storages/{call.StorageId}/calibration?on={added.Value.EffectiveFrom:yyyy-MM-dd}", CalibrationResponse.From(added.Value))
            : added.Error.ToProblem();
    }
}

/// <summary>A call about one storage's tables.</summary>
internal sealed class CalibrationCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public CalibrationOperations Calibrations { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public StorageId Id => new(StorageId);

    public CancellationToken Aborted => Context.RequestAborted;
}

/// <summary>A version in short; <c>InForce</c> marks the one read today.</summary>
public sealed record CalibrationSummary
{
    public required int Number { get; init; }

    public required DateOnly EffectiveFrom { get; init; }

    public required int Points { get; init; }

    public required bool InForce { get; init; }
}

public sealed record CalibrationListResponse(IReadOnlyList<CalibrationSummary> Items)
{
    public static CalibrationListResponse From(CalibrationHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var current = CalibrationVersion.InForce(history.Versions, history.Today)?.Number;
        return new([.. history.Versions.Select(v => new CalibrationSummary
        {
            Number = v.Number,
            EffectiveFrom = v.EffectiveFrom,
            Points = v.Points.Count,
            InForce = v.Number == current,
        })]);
    }
}

/// <summary>One version with its points (dip in cm, litres).</summary>
public sealed record CalibrationResponse
{
    public required int Number { get; init; }

    public required DateOnly EffectiveFrom { get; init; }

    public required IReadOnlyList<CalibrationPoint> Points { get; init; }

    public static CalibrationResponse From(CalibrationVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new() { Number = version.Number, EffectiveFrom = version.EffectiveFrom, Points = version.Points };
    }
}
