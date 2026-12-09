using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Fuel.Api;

/// <summary>The refuels signed on tablets (US-P3-FUEL-03): read in the portal; they arrive by sync.</summary>
internal static class DispenseEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/storages/{storageId:guid}/dispenses", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelDispenses");

    private static async Task<Results<Ok<DispenseListResponse>, ProblemHttpResult>> ListAsync([AsParameters] DispenseCall call)
    {
        var dispenses = await call.Dispenses.ListAsync(new StorageId(call.StorageId), call.Context.RequestAborted).ConfigureAwait(false);
        return dispenses.IsSuccess ? TypedResults.Ok(new DispenseListResponse([.. dispenses.Value.Select(DispenseResponse.From)])) : dispenses.Error.ToProblem();
    }
}

/// <summary>A call about one storage's refuels.</summary>
internal sealed class DispenseCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public DispenseListing Dispenses { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;
}

/// <summary>Newest first.</summary>
public sealed record DispenseListResponse(IReadOnlyList<DispenseResponse> Items);

/// <summary>A refuel: the machine, the litres, the totalizer, who dispensed and who received; <c>Flags</c> say what needs a look.</summary>
public sealed record DispenseResponse
{
    public required Guid Id { get; init; }

    public required DateTimeOffset At { get; init; }

    public required Guid AssetId { get; init; }

    public required decimal Litres { get; init; }

    public required decimal TotalizerBefore { get; init; }

    public required decimal TotalizerAfter { get; init; }

    public decimal? MeterReading { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid SignerId { get; init; }

    public required Guid ReceiverId { get; init; }

    public static DispenseResponse From(FuelDispense dispense)
    {
        ArgumentNullException.ThrowIfNull(dispense);
        return new()
        {
            Id = dispense.Id.Value,
            At = dispense.At,
            AssetId = dispense.AssetId,
            Litres = dispense.Litres,
            TotalizerBefore = dispense.TotalizerBefore,
            TotalizerAfter = dispense.TotalizerAfter,
            MeterReading = dispense.MeterReading,
            Flags = dispense.Flags,
            SignerId = dispense.SignerId,
            ReceiverId = dispense.ReceiverId,
        };
    }
}
