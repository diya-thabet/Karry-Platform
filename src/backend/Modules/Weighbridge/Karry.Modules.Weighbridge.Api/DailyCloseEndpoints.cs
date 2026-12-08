using System.Security.Claims;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Weighbridge.Api;

/// <summary>
/// The daily close (ADR-0051 §6): the desk reads its site's day, the server's totals and their hash, before the
/// weighmaster signs the close (sync command <c>weighbridge.day.close.v1</c>); a closed day shows its close.
/// </summary>
internal static class DailyCloseEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // The desk (an enrolled tablet or PC, signed request): its own site's day, the site from its device, never from the request.
        endpoints.MapGet("/desk/day", DayAsync)
            .RequireDevice()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetDeskDay");

        // The portal: a site's day, closed or not.
        endpoints.MapGet("/daily-closes", OfDayAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("GetDailyClose");
    }

    private static async Task<Ok<DayClosedResponse>> OfDayAsync(
        [FromQuery] Guid siteId, [FromQuery] DateOnly day, [FromServices] DayCloseReading reading, CancellationToken cancellationToken)
    {
        var close = await reading.OfDayAsync(siteId, day, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new DayClosedResponse { Close = close is null ? null : DayCloseResponse.From(close) });
    }

    private static async Task<Results<Ok<DaySummaryResponse>, ProblemHttpResult>> DayAsync(
        [FromQuery] DateOnly day, ClaimsPrincipal user, [FromServices] DayTotalsReading reading, CancellationToken cancellationToken)
    {
        var summary = await reading.SummaryAsync(DeviceCaller.From(user)!.Value.SiteId, day, cancellationToken).ConfigureAwait(false);
        return summary.IsSuccess ? TypedResults.Ok(DaySummaryResponse.Of(summary.Value)) : summary.Error.ToProblem();
    }
}

/// <summary>A site's day: the instants it covers, the site's today, the server's totals and their hash, and its close once closed.</summary>
public sealed record DaySummaryResponse
{
    public required DateOnly Day { get; init; }

    public required DateTimeOffset From { get; init; }

    public required DateTimeOffset To { get; init; }

    public required DateOnly Today { get; init; }

    /// <summary>Count and net in whole kg, per product and per customer (null: walk-in sales); effectively reversed tickets apart.</summary>
    public required DayTotals Totals { get; init; }

    /// <summary>The canonical JSON hash of <see cref="Totals"/>, which the close record signs.</summary>
    public required string TotalsHash { get; init; }

    public DayCloseResponse? Close { get; init; }

    public static DaySummaryResponse Of(DaySummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new DaySummaryResponse
        {
            Day = summary.Day.Day,
            From = summary.Day.From,
            To = summary.Day.To,
            Today = summary.Today,
            Totals = summary.Totals,
            TotalsHash = summary.TotalsHash,
            Close = summary.Close is { } close ? DayCloseResponse.From(close) : null,
        };
    }
}

/// <summary>A site's day as the portal asks for it: its close, or null while it is open.</summary>
public sealed record DayClosedResponse
{
    public DayCloseResponse? Close { get; init; }
}

/// <summary>A day's close: who signed it and when, and the totals it signed.</summary>
public sealed record DayCloseResponse
{
    public required Guid Id { get; init; }

    public required DateTimeOffset ClosedAt { get; init; }

    public required Guid Weighmaster { get; init; }

    public required DayTotals Totals { get; init; }

    public required string TotalsHash { get; init; }

    public static DayCloseResponse From(DailyClose close)
    {
        ArgumentNullException.ThrowIfNull(close);
        return new DayCloseResponse { Id = close.Id.Value, ClosedAt = close.ClosedAt, Weighmaster = close.Weighmaster, Totals = close.Totals, TotalsHash = close.TotalsHash };
    }
}
