using Karry.BuildingBlocks.Api;
using Karry.Modules.Tenancy.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Karry.Modules.Tenancy.Api;

/// <summary>The caller's company with its settings (US-P1-TEN-04); <c>LogoUrl</c> is null without a logo.</summary>
public sealed record TenantResponse
{
    public required Guid Id { get; init; }

    public required string Slug { get; init; }

    public required string Name { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string LegalName { get; init; }

    public required string? PrimaryColour { get; init; }

    public required string Language { get; init; }

    public required string Currency { get; init; }

    public required string UnitSystem { get; init; }

    public required string TimeZone { get; init; }

    public required int FiscalYearStartMonth { get; init; }

    public required string? LogoUrl { get; init; }

    public required DateTimeOffset? SettingsChangedAt { get; init; }

    public required string Version { get; init; }

    public static TenantResponse From(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return new()
        {
            Id = tenant.Id.Value,
            Slug = tenant.Slug.Value,
            Name = tenant.Name,
            CreatedAt = tenant.CreatedAt,
            LegalName = tenant.LegalName,
            PrimaryColour = tenant.PrimaryColour,
            Language = tenant.Language,
            Currency = tenant.Currency,
            UnitSystem = tenant.UnitSystem.ToString().ToLowerInvariant(),
            TimeZone = tenant.TimeZone,
            FiscalYearStartMonth = tenant.FiscalYearStartMonth,
            LogoUrl = LogoAddress(tenant),
            SettingsChangedAt = tenant.SettingsChangedAt,
            Version = RecordVersionHttp.ETag(tenant.Version),
        };
    }

    /// <summary>Public address of the logo; the fingerprint in it changes with the image, so caches never show an old one.</summary>
    public static string? LogoAddress(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return tenant.LogoSha256 is { } sha ? $"/api/v1/tenancy/public/{tenant.Slug.Value}/logo?v={sha[..12]}" : null;
    }

    /// <summary>The company as the answer to a request, its version in the <c>ETag</c>.</summary>
    internal static Ok<TenantResponse> Answer(Tenant tenant, HttpResponse response)
    {
        response.SetETag(tenant.Version);
        return TypedResults.Ok(From(tenant));
    }
}
