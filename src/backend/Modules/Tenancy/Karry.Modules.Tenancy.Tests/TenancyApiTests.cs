using System.Diagnostics;
using System.Net;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Tenancy.Tests;

[Trait("Story", "US-P1-TEN-01")]
public sealed class TenancyApiTests(TenancyHost host) : IClassFixture<TenancyHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P1-TEN-006")]
    public async Task Provisioning_twice_with_the_same_request_creates_one_tenant_in_under_30_seconds()
    {
        var slug = UniqueSlug();
        var watch = Stopwatch.StartNew();

        var first = await SendAsync(Provision(slug, "Carrière de Sfax"));
        var second = await SendAsync(Provision(slug, "Carrière de Sfax"));
        watch.Stop();

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.OK, "the same slug and name again is the same tenant, not an error");
        (await IdOf(second)).Should().Be(await IdOf(first));
        (await CountAsync($"SELECT count(*) FROM tenancy.tenants WHERE slug = '{slug}'")).Should().Be(1);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    [Trait("TestCase", "TC-P1-TEN-006")]
    public async Task Concurrent_provisioning_of_one_slug_creates_exactly_one_tenant()
    {
        var slug = UniqueSlug();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendAsync(Provision(slug, "Carrière Concurrente"))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.OK);
        (await Task.WhenAll(responses.Select(IdOf))).Distinct().Should().ContainSingle();
        (await CountAsync($"SELECT count(*) FROM tenancy.tenants WHERE slug = '{slug}'")).Should().Be(1);
    }

    [Fact]
    public async Task A_retry_with_the_same_idempotency_key_replays_the_first_response()
    {
        var slug = UniqueSlug();
        var key = Guid.NewGuid().ToString();

        var first = await SendAsync(Provision(slug, "Carrière Rejouée") with { IdempotencyKey = key });
        var retry = await SendAsync(Provision(slug, "Carrière Rejouée") with { IdempotencyKey = key });

        retry.StatusCode.Should().Be(HttpStatusCode.Created, "the stored first response is replayed");
        retry.Headers.GetValues(IdempotencyOptions.ReplayedHeaderName).Should().Equal("true");
        (await IdOf(retry)).Should().Be(await IdOf(first));
    }

    [Fact]
    public async Task A_slug_of_another_company_is_a_conflict()
    {
        var slug = UniqueSlug();
        await SendAsync(Provision(slug, "Première Carrière"));

        var response = await SendAsync(Provision(slug, "Autre Carrière"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.CodeAsync(Ct)).Should().Be("tenant.slug_taken");
    }

    [Theory]
    [InlineData("ab", "tenant.slug_invalid")]
    [InlineData("admin", "tenant.slug_reserved")]
    [InlineData("xn--80ak6aa92e", "tenant.slug_invalid")]
    public async Task An_invalid_or_reserved_slug_is_refused(string slug, string code)
    {
        var response = await SendAsync(Provision(slug, "Une Carrière"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.CodeAsync(Ct)).Should().Be(code);
    }

    [Fact]
    public async Task Only_platform_operators_provision_tenants()
    {
        var asTenantUser = await SendAsync(Provision(UniqueSlug(), "Une Carrière") with { Token = TestTokens.ForTenant(Guid.CreateVersion7()) });
        var anonymous = await SendAsync(Provision(UniqueSlug(), "Une Carrière") with { Token = string.Empty });

        asTenantUser.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Provisioning_records_the_tenant_provisioned_event_in_the_same_transaction()
    {
        var slug = UniqueSlug();
        var id = await IdOf(await SendAsync(Provision(slug, "Carrière Événement")));

        (await CountAsync($"SELECT count(*) FROM tenancy.outbox_messages WHERE type = 'tenancy.tenant_provisioned.v1' AND payload->>'tenantId' = '{id}'"))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-01")]
    public async Task Provisioning_opens_the_new_tenants_audit_ledger_with_entry_one()
    {
        var id = await IdOf(await SendAsync(Provision(UniqueSlug(), "Carrière Registre")));

        (await CountAsync($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{id}' AND seq = 1 AND event_type = 'tenancy.tenant_provisioned.v1'"))
            .Should().Be(1, "the operator has no tenant context, yet the entry lands in the new tenant's chain");
    }

    [Fact]
    public async Task Without_the_identity_module_an_administrator_invitation_is_reported_unavailable_and_the_tenant_still_exists()
    {
        var slug = UniqueSlug();
        var response = await SendAsync(Provision(new { slug, name = "Carrière Sans Identité", admin = new { firstName = "A", lastName = "B", email = "a@example.test" } }));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var invitation = (await response.JsonAsync(Ct)).GetProperty("adminInvitation");
        invitation.GetProperty("invited").GetBoolean().Should().BeFalse();
        invitation.GetProperty("error").GetString().Should().Be("identity.unavailable");
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("")]
    public async Task An_invalid_administrator_email_is_rejected_before_anything_is_created(string email)
    {
        var slug = UniqueSlug();
        var response = await SendAsync(Provision(new { slug, name = "Carrière Courriel", admin = new { firstName = "A", lastName = "B", email } }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CountAsync($"SELECT count(*) FROM tenancy.tenants WHERE slug = '{slug}'")).Should().Be(0);
    }

    [Fact]
    public async Task The_public_branding_of_a_company_is_readable_before_sign_in()
    {
        var slug = UniqueSlug();
        await SendAsync(Provision(slug, "Carrière Publique"));

        var known = await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{slug}", UriKind.Relative), Ct);
        var unknown = await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{UniqueSlug()}", UriKind.Relative), Ct);

        known.StatusCode.Should().Be(HttpStatusCode.OK);
        (await known.JsonAsync(Ct)).GetProperty("name").GetString().Should().Be("Carrière Publique");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Story", "US-P1-IAM-01")]
    public async Task Only_the_public_branding_is_readable_from_another_origin()
    {
        var slug = UniqueSlug();
        await SendAsync(Provision(slug, "Carrière Origine"));
        const string LoginPage = "https://auth.karry.test";

        using var branding = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/v1/tenancy/public/{slug}", UriKind.Relative));
        branding.Headers.Add("Origin", LoginPage);
        using var preflight = new HttpRequestMessage(HttpMethod.Options, new Uri($"/api/v1/tenancy/public/{slug}", UriKind.Relative));
        preflight.Headers.Add("Origin", LoginPage);
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        using var current = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/tenancy/current", UriKind.Relative));
        current.Headers.Add("Origin", LoginPage);

        var brandingResponse = await host.Client.SendAsync(branding, Ct);
        var preflightResponse = await host.Client.SendAsync(preflight, Ct);
        var currentResponse = await host.Client.SendAsync(current, Ct);

        brandingResponse.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        brandingResponse.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse("never with cookies or tokens");
        preflightResponse.Headers.GetValues("Access-Control-Allow-Methods").Should().Equal("GET");
        currentResponse.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse("tenant data is same-origin only");
    }

    [Fact]
    [Trait("TestCase", "TC-P1-TEN-009")]
    public async Task A_token_works_on_its_own_company_address_and_is_refused_on_another()
    {
        var slugA = UniqueSlug();
        var slugB = UniqueSlug();
        var tenantA = await IdOf(await SendAsync(Provision(slugA, "Carrière Adresse A")));
        await SendAsync(Provision(slugB, "Carrière Adresse B"));
        var tokenA = TestTokens.ForTenant(tenantA);

        var onOwnAddress = await SendAsync(Current with { Token = tokenA, Address = $"{slugA}.{TenancyHost.BaseDomain}" });
        var onOtherAddress = await SendAsync(Current with { Token = tokenA, Address = $"{slugB}.{TenancyHost.BaseDomain}" });
        var onUnknownAddress = await SendAsync(Current with { Token = tokenA, Address = $"{UniqueSlug()}.{TenancyHost.BaseDomain}" });
        var onPlatformAddress = await SendAsync(Current with { Token = tokenA, Address = $"api.{TenancyHost.BaseDomain}" });

        onOwnAddress.StatusCode.Should().Be(HttpStatusCode.OK);
        (await onOwnAddress.JsonAsync(Ct)).GetProperty("slug").GetString().Should().Be(slugA);
        onOtherAddress.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await onOtherAddress.CodeAsync(Ct)).Should().Be("tenant.host_mismatch");
        onUnknownAddress.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        onPlatformAddress.StatusCode.Should().Be(HttpStatusCode.OK, "api.<domain> is a platform address, not a tenant's");
    }

    [Fact]
    public async Task The_current_company_is_the_tokens_tenant()
    {
        var slug = UniqueSlug();
        var id = await IdOf(await SendAsync(Provision(slug, "Carrière Courante")));

        var response = await SendAsync(Current with { Token = TestTokens.ForTenant(id) });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.JsonAsync(Ct)).GetProperty("id").GetGuid().Should().Be(id);
    }

    private static string UniqueSlug() => $"t-{Guid.NewGuid():N}"[..20];

    private static readonly ApiCall Current = ApiCall.Get("/api/v1/tenancy/current");

    private static ApiCall Provision(string slug, string name) => Provision(new { slug, name });

    /// <summary>Asked by a platform operator, as provisioning always is.</summary>
    private static ApiCall Provision(object company) => ApiCall.Post("/api/v1/tenancy/tenants", company) with { Token = TestTokens.ForPlatformOperator() };

    private Task<HttpResponseMessage> SendAsync(ApiCall call) => host.Client.SendAsync(call, Ct);

    private static async Task<Guid> IdOf(HttpResponseMessage response) => (await response.JsonAsync(Ct)).GetProperty("id").GetGuid();

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
