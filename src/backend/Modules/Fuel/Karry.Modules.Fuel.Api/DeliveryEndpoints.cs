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

/// <summary>The deliveries signed on tablets (US-P3-FUEL-02 AC1): read in the portal; they arrive by sync.</summary>
internal static class DeliveryEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/storages/{storageId:guid}/deliveries", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelDeliveries");

    private static async Task<Results<Ok<DeliveryListResponse>, ProblemHttpResult>> ListAsync([AsParameters] DeliveryCall call)
    {
        var deliveries = await call.Deliveries.ListAsync(new StorageId(call.StorageId), call.Context.RequestAborted).ConfigureAwait(false);
        return deliveries.IsSuccess ? TypedResults.Ok(new DeliveryListResponse([.. deliveries.Value.Select(DeliveryResponse.From)])) : deliveries.Error.ToProblem();
    }
}

/// <summary>A call about one storage's deliveries.</summary>
internal sealed class DeliveryCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public DeliveryListing Deliveries { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;
}

/// <summary>Newest first.</summary>
public sealed record DeliveryListResponse(IReadOnlyList<DeliveryResponse> Items);

/// <summary>A delivery as the supplier's note and the dips tell it: <c>DeliveredLitres</c> is the note's, <c>MeasuredLitres</c> the dips' difference.</summary>
public sealed record DeliveryResponse
{
    public required Guid Id { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Supplier { get; init; }

    public required string NoteNumber { get; init; }

    public required decimal OrderedLitres { get; init; }

    public required decimal DeliveredLitres { get; init; }

    public decimal? MeasuredLitres { get; init; }

    public decimal? TemperatureC { get; init; }

    public int? CalibrationNumber { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid SignerId { get; init; }

    public static DeliveryResponse From(FuelDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return new()
        {
            Id = delivery.Id.Value,
            At = delivery.At,
            Supplier = delivery.Supplier,
            NoteNumber = delivery.NoteNumber,
            OrderedLitres = delivery.OrderedLitres,
            DeliveredLitres = delivery.DeliveredLitres,
            MeasuredLitres = delivery.MeasuredLitres,
            TemperatureC = delivery.TemperatureC,
            CalibrationNumber = delivery.CalibrationNumber,
            Flags = delivery.Flags,
            SignerId = delivery.SignerId,
        };
    }
}
