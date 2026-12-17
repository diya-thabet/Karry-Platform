using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.AuthorizationTests;

/// <summary>
/// Every endpoint of the real host carries a reviewed authorization decision (ADR-0022, US-P1-IAM-05/06). The
/// middleware already refuses undeclared tenant endpoints at run time; this test names them at build time, and keeps
/// the list of "any member" and anonymous endpoints under review.
/// </summary>
[Trait("Story", "US-P1-IAM-06")]
public sealed class EndpointAuthorizationTests
{
    /// <summary>Endpoints every user of the tenant may call. Adding one is a security decision: give the reason.</summary>
    private static readonly Dictionary<string, string> AnyMember = new(StringComparer.Ordinal)
    {
        ["GetCurrentUser"] = "The caller's own profile only (looked up by the token's subject).",
        ["GetCurrentAccess"] = "The caller's own permission codes (which screens to show); the API still checks every call.",
        ["GetMyNotifications"] = "The caller's own notifications only (looked up by the token's subject); nobody reads another's (ADR-0039 §3).",
        ["MarkNotificationRead"] = "Marks one of the caller's own notifications read; another's is a 404.",
        ["SendFeedback"] = "Every person of a company may ask for help (US-P3-OPS-02); it only writes the caller's own message, limited per hour.",
        ["MarkAllNotificationsRead"] = "Marks the caller's own unread notifications read, nobody else's.",
        ["GetMyNotificationPreferences"] = "The caller's own channel choices only (looked up by the token's subject) (ADR-0039 §2).",
        ["GetPushKey"] = "The VAPID public key every browser subscribes with; it is public by design (RFC 8292) and only answered while push is on.",
        ["SubscribeToPush"] = "Subscribes the caller's own browser (an allowed push service only); the subscription alerts that person, nobody else.",
        ["UnsubscribeFromPush"] = "Removes the caller's own subscription of an endpoint; another person's is left alone.",
        ["SetMyNotificationPreference"] = "Changes one of the caller's own channel choices; nobody changes another's, and the in-app centre cannot be turned off.",
        ["GetMyFieldAccount"] = "About the caller only: whether their office account is linked to a field account and whether an unlinked one has their name (R-15 warning); names no other user.",
        ["GetCurrentTenant"] = "Name and branding of the caller's own company, shown in every app header.",
        ["GetCurrentEntitlements"] = "Plan code, state and feature codes of the caller's own company (which features to show or lock); the API checks every call.",
        ["GetCurrentFlags"] = "Feature flag values evaluated for the caller and their own company (which features to show); display only, the API checks every call.",
    };

    /// <summary>
    /// Endpoints for enrolled tablets (ADR-0028 §3): only a device-signed request reaches them (a person's token is refused),
    /// the device is bound to one tenant and one site. Adding one is a security decision: give the reason.
    /// </summary>
    private static readonly Dictionary<string, string> DeviceOnly = new(StringComparer.Ordinal)
    {
        ["GetOwnDevice"] = "The calling tablet's own record, status and settings (looked up by its device ID).",
        ["UnlockTablet"] = "A field user of the tablet's site checks their PIN online (server lockout, ledger event on lock).",
        ["GetDevicePushKey"] = "The VAPID public key the tablet's browser subscribes with (public by design), while push is on for its company.",
        ["SubscribeDeviceToPush"] = "Subscribes the calling tablet for its own site (an allowed push service only): it is alerted of the site's rejections.",
        ["UnsubscribeDeviceFromPush"] = "Removes the calling tablet's own subscriptions.",
        ["GetSyncChanges"] = "The reference data of the tablet's own site (its machines, the company's materials, its field users with verifiers keyed by this tablet).",
        ["UploadSyncBatch"] = "Commands signed by the tablet's own key, stored in its own sequence; a revoked tablet's are only quarantined.",
        ["PresignSyncBlob"] = "A pre-signed upload for the tablet's own content-addressed key (its tenant and device from the signed request, never the body), only for that checksum and type, for 15 minutes.",
        ["ReserveNumberBlock"] = "The next block of ticket numbers of the desk's own site (site and device from the signed request, never the body), under a row lock; idempotent (ADR-0043).",
        ["GetDeskNumbering"] = "The company's numbering policy and stored-tare setting, and the calling desk's own open blocks.",
        ["GetDeskDay"] = "The day of the desk's own site (the site from the signed request, never the query): the server's totals and their hash, and its close once closed (ADR-0051 §6).",
    };

    /// <summary>Endpoints without a tenant: anonymous or for platform operators only.</summary>
    private static readonly Dictionary<string, string> WithoutTenant = new(StringComparer.Ordinal)
    {
        ["ProvisionTenant"] = "Platform operators only (policy platform-operator).",
        ["ListTenants"] = "Platform operators only (policy platform-operator): the operator console's tenant list; each tenant is summarized under its own tenant context (ADR-0029 §3).",
        ["ListPlans"] = "Platform operators only (policy platform-operator): the plan catalogue is platform data.",
        ["GetPlanVersions"] = "Platform operators only (policy platform-operator): the plan catalogue is platform data.",
        ["PublishPlan"] = "Platform operators only (policy platform-operator): the plan catalogue is platform data.",
        ["GetTenantSubscription"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["ChangeTenantSubscription"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["ActOnTenantSubscription"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["ListTenantInvoices"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["RecordTenantInvoice"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["PayTenantInvoice"] = "Platform operators only (policy platform-operator): a tenant's subscription and invoices, managed by Karry staff.",
        ["ListUpgradeLeads"] = "Platform operators only (policy platform-operator): upgrade requests are Karry sales' leads (US-P4-GRW-01 AC2).",
        ["CloseUpgradeRequest"] = "Platform operators only (policy platform-operator): upgrade requests are Karry sales' leads (US-P4-GRW-01 AC2).",
        ["ListFlags"] = "Platform operators only (policy platform-operator): flag values platform-wide and per tenant, set by Karry staff (ADR-0019).",
        ["SetPlatformFlag"] = "Platform operators only (policy platform-operator): flag values platform-wide and per tenant, set by Karry staff (ADR-0019).",
        ["ListTenantFlags"] = "Platform operators only (policy platform-operator): flag values platform-wide and per tenant, set by Karry staff (ADR-0019).",
        ["SetTenantFlag"] = "Platform operators only (policy platform-operator): flag values platform-wide and per tenant, set by Karry staff (ADR-0019).",
        ["ListTenantSupportSessions"] = "Platform operators only (policy platform-operator): a company's support sessions, read under that company's tenant context (ADR-0029 §4).",
        ["StartSupportSession"] = "Platform operators only (policy platform-operator): opens a read-only support session with the company's single-use code or a written break-glass reason (alert, e-mail); ledgered in the company's ledger (ADR-0029 §4).",
        ["EndTenantSupportSession"] = "Platform operators only (policy platform-operator): ends the operator's own support session; ledgered in the company's ledger (ADR-0029 §4).",
        ["GetTenantBranding"] = "Anonymous login branding (threat model R-07).",
        ["GetTenantLogo"] = "Anonymous login branding (threat model R-07): the company logo, an image only (type read from the content, nosniff).",
        ["AcceptInvitation"] = "Anonymous: the single-use invitation token is the credential and names the tenant.",
        ["EnrollDevice"] = "Anonymous: the single-use 15-minute enrollment code is the credential, looked up only under the company the slug names (ADR-0028).",
        ["ReportMessageStatus"] = "Anonymous provider callback (ADR-0049 §3): the HMAC of the body with the shared secret is the credential, closed (404) without a secret; it only moves a sent message to delivered or failed and answers nothing about it.",
        ["VerifyDocument"] = "Anonymous public verification (ADR-0040 §4): the 128-bit token from the QR's fragment is the credential; every miss is the same 404 after the same work, limited per address; no name and no company ID in the answer.",
    };

    [Fact]
    public void Every_tenant_endpoint_requires_a_declared_permission_or_is_a_reviewed_any_member_endpoint()
    {
        using var factory = new HostFactory();
        var catalog = factory.Services.GetRequiredService<AuthorizationCatalog>();
        var endpoints = ModuleEndpoints(factory).Select(EndpointFacts.Of).ToList();

        endpoints.SelectMany(e => ProblemsOf(e, catalog)).Should().BeEmpty();
        endpoints.Select(e => e.Name).Should().Contain(AnyMember.Keys.Concat(WithoutTenant.Keys).Concat(DeviceOnly.Keys),
            "a stale review entry suggests a review that did not happen");
    }

    /// <summary>What the checks read from an endpoint's metadata.</summary>
    private sealed record EndpointFacts(RouteEndpoint Endpoint, string Name, IReadOnlyList<PermissionRequirement> Permissions, bool AnyMember)
    {
        public static EndpointFacts Of(RouteEndpoint endpoint) =>
            new(endpoint, endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint.DisplayName ?? "?",
                endpoint.Metadata.GetOrderedMetadata<PermissionRequirement>(), endpoint.Metadata.GetMetadata<AnyTenantMember>() is not null);

        public bool Has<TMetadata>()
            where TMetadata : class => Endpoint.Metadata.GetMetadata<TMetadata>() is not null;
    }

    /// <summary>An endpoint without a tenant or for devices must be reviewed; any other is checked as a tenant endpoint.</summary>
    private static IEnumerable<string> ProblemsOf(EndpointFacts endpoint, AuthorizationCatalog catalog)
    {
        if (endpoint.Has<AllowWithoutTenant>())
        {
            return WithoutTenant.ContainsKey(endpoint.Name) ? [] : [$"{endpoint.Name} works without a tenant but is not in the reviewed list."];
        }

        if (endpoint.Has<DeviceEndpoint>())
        {
            var reviewed = DeviceOnly.ContainsKey(endpoint.Name) && endpoint.Permissions.Count == 0;
            return reviewed && !endpoint.AnyMember ? [] : [$"{endpoint.Name} is a device endpoint but is not in the reviewed list (or also names permissions)."];
        }

        return TenantProblems(endpoint, catalog);
    }

    /// <summary>A tenant endpoint names declared permissions, or is a reviewed any-member endpoint; it never allows anonymous callers.</summary>
    private static IEnumerable<string> TenantProblems(EndpointFacts endpoint, AuthorizationCatalog catalog)
    {
        var name = endpoint.Name;
        if (endpoint.Permissions.Count == 0 && !endpoint.AnyMember)
        {
            yield return $"{name} declares no permission (it is refused at run time).";
        }

        var reviewedAnyMember = AnyMember.ContainsKey(name) && endpoint.Permissions.Count == 0;
        if (endpoint.AnyMember && !reviewedAnyMember)
        {
            yield return $"{name} is open to any member but is not in the reviewed list (or also names permissions).";
        }

        foreach (var undeclared in endpoint.Permissions.Where(p => catalog.Permission(p.Permission) is null))
        {
            yield return $"{name} requires undeclared permission {undeclared.Permission}.";
        }

        if (endpoint.Has<IAllowAnonymous>())
        {
            yield return $"{name} allows anonymous callers but requires a tenant.";
        }
    }

    private static IEnumerable<RouteEndpoint> ModuleEndpoints(HostFactory factory) =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true);
}
