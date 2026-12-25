using System.Net.Http.Json;
using System.Text.Json;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Infrastructure;
using Karry.Modules.Identity.Tests.Realm;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Tests.Adapters;

/// <summary>The Keycloak admin adapter against the repository realm: every operation is idempotent, as the handlers assume.</summary>
[Trait("Story", "US-P1-IAM-03")]
public sealed class KeycloakIdentityProviderTests(KeycloakFixture keycloak) : IClassFixture<KeycloakFixture>, IDisposable
{
    private readonly Adapter adapter = new(keycloak);

    private KeycloakIdentityProvider Accounts => adapter.Accounts;

    /// <summary>The Keycloak adapter as a host wires it: one connection, the accounts and the demo operators.</summary>
    private sealed class Adapter : IDisposable
    {
        private readonly KeycloakAdminApi api;

        public Adapter(KeycloakFixture keycloak, HttpMessageHandler? handler = null)
        {
            api = new KeycloakAdminApi(
                handler is null ? new HttpClient() : new HttpClient(handler),
                Options.Create(new KeycloakOptions { BaseUrl = keycloak.Server.BaseUrl, ClientSecret = KeycloakServer.IdentityClientSecret }),
                TimeProvider.System);
            Accounts = new KeycloakIdentityProvider(api, new KeycloakAppAddresses(api),
                Options.Create(new IdentityOptions { PortalOrigin = "https://{slug}.karry.test", FieldOrigin = "https://{slug}.field.karry.test" }));
            Operators = new KeycloakOperatorAccounts(api, Accounts);
        }

        public KeycloakIdentityProvider Accounts { get; }

        public KeycloakOperatorAccounts Operators { get; }

        public void Dispose() => api.Dispose();
    }

    /// <summary>Waits before every write, so read-modify-writes that are not serialized always overlap.</summary>
    private sealed class SlowWrites() : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Put)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
            }

            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => adapter.Dispose();

    [Fact]
    [Trait("Story", "US-P1-TEN-01")]
    public async Task Tenant_setup_creates_one_organization_and_registers_the_portal_address_once()
    {
        var tenant = new TenantId(Guid.CreateVersion7());
        var slug = $"kc-{Guid.NewGuid():N}"[..16];

        await Accounts.EnsureTenantAsync(tenant, slug, "Carrière Keycloak", Ct);
        await Accounts.EnsureTenantAsync(tenant, slug, "Carrière Keycloak", Ct);

        var organizations = await JsonAsync($"organizations?q=tenant_id:{tenant}");
        organizations.GetArrayLength().Should().Be(1);
        organizations[0].GetProperty("alias").GetString().Should().Be(slug);
        organizations[0].GetProperty("name").GetString().Should().Be($"Carrière Keycloak ({slug})", "organization names are unique per realm");
        var portal = (await JsonAsync("clients?clientId=karry-portal"))[0];
        Strings(portal, "redirectUris").Count(r => r == $"https://{slug}.karry.test/*").Should().Be(1);
        Strings(portal, "webOrigins").Should().Contain($"https://{slug}.karry.test");
        portal.GetProperty("attributes").GetProperty("post.logout.redirect.uris").GetString().Should().Contain($"https://{slug}.karry.test/*");
        Strings(portal, "redirectUris").Should().Contain("http://localhost:5173/*", "existing addresses are kept");
    }

    [Fact]
    public async Task Concurrent_tenant_setups_lose_no_redirect_uri()
    {
        var slugs = Enumerable.Range(0, 4).Select(_ => $"kc-{Guid.NewGuid():N}"[..16]).ToList();

        await Task.WhenAll(slugs.Select(slug => Accounts.EnsureTenantAsync(new TenantId(Guid.CreateVersion7()), slug, slug, Ct)));

        var redirects = Strings((await JsonAsync("clients?clientId=karry-portal"))[0], "redirectUris");
        redirects.Should().Contain(slugs.Select(s => $"https://{s}.karry.test/*"), "a read-modify-write lost to another one is retried");
    }

    [Fact]
    public async Task Concurrent_tenant_setups_through_separate_adapters_lose_no_redirect_uri()
    {
        // Several adapters at once, as hosts and test classes sharing one Keycloak build them: each read-modify-write of
        // the portal client waits for the others, or a later one drops an address an earlier one had checked.
        var slugs = Enumerable.Range(0, 6).Select(_ => $"kc-{Guid.NewGuid():N}"[..16]).ToList();
        var adapters = slugs.Select(_ => new Adapter(keycloak, new SlowWrites())).ToList();
        try
        {
            await Task.WhenAll(slugs.Zip(adapters).Select(p => p.Second.Accounts.EnsureTenantAsync(new TenantId(Guid.CreateVersion7()), p.First, p.First, Ct)));
        }
        finally
        {
            adapters.ForEach(a => a.Dispose());
        }

        var redirects = Strings((await JsonAsync("clients?clientId=karry-portal"))[0], "redirectUris");
        redirects.Should().Contain(slugs.Select(s => $"https://{s}.karry.test/*"));
    }

    [Fact]
    public async Task An_account_left_disabled_by_a_failed_invitation_is_adopted_but_an_active_one_is_a_conflict()
    {
        var tenant = new TenantId(Guid.CreateVersion7());
        var account = new NewAccount(tenant, $"adopt-{Guid.NewGuid():N}@example.test", null, "Ada", "Opted", MfaRequired: false);

        var first = await Accounts.CreateAccountAsync(account, Ct);
        var retry = await Accounts.CreateAccountAsync(account, Ct);
        var otherTenant = await Accounts.CreateAccountAsync(account with { Tenant = new TenantId(Guid.CreateVersion7()) }, Ct);
        await Accounts.ActivateAsync(first.Value, "correct-horse-battery-staple", Ct);
        var afterActivation = await Accounts.CreateAccountAsync(account, Ct);

        retry.Value.Should().Be(first.Value, "the same tenant's disabled account is reused");
        otherTenant.Error!.Code.Should().Be("identity.account_exists", "never take over another tenant's account");
        afterActivation.Error!.Code.Should().Be("identity.account_exists");
    }

    [Fact]
    [Trait("Story", "US-P1-IAM-02")]
    public async Task Privileged_accounts_get_the_mfa_role_and_weak_passwords_are_refused_by_the_realm_policy()
    {
        var account = new NewAccount(new TenantId(Guid.CreateVersion7()), $"mfa-{Guid.NewGuid():N}@example.test", null, "Fin", "Ance", MfaRequired: true);
        var subject = (await Accounts.CreateAccountAsync(account, Ct)).Value;

        var weak = await Accounts.ActivateAsync(subject, "password", Ct);

        weak.Error!.Code.Should().Be("identity.password_rejected");
        (await JsonAsync($"users/{subject}")).GetProperty("enabled").GetBoolean().Should().BeFalse("a refused password enables nothing");
        (await JsonAsync($"users/{subject}/role-mappings/realm")).EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Contain("mfa-required");
    }

    [Fact]
    [Trait("Story", "US-P1-OPS-03")]
    public async Task A_demo_operator_has_no_company_needs_a_second_factor_and_is_created_once()
    {
        var email = $"ops-{Guid.NewGuid():N}@karry.test";

        var subject = await adapter.Operators.EnsureOperatorAsync(new DemoOperator(email, "Demo", "Operator", "correct-horse-battery-staple"), Ct);
        var again = await adapter.Operators.EnsureOperatorAsync(new DemoOperator(email, "Demo", "Operator", "correct-horse-battery-staple"), Ct);

        again.Should().Be(subject);
        var user = await JsonAsync($"users/{subject}");
        user.GetProperty("enabled").GetBoolean().Should().BeTrue();
        Strings(user.GetProperty("attributes"), "platform_role").Should().Equal("operator");
        user.GetProperty("attributes").TryGetProperty("tenant_id", out _).Should().BeFalse("an operator belongs to no company");
        (await JsonAsync($"users/{subject}/role-mappings/realm")).EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Contain("mfa-required");

        var member = new NewAccount(new TenantId(Guid.CreateVersion7()), $"member-{Guid.NewGuid():N}@karry.test", null, "Com", "Pany", false);
        await Accounts.CreateAccountAsync(member, Ct);
        var takeOver = () => adapter.Operators.EnsureOperatorAsync(new DemoOperator(member.Username, "Demo", "Operator", "correct-horse-battery-staple"), Ct);
        await takeOver.Should().ThrowAsync<InvalidOperationException>("a company's account is never turned into an operator");
    }

    [Fact]
    public async Task Disabling_twice_or_an_unknown_account_is_harmless()
    {
        var subject = (await Accounts.CreateAccountAsync(
            new NewAccount(new TenantId(Guid.CreateVersion7()), $"off-{Guid.NewGuid():N}@example.test", null, "Le", "Aver", false), Ct)).Value;

        await Accounts.DisableAndSignOutAsync(subject, Ct);
        await Accounts.DisableAndSignOutAsync(subject, Ct);
        await Accounts.DisableAndSignOutAsync(Guid.NewGuid().ToString(), Ct);

        (await JsonAsync($"users/{subject}")).GetProperty("enabled").GetBoolean().Should().BeFalse();
    }

    private static List<string> Strings(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(e => e.GetString()!)];

    private async Task<JsonElement> JsonAsync(string path)
    {
        using var response = await keycloak.Server.AdminAsync(HttpMethod.Get, path, cancellationToken: Ct);
        return await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
