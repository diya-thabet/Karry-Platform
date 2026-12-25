using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Domain;
using Karry.Modules.Integrity.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Integrity.Api;

/// <summary>
/// Integrity (ADR-0036): the flags the rules of the other modules raise, opened and closed over time, never deleted.
/// Routes under <c>/api/v1/integrity</c>.
/// </summary>
public sealed class IntegrityModule : IModule
{
    public string Name => "integrity";

    public IReadOnlyList<PermissionDefinition> Permissions => IntegrityPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddIntegrityInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/flags", SearchFlagsAsync)
            .RequirePermission(IntegrityPermissions.FlagsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SearchIntegrityFlags");

        endpoints.MapPost("/flags/{flagId:guid}/settle", ProposeSettlementAsync)
            .RequirePermission(IntegrityPermissions.FlagsSettle)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ProposeIntegrityFlagSettlement");

        endpoints.MapPost("/flags/{flagId:guid}/settlement/approve", ConfirmSettlementAsync)
            .RequirePermission(IntegrityPermissions.FlagsSettle)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ApproveIntegrityFlagSettlement");

        endpoints.MapPost("/flags/{flagId:guid}/settlement/decline", DeclineSettlementAsync)
            .RequirePermission(IntegrityPermissions.FlagsSettle)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DeclineIntegrityFlagSettlement");

        CaseEndpoints.Map(endpoints);
        DashboardEndpoints.Map(endpoints);

        // Everyone who reads flags may see the thresholds that raised them.
        endpoints.MapGet("/rules", ListRulesAsync)
            .RequirePermission(IntegrityPermissions.FlagsRead)
            .WithName("ListIntegrityRules");

        endpoints.MapPut("/rules/{rule}", SetRuleAsync)
            .RequirePermission(IntegrityPermissions.RulesManage)
            .RequireRecentSignIn()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetIntegrityRule");
    }

    /// <summary>Every rule of the catalogue as the company runs it: switched on, thresholds with their range and unit.</summary>
    private static async Task<Ok<RuleListResponse>> ListRulesAsync([FromServices] RuleSettingOperations rules, CancellationToken cancellationToken) =>
        TypedResults.Ok(new RuleListResponse([.. (await rules.ListAsync(cancellationToken).ConfigureAwait(false)).Select(RuleResponse.From)]));

    /// <summary>
    /// Switches a rule on or off and sets its thresholds (a threshold not named keeps its value). A security rule cannot
    /// be switched off. <c>If-Match</c>: the rule's <c>version</c> the form was filled from (<c>"0"</c>: the defaults); a
    /// newer one is a 409 (H-C1).
    /// </summary>
    private static async Task<Results<Ok<RuleResponse>, ProblemHttpResult>> SetRuleAsync([AsParameters] RuleCall call, RuleSettingsInput request)
    {
        var expected = RecordVersionHttp.Expected(call.IfMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.Rules.SetAsync(call.Rule, request, expected.Value, call.CancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        call.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(RuleResponse.From(result.Value));
    }

    /// <summary>
    /// Settles an open continuity gap (RULE-FO-01) with a reason code and what happened (US-P2-FO-08); another person
    /// approves it. <c>unexplained</c> raises RULE-FO-11 at once; <c>data_entry_error</c> is refused: the entry is
    /// corrected instead. Recent sign-in; <c>If-Match</c>: the flag's <c>version</c>.
    /// </summary>
    private static Task<Results<Ok<IntegrityFlagResponse>, ProblemHttpResult>> ProposeSettlementAsync([AsParameters] SettlementCall call, SettlementInput request) =>
        SettleAsync(call, seen => call.Settlements.ProposeAsync(seen, request, call.CancellationToken));

    /// <summary>Approves another person's settlement: the gap closes as <c>settled:&lt;reason&gt;</c> and is never raised again. Recent sign-in.</summary>
    private static Task<Results<Ok<IntegrityFlagResponse>, ProblemHttpResult>> ConfirmSettlementAsync([AsParameters] SettlementCall call) =>
        SettleAsync(call, seen => call.Settlements.ConfirmAsync(seen, call.CancellationToken));

    /// <summary>Declines (or, by its proposer, withdraws) a settlement: the gap stays open.</summary>
    private static Task<Results<Ok<IntegrityFlagResponse>, ProblemHttpResult>> DeclineSettlementAsync([AsParameters] SettlementCall call, SettlementDeclineInput request) =>
        SettleAsync(call, seen => call.Settlements.DeclineAsync(seen, request, call.CancellationToken));

    /// <summary>One step of a settlement on the flag as the caller saw it; the answer carries its new version (<c>ETag</c>).</summary>
    private static async Task<Results<Ok<IntegrityFlagResponse>, ProblemHttpResult>> SettleAsync(SettlementCall call, Func<SeenFlag, Task<Result<IntegrityFlag>>> step)
    {
        var seen = call.Seen();
        var result = seen.IsSuccess ? await step(seen.Value).ConfigureAwait(false) : seen.Error;
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        call.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(IntegrityFlagResponse.From(result.Value));
    }

    /// <summary>
    /// Flags of the caller's sites, newest first: <c>status</c> open (default), closed or all; by site, rule or subject;
    /// <c>cursor</c> is the last flag ID of the previous page.
    /// </summary>
    private static async Task<Results<Ok<IntegrityFlagListResponse>, ProblemHttpResult>> SearchFlagsAsync(
        [AsParameters] FlagSearchCall call, [FromServices] FlagReading flags, CancellationToken cancellationToken)
    {
        var result = await flags.SearchAsync(call.Search(), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new IntegrityFlagListResponse([.. result.Value.Items.Select(IntegrityFlagResponse.From)], result.Value.NextCursor))
            : result.Error.ToProblem();
    }
}
