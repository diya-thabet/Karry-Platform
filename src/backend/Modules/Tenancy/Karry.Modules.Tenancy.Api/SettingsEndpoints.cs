using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Tenancy.Api;

/// <summary>The company's settings and logo (US-P1-TEN-04), under <c>/api/v1/tenancy/settings</c>.</summary>
internal static class SettingsEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // The company's settings (US-P1-TEN-04): a full replacement, audited, seen by every member at their next read.
        endpoints.MapPut("/settings", UpdateSettingsAsync)
            .RequirePermission(TenancyPermissions.SettingsManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags(nameof(TenancyModule))
            .WithName("UpdateTenantSettings");

        // The logo as the request body (PNG, JPEG or WebP, at most 256 KB); its type is read from the content.
        endpoints.MapPut("/settings/logo", SetLogoAsync)
            .RequirePermission(TenancyPermissions.SettingsManage)
            .Accepts<IFormFile>("image/png", "image/jpeg", "image/webp")
            .WithMaxBody(2L * TenantLogo.MaxBytes)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags(nameof(TenancyModule))
            .WithName("SetTenantLogo");

        endpoints.MapDelete("/settings/logo", RemoveLogoAsync)
            .RequirePermission(TenancyPermissions.SettingsManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags(nameof(TenancyModule))
            .WithName("RemoveTenantLogo");
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the form was filled from; newer settings are a 409 (H-C1).</summary>
    private static async Task<Results<Ok<TenantResponse>, ProblemHttpResult>> UpdateSettingsAsync(
        UpdateTenantSettings request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] SettingsCall call, CancellationToken cancellationToken)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var change = new SettingsChange(request, call.Actor) { ExpectedVersion = expected.Value };
        return call.Answer(await call.Settings.UpdateAsync(call.Company, change, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Results<Ok<TenantResponse>, ProblemHttpResult>> SetLogoAsync(
        HttpRequest request, [AsParameters] SettingsCall call, CancellationToken cancellationToken)
    {
        var content = await ReadLogoAsync(request.Body, cancellationToken).ConfigureAwait(false);
        return call.Answer(await call.Settings.SetLogoAsync(call.Company, content, call.Actor, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Results<Ok<TenantResponse>, ProblemHttpResult>> RemoveLogoAsync([AsParameters] SettingsCall call, CancellationToken cancellationToken) =>
        call.Answer(await call.Settings.RemoveLogoAsync(call.Company, call.Actor, cancellationToken).ConfigureAwait(false));

    private static async Task<ReadOnlyMemory<byte>> ReadLogoAsync(Stream body, CancellationToken cancellationToken)
    {
        // One byte more than allowed is enough to refuse; a larger body is never read into memory.
        var buffer = new byte[TenantLogo.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            length += read;
        }

        return buffer.AsMemory(0, length);
    }
}

/// <summary>What the host gives a settings handler: the request's context (the caller, the answer's <c>ETag</c>), their company and the operations.</summary>
internal readonly record struct SettingsCall(
    HttpContext Context, [property: FromServices] ITenantContext Tenant, [property: FromServices] TenantSettingsOperations Settings)
{
    internal string? Actor => Context.User.FindFirst("sub")?.Value;

    internal TenantId Company => Tenant.Current ?? throw new InvalidOperationException("Tenant-scoped endpoint reached without a tenant.");

    internal Results<Ok<TenantResponse>, ProblemHttpResult> Answer(Result<Tenant> result) =>
        result.IsSuccess ? TenantResponse.Answer(result.Value, Context.Response) : result.Error.ToProblem();
}
