using System.Security.Claims;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Weighbridge.Api;

/// <summary>
/// Ticket numbering (ADR-0043): a desk reserves the next block of its site's numbers and reads its own numbering; the
/// company's administrator sets the policy for a desk with no number left, lists the blocks and voids what one has left.
/// </summary>
internal static class NumberingEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // The desk (an enrolled tablet or PC, signed request): its site comes from its device, never from the request.
        endpoints.MapPost("/number-blocks", ReserveAsync)
            .RequireDevice()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ReserveNumberBlock");

        endpoints.MapGet("/numbering/desk", DeskAsync)
            .RequireDevice()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetDeskNumbering");

        endpoints.MapGet("/numbering", SettingsAsync)
            .RequirePermission(WeighbridgePermissions.NumberingManage)
            .WithName("GetNumberingSettings");

        // Privileged changes: the policy has legal weight, voided numbers are never issued: a recent sign-in (step-up).
        endpoints.MapPut("/numbering", SetPolicyAsync)
            .RequirePermission(WeighbridgePermissions.NumberingManage)
            .RequireRecentSignIn()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetNumberingPolicy");

        // A single pass on the stored tare weighs nothing at the second pass: a privileged change too.
        endpoints.MapPut("/numbering/stored-tare", SetStoredTareAsync)
            .RequirePermission(WeighbridgePermissions.NumberingManage)
            .RequireRecentSignIn()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetStoredTarePolicy");

        endpoints.MapGet("/number-blocks", ListBlocksAsync)
            .RequirePermission(WeighbridgePermissions.NumberingManage)
            .WithName("ListNumberBlocks");

        endpoints.MapPost("/number-blocks/{blockId:guid}/void", VoidAsync)
            .RequirePermission(WeighbridgePermissions.NumberingManage)
            .RequireRecentSignIn()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("VoidNumberBlock");
    }

    private static async Task<Results<Created<NumberBlockResponse>, ProblemHttpResult>> ReserveAsync(
        ReserveBlockRequest? request, ClaimsPrincipal user, [FromServices] NumberingOperations numbering, CancellationToken cancellationToken)
    {
        var result = await numbering.ReserveAsync(DeviceCaller.From(user)!.Value, request?.Size, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/weighbridge/number-blocks/{result.Value.Id}", NumberBlockResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Ok<DeskNumberingResponse>> DeskAsync(ClaimsPrincipal user, [FromServices] NumberingOperations numbering, CancellationToken cancellationToken)
    {
        var desk = await numbering.DeskAsync(DeviceCaller.From(user)!.Value, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new DeskNumberingResponse(NumberingRules.PolicyCode(desk.Policy), [.. desk.Blocks.Select(NumberBlockResponse.From)], desk.StoredTareAllowed));
    }

    private static async Task<Ok<NumberingSettingsResponse>> SettingsAsync(
        HttpResponse response, [FromServices] NumberingOperations numbering, CancellationToken cancellationToken)
    {
        var settings = await numbering.SettingsAsync(cancellationToken).ConfigureAwait(false);
        response.SetETag(settings.Version);
        return TypedResults.Ok(NumberingSettingsResponse.From(settings));
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the form was filled from; a newer setting is a 409 (H-C1).</summary>
    private static async Task<Results<Ok<NumberingSettingsResponse>, ProblemHttpResult>> SetPolicyAsync(
        NumberingPolicyRequest request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] NumberingCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.Numbering.SetPolicyAsync(request.Policy, expected.Value, call.CancellationToken).ConfigureAwait(false);
        return Answer(result, call.Response);
    }

    /// <summary><c>If-Match</c> as for the policy; <c>allowed</c>: whether a desk may issue on a single pass with the stored tare.</summary>
    private static async Task<Results<Ok<NumberingSettingsResponse>, ProblemHttpResult>> SetStoredTareAsync(
        StoredTareRequest request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] NumberingCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.Numbering.SetStoredTareAsync(request.Allowed, expected.Value, call.CancellationToken).ConfigureAwait(false);
        return Answer(result, call.Response);
    }

    private static Results<Ok<NumberingSettingsResponse>, ProblemHttpResult> Answer(Result<NumberingSettings> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(NumberingSettingsResponse.From(result.Value));
    }

    /// <summary><c>siteId</c>, <c>deviceId</c>: one site or desk; <c>includeClosed</c>: used and voided blocks too. Newest first, at most 200.</summary>
    private static async Task<Ok<NumberBlockListResponse>> ListBlocksAsync(
        [FromServices] NumberingOperations numbering, [AsParameters] BlockListQuery query, CancellationToken cancellationToken)
    {
        var blocks = await numbering.BlocksAsync(new BlockFilter(query.SiteId, query.DeviceId), query.IncludeClosed ?? false, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new NumberBlockListResponse([.. blocks.Select(NumberBlockResponse.From)]));
    }

    private static async Task<Results<Ok<VoidRangeResponse>, ProblemHttpResult>> VoidAsync(
        Guid blockId, VoidBlockRequest request, [FromServices] NumberingOperations numbering, CancellationToken cancellationToken)
    {
        var result = await numbering.VoidAsync(new NumberBlockId(blockId), request.Reason, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(VoidRangeResponse.From(result.Value)) : result.Error.ToProblem();
    }
}

/// <summary>How many numbers the desk wants (1 to 500; default 50).</summary>
public sealed record ReserveBlockRequest(int? Size);

/// <summary><c>online_only</c> or <c>provisional_allowed</c>.</summary>
public sealed record NumberingPolicyRequest(string? Policy);

/// <summary>Whether a desk may issue a ticket on a single pass with the truck's registered tare (flagged <c>STORED_TARE</c>).</summary>
public sealed record StoredTareRequest(bool? Allowed);

/// <summary>Why the numbers a block has left are voided (1 to 200 characters).</summary>
public sealed record VoidBlockRequest(string? Reason);

/// <summary>A block of ticket numbers: <c>First</c> to <c>Last</c>; <c>Next</c> is the next to issue. <c>Status</c>: open, used or voided.</summary>
public sealed record NumberBlockResponse(
    Guid Id, Guid SiteId, Guid DeviceId, long First, long Last, long Next, string Status, DateTimeOffset ReservedAt, DateTimeOffset? ClosedAt)
{
    public static NumberBlockResponse From(NumberBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return new(block.Id.Value, block.SiteId, block.DeviceId, block.First, block.Last, block.Next, NumberingRules.StatusCode(block.Status), block.ReservedAt,
            block.ClosedAt);
    }
}

public sealed record NumberBlockListResponse(IReadOnlyList<NumberBlockResponse> Items);

/// <summary>
/// A desk's numbering: the company's policy (<c>online_only</c> or <c>provisional_allowed</c>), the desk's open blocks, and
/// whether a single pass on the stored tare is allowed.
/// </summary>
public sealed record DeskNumberingResponse(string Policy, IReadOnlyList<NumberBlockResponse> Blocks, bool StoredTareAllowed);

/// <summary>
/// The company's numbering policy, whether a single pass on the stored tare is allowed, and the settings version (sent
/// back as <c>If-Match</c>).
/// </summary>
public sealed record NumberingSettingsResponse(string Policy, bool StoredTareAllowed, string Version)
{
    public static NumberingSettingsResponse From(NumberingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(NumberingRules.PolicyCode(settings.Policy), settings.StoredTareAllowed, RecordVersionHttp.ETag(settings.Version));
    }
}

/// <summary>Numbers voided: <c>First</c> to <c>Last</c> of the block (its site is the block's), never issued.</summary>
public sealed record VoidRangeResponse(Guid BlockId, long First, long Last, string Reason)
{
    public static VoidRangeResponse From(VoidRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        return new(range.Block.Value, range.First, range.Last, range.Reason);
    }
}

/// <summary>What the host gives a settings handler: the numbering operations, the response (its <c>ETag</c>), the cancellation.</summary>
internal readonly record struct NumberingCall([property: FromServices] NumberingOperations Numbering, HttpResponse Response, CancellationToken CancellationToken);

/// <summary>Which blocks, as the query string names it: one site, one desk, and used or voided ones too (all optional).</summary>
internal readonly record struct BlockListQuery(
    [property: FromQuery(Name = "siteId")] Guid? SiteId,
    [property: FromQuery(Name = "deviceId")] Guid? DeviceId,
    [property: FromQuery(Name = "includeClosed")] bool? IncludeClosed);
