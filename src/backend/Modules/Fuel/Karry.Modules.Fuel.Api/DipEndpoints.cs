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

/// <summary>The dips signed on tablets (US-P3-FUEL-04 AC1): read in the portal; they arrive by sync.</summary>
internal static class DipEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/storages/{storageId:guid}/dips", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelDips");

    private static async Task<Results<Ok<DipListResponse>, ProblemHttpResult>> ListAsync([AsParameters] DipCall call)
    {
        var dips = await call.Dips.ListAsync(new StorageId(call.StorageId), call.Context.RequestAborted).ConfigureAwait(false);
        return dips.IsSuccess ? TypedResults.Ok(new DipListResponse([.. dips.Value.Select(DipResponse.From)])) : dips.Error.ToProblem();
    }
}

/// <summary>A call about one storage's dips.</summary>
internal sealed class DipCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public DipListing Dips { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;
}

/// <summary>Newest reading first.</summary>
public sealed record DipListResponse(IReadOnlyList<DipResponse> Items);

/// <summary>A dip as signed (centimetres) and as read (litres, with the table's number); <c>Flags</c> say what needs a look.</summary>
public sealed record DipResponse
{
    public required Guid Id { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal DipCm { get; init; }

    public decimal? Litres { get; init; }

    public int? CalibrationNumber { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid SignerId { get; init; }

    public static DipResponse From(FuelDip dip)
    {
        ArgumentNullException.ThrowIfNull(dip);
        return new()
        {
            Id = dip.Id.Value,
            At = dip.At,
            DipCm = dip.DipCm,
            Litres = dip.Litres,
            CalibrationNumber = dip.CalibrationNumber,
            Flags = dip.Flags,
            SignerId = dip.SignerId,
        };
    }
}
