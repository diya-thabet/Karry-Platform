using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>Grouped stops (US-P4-MNT-14).</summary>
internal static class GroupingEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/grouping-proposals/accept", AcceptAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AcceptGroupingProposal");

        endpoints.MapGet("/grouping-proposals/mechanics", MechanicsAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersManage)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListStopMechanics");

        endpoints.MapGet("/grouping-proposals", ReadAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListGroupingProposals");
    }

    private static async Task<Ok<StopMechanicsResponse>> MechanicsAsync(
        [FromQuery] Guid siteId, [FromServices] StopCheck check, CancellationToken cancellationToken)
    {
        var people = await check.MechanicsAsync(siteId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new StopMechanicsResponse([.. people.Select(p => new StopMechanicResponse(p.Subject, p.Name))]));
    }

    private static async Task<Results<Ok<AcceptedStopResponse>, ProblemHttpResult>> AcceptAsync(
        [FromBody] AcceptStopInput input, [FromServices] StopAcceptance acceptance, CancellationToken cancellationToken)
    {
        var made = await acceptance.AcceptAsync(input, cancellationToken).ConfigureAwait(false);
        return made.IsSuccess
            ? TypedResults.Ok(new AcceptedStopResponse([.. made.Value.Select(o => new AcceptedWorkResponse(o.Id.Value, o.Number))]))
            : made.Error.ToProblem();
    }

    private static async Task<Results<Ok<GroupingResponse>, ProblemHttpResult>> ReadAsync(
        [FromQuery] int? tolerance, [FromServices] StopProposals proposals, CancellationToken cancellationToken)
    {
        var asked = tolerance ?? Grouping.DefaultTolerance;
        var found = await proposals.ProposeAsync(asked, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(GroupingResponse.Of(found.Value, asked)) : found.Error.ToProblem();
    }
}

/// <summary>The stops that do two things or more, soonest first, and what has no date.</summary>
public sealed record GroupingResponse
{
    public required string FormulaVersion { get; init; }

    public required int Tolerance { get; init; }

    public required IReadOnlyList<StopResponse> Stops { get; init; }

    public required IReadOnlyList<UnplacedResponse> NotPlaced { get; init; }

    internal static GroupingResponse Of(StopPlan plan, int tolerance) => new()
    {
        FormulaVersion = Grouping.Version,
        Tolerance = tolerance,
        Stops = [.. plan.Stops.Select(s => StopResponse.Of(s, plan.Today))],
        NotPlaced = [.. plan.Unplaced.Select(UnplacedResponse.Of)],
    };
}

public sealed record StopResponse
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public Guid? SiteId { get; init; }

    public required DateOnly Date { get; init; }

    public required int StopsSaved { get; init; }

    /// <summary>The work of the items whose duration is known, in minutes.</summary>
    public required int KnownMinutes { get; init; }

    public required int ItemsOfUnknownDuration { get; init; }

    public required IReadOnlyList<StopItemResponse> Items { get; init; }

    internal static StopResponse Of(MachineStop s, DateOnly today) => new()
    {
        AssetId = s.Machine.AssetId,
        AssetCode = s.Machine.Code,
        SiteId = s.SiteId,
        Date = today.AddDays(s.Stop.InDays),
        StopsSaved = s.Stop.StopsSaved,
        KnownMinutes = s.Stop.KnownMinutes,
        ItemsOfUnknownDuration = s.Stop.ItemsOfUnknownDuration,
        Items = [.. s.Stop.Items.Select(i => StopItemResponse.Of(i, s.Candidates[i.Item.Key], today))],
    };
}

/// <summary>A task or a part on a stop: how early it would be done, and the share of its life given up.</summary>
public sealed record StopItemResponse
{
    /// <summary><c>task</c> or <c>part</c>.</summary>
    public required string Kind { get; init; }

    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required DateOnly DueDate { get; init; }

    public required int DaysEarly { get; init; }

    public decimal? SacrificedPercent { get; init; }

    public int? Minutes { get; init; }

    public Guid? WorkOrderId { get; init; }

    internal static StopItemResponse Of(PlacedItem placed, StopCandidate candidate, DateOnly today) => new()
    {
        Kind = candidate.Kind,
        Id = candidate.Id,
        Name = candidate.Name,
        DueDate = today.AddDays(candidate.DueInDays ?? 0),
        DaysEarly = placed.DaysEarly,
        SacrificedPercent = placed.SacrificedPercent,
        Minutes = candidate.Minutes,
        WorkOrderId = candidate.WorkOrder,
    };
}

public sealed record UnplacedResponse
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required string Kind { get; init; }

    public required Guid Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Why no date can be given.</summary>
    public string? Why { get; init; }

    internal static UnplacedResponse Of(Unplaced u) => new()
    {
        AssetId = u.Machine.AssetId,
        AssetCode = u.Machine.Code,
        Kind = u.Candidate.Kind,
        Id = u.Candidate.Id,
        Name = u.Candidate.Name,
        Why = u.Candidate.Why,
    };
}

/// <summary>The work orders the stop now holds, scheduled.</summary>
public sealed record AcceptedStopResponse(IReadOnlyList<AcceptedWorkResponse> WorkOrders);

public sealed record AcceptedWorkResponse(Guid Id, string Number);

/// <summary>Who a stop on a site may be planned for.</summary>
public sealed record StopMechanicsResponse(IReadOnlyList<StopMechanicResponse> People);

public sealed record StopMechanicResponse(string Subject, string Name);
