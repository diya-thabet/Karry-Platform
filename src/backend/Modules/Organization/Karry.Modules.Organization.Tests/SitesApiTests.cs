using System.Net;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Organization.Tests.OrganizationCalls;

namespace Karry.Modules.Organization.Tests;

/// <summary>
/// Sites over HTTP (US-P1-ORG-01): created, changed, archived and restored by an administrator, in the company's
/// ledger, stored as PostGIS geometry; a site role sees only its sites; the site limit follows the soft-limit rules.
/// </summary>
[Trait("Story", "US-P1-ORG-01")]
public sealed class SitesApiTests(OrganizationHost host) : IClassFixture<OrganizationHost>
{
    private static readonly double[][] Square =
    [
        [10.0000, 36.8000], [10.0112, 36.8000], [10.0112, 36.8090], [10.0000, 36.8090], [10.0000, 36.8000],
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_administrator_creates_a_site_with_its_pin_and_boundary_stored_as_geometry_and_ledgered()
    {
        var tenant = await host.ProvisionAsync();

        var created = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("car-nord") with { Boundary = [Square] }) with { Token = TestTokens.ForTenant(tenant, "admin-1") });

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var site = await Json(created);
        site.GetProperty("code").GetString().Should().Be("CAR-NORD");
        site.GetProperty("status").GetString().Should().Be("active");
        site.GetProperty("location").GetProperty("latitude").GetDouble().Should().Be(36.8045);
        site.GetProperty("boundary").GetProperty("type").GetString().Should().Be("Polygon");
        site.GetProperty("boundary").GetProperty("coordinates")[0].GetArrayLength().Should().Be(5);
        var id = site.GetProperty("id").GetGuid();

        (await host.ScalarAsync<string>($"SELECT ST_AsText(location) FROM organization.sites WHERE id = '{id}'")).Should().Be("POINT(10.0056 36.8045)");
        (await host.ScalarAsync<bool>($"SELECT ST_Contains(boundary, location) FROM organization.sites WHERE id = '{id}'")).Should().BeTrue("PostGIS answers spatial questions");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'organization.site_created.v1'"))
            .Should().Be(1);
    }

    [Fact]
    [Trait("TestCase", "TC-P2-INT-004")]
    public async Task The_geofence_measures_metres_outside_the_boundary_zero_inside_and_nothing_without_one_or_in_another_company()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        var drawn = await host.CreateSiteAsync(token, Site("CAR-GEO") with { Boundary = [Square] });
        var bare = await host.CreateSiteAsync(token, Site("CAR-NUE"));

        (await MetresOutsideAsync(tenant, fence => fence.MetresOutsideAsync(drawn, 36.8045m, 10.0056m, Ct))).Should().Be(0m, "inside the square");
        (await MetresOutsideAsync(tenant, fence => fence.MetresOutsideAsync(drawn, 36.8190m, 10.0056m, Ct))).Should().BeInRange(1100m, 1120m, "0.01° of latitude north of the top edge is about 1.11 km");
        (await MetresOutsideAsync(tenant, fence => fence.MetresOutsideAsync(bare, 36.8190m, 10.0056m, Ct))).Should().BeNull("a site without a boundary is not judged");
        (await MetresOutsideAsync(await host.ProvisionAsync(), fence => fence.MetresOutsideAsync(drawn, 36.8190m, 10.0056m, Ct))).Should().BeNull("another company does not see the site");
    }

    /// <summary>The geofence as another module asks for it, in a company.</summary>
    private async Task<decimal?> MetresOutsideAsync(Guid tenant, Func<Contracts.ISiteGeofence, Task<decimal?>> ask)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<BuildingBlocks.Tenancy.ITenantContext>().Set(new SharedKernel.Tenancy.TenantId(tenant));
        return await ask(scope.ServiceProvider.GetRequiredService<Contracts.ISiteGeofence>());
    }

    [Fact]
    public async Task A_site_is_changed_archived_and_restored_each_once_in_the_ledger_and_its_code_stays_taken()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        var id = await host.CreateSiteAsync(token, Site("CAR-SUD"));

        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Carrière du Sud" }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Carrière du Sud" }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        var archived = await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{id}/archive") with { Token = token });
        (await Json(archived)).GetProperty("status").GetString().Should().Be("archived");

        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/organization/sites") with { Token = token }))).Should().BeEmpty("archived sites leave the default list");
        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/organization/sites?includeArchived=true") with { Token = token }))).Should().ContainSingle();
        (await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("car-sud")) with { Token = token })).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "an archived site keeps its code");

        (await Json(await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{id}/restore") with { Token = token }))).GetProperty("status").GetString().Should().Be("active");
        (await host.ScalarAsync<string>($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'organization.%'"))
            .Should().Be("organization.site_created.v1,organization.site_changed.v1,organization.site_archived.v1,organization.site_restored.v1");
    }

    [Fact]
    [Trait("Story", "US-P5-INV-09")]
    public async Task A_site_keeps_its_currency_while_its_stores_hold_stock_valued_in_it()
    {
        var tenant = await host.ProvisionAsync(); // a new company uses EUR
        var token = TestTokens.ForTenant(tenant);
        var id = await host.CreateSiteAsync(token, Site("CAR-SFAX"));
        Task<HttpResponseMessage> ChangeAsync(string name, string? currency) =>
            host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SFAX") with { Name = name, Currency = currency }) with { Token = token });
        host.Valued.CurrencyOf[id] = "EUR";

        var refused = await ChangeAsync("Autre", "TND");

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("organization.site_currency_in_use");
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{id}") with { Token = token }))).GetProperty("name").GetString().Should().Be("Carrière Nord", "nothing is saved");
        (await ChangeAsync("Carrière de Sfax", null)).StatusCode.Should().Be(HttpStatusCode.OK, "other details change");
        (await ChangeAsync("Carrière de Sfax", "EUR")).StatusCode.Should().Be(HttpStatusCode.OK, "it is the currency it already has, now its own");
        (await ChangeAsync("Carrière de Sfax", "TND")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        host.Valued.CurrencyOf.TryRemove(id, out _);
        (await Json(await ChangeAsync("Carrière de Sfax", "TND"))).GetProperty("currency").GetString().Should().Be("TND", "its stores are empty");
        host.Valued.CurrencyOf[id] = "TND";
        (await ChangeAsync("Carrière de Sfax", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "going back to the company's currency is a change too");
    }

    [Fact]
    public async Task A_site_role_sees_only_its_sites_and_cannot_create_any()
    {
        var tenant = await host.ProvisionAsync();
        var admin = TestTokens.ForTenant(tenant);
        var north = await host.CreateSiteAsync(admin, Site("NORD"));
        var south = await host.CreateSiteAsync(admin, Site("SUD"));
        host.SiteOf[OrganizationHost.SiteManager] = north;
        var manager = TestTokens.ForTenant(tenant, OrganizationHost.SiteManager);

        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/organization/sites") with { Token = manager }))).Select(s => s.GetProperty("code").GetString()).Should().Equal("NORD");
        (await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{north}") with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{south}") with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.NotFound, "another site does not exist for them");
        (await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("EST")) with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{north}/archive") with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/organization/sites") with { Token = TestTokens.ForTenant(tenant, OrganizationHost.Executive) })))
            .Should().HaveCount(2, "a tenant-wide role sees every site");
    }

    [Fact]
    public async Task The_site_count_follows_the_soft_limit_and_archiving_frees_a_place()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        host.Limits.ByTenant[tenant] = 1; // one site bought: the ceiling is 2 (10 % grace, at least one)

        (await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("S1")) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Created);
        var second = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("S2")) with { Token = token });
        second.StatusCode.Should().Be(HttpStatusCode.Created, "over the limit within the grace: allowed");
        var third = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("S3")) with { Token = token });
        third.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var refusal = await Json(third);
        refusal.GetProperty("code").GetString().Should().Be("billing.limit_reached");
        refusal.GetProperty("metric").GetString().Should().Be("sites");

        var id = (await Json(second)).GetProperty("id").GetGuid();
        await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{id}/archive") with { Token = token });
        (await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("S3")) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Created, "an archived site frees its place");
        (await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{id}/restore") with { Token = token })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "a restore counts as a creation");
    }

    [Theory]
    [InlineData("organization.site_code_invalid")]
    [InlineData("organization.boundary_self_intersecting")]
    public async Task Invalid_sites_are_refused_and_nothing_is_stored(string code)
    {
        var tenant = await host.ProvisionAsync();
        var input = code == "organization.site_code_invalid"
            ? Site("x")
            : Site("BOW") with { Boundary = [[[10.0, 36.8], [10.01, 36.81], [10.0, 36.81], [10.01, 36.8], [10.0, 36.8]]] };

        var response = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", input) with { Token = TestTokens.ForTenant(tenant) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be(code);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.sites WHERE tenant_id = '{tenant}'")).Should().Be(0);
    }

    [Fact]
    public async Task The_database_refuses_an_invalid_boundary_even_without_the_api()
    {
        var tenant = await host.ProvisionAsync();
        var id = await host.CreateSiteAsync(TestTokens.ForTenant(tenant), Site("DB"));

        var write = async () => await host.ScalarAsync<int>(
            $"UPDATE organization.sites SET boundary = ST_GeomFromText('POLYGON((10 36.8, 10.01 36.81, 10 36.81, 10.01 36.8, 10 36.8))', 4326) WHERE id = '{id}' RETURNING 1");

        (await write.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ck_sites_boundary_valid");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_change_made_from_an_old_version_is_refused_and_the_newer_change_is_kept()
    {
        // Hardening plan H-C1: two people opened the same site; the second to save must not overwrite the first.
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        var created = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("CAR-SUD")) with { Token = token });
        var id = (await Json(created)).GetProperty("id").GetGuid();
        var opened = await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{id}") with { Token = token });
        var version = opened.Headers.ETag!.Tag;
        (await Json(opened)).GetProperty("version").GetString().Should().Be(version, "body and header carry the same version");

        var first = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Carrière de Amina" }) with { Token = token, IfMatch = version });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag!.Tag.Should().NotBe(version, "every saved change makes a new version");

        var second = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Carrière de Karim" }) with { Token = token, IfMatch = version });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{id}") with { Token = token }))).GetProperty("name").GetString().Should().Be("Carrière de Amina");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'organization.site_changed.v1'"))
            .Should().Be(1, "the refused change left no trace");

        var retried = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Carrière de Karim" }) with { Token = token, IfMatch = first.Headers.ETag.Tag });
        retried.StatusCode.Should().Be(HttpStatusCode.OK, "from the current version, the same change goes through");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Of_many_saves_from_one_version_at_the_same_moment_exactly_one_is_applied()
    {
        // The race between loading and saving: the check in the UPDATE (xmin), not only the comparison in the service.
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        var created = await Json(await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", Site("CAR-SUD")) with { Token = token }));
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("version").GetString()!;

        var saves = await Task.WhenAll(Enumerable.Range(1, 8).Select(n =>
            host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = $"Nom {n}" }) with { Token = token, IfMatch = version })));

        saves.Count(s => s.StatusCode == HttpStatusCode.OK).Should().Be(1);
        saves.Count(s => s.StatusCode == HttpStatusCode.Conflict).Should().Be(7, "every other save is a version conflict, never a 500");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'organization.site_changed.v1'"))
            .Should().Be(1);
    }

    [Theory]
    [Trait("Story", "P1.18a")]
    [InlineData("4711")]
    [InlineData("\"abc\"")]
    [InlineData("\"1\", \"2\"")]
    [InlineData("\"-1\"")]
    public async Task A_malformed_if_match_is_refused_and_nothing_changes(string ifMatch)
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        var id = await host.CreateSiteAsync(token, Site("CAR-SUD"));

        var response = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{id}", Site("CAR-SUD") with { Name = "Autre" }) with { Token = token, IfMatch = ifMatch });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be("request.if_match_invalid");
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{id}") with { Token = token }))).GetProperty("name").GetString().Should().Be("Carrière Nord");
    }
}
