using System.Net;
using System.Text.Json;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Materials.Tests.MaterialsCalls;

namespace Karry.Modules.Materials.Tests;

/// <summary>
/// Materials over HTTP (US-P1-AST-04, US-P1-UNI-01): created with their first densities, each change in the company's
/// ledger, density versions only from tomorrow on, conversions with the version valid on a date.
/// </summary>
[Trait("Story", "US-P1-AST-04")]
public sealed class MaterialsApiTests(MaterialsHost host) : IClassFixture<MaterialsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The test tenants keep the default time zone (UTC).
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task A_material_is_created_with_its_first_densities_and_ledgered()
    {
        var (tenant, token) = await host.TenantAsync();

        var created = await host.SendAsync(ApiCall.Post("/api/v1/materials", Gravel()) with { Token = token });

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var material = await Json(created);
        material.GetProperty("code").GetString().Should().Be("G-8/16");
        material.GetProperty("kind").GetString().Should().Be("product");
        var version = material.GetProperty("densities")[0];
        version.GetProperty("effectiveFrom").GetString().Should().Be("2026-01-01");
        version.GetProperty("bank").ValueKind.Should().Be(JsonValueKind.Null);
        version.GetProperty("loose").GetDecimal().Should().Be(1.5m);
        version.GetProperty("swell").ValueKind.Should().Be(JsonValueKind.Null, "no bank density");
        (await host.LedgerAsync(tenant)).Should().Be("materials.material_created.v1");

        (await host.SendAsync(ApiCall.Post("/api/v1/materials", Gravel("G-8/16")) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/materials") with { Token = token }))).Should().ContainSingle();
    }

    [Fact]
    public async Task The_weighbridge_reads_the_loose_density_in_force_on_a_day()
    {
        var (tenant, token) = await host.TenantAsync();
        var material = (await Json(await host.SendAsync(ApiCall.Post("/api/v1/materials", Gravel()) with { Token = token }))).GetProperty("id").GetGuid();
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Karry.BuildingBlocks.Tenancy.ITenantContext>().Set(new Karry.SharedKernel.Tenancy.TenantId(tenant));
        var densities = scope.ServiceProvider.GetRequiredService<Contracts.IDensityBook>();

        (await densities.LooseOnAsync(material, Jan1.AddDays(40), Ct)).Should().Be(new Contracts.LooseDensity(material, Jan1, 1.50m, 0.02m));
        (await densities.LooseOnAsync(material, Jan1.AddDays(-1), Ct)).Should().BeNull("no version is in force before the first");
        (await densities.LooseOnAsync(Guid.CreateVersion7(), Jan1, Ct)).Should().BeNull();
    }

    [Fact]
    [Trait("TestCase", "TC-P1-UNI-002")]
    public async Task A_conversion_uses_the_densities_valid_on_its_date()
    {
        var (_, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);
        var change = Today.AddDays(10);
        (await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{Iso(change)}", new { loose = 1.60m, moisture = 0.02m }) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // GE-01: 28.40 t at 1.50 t/m³ loose and 2 % moisture = 18.562 m³ loose (rounded for display).
        var before = await host.ConvertAsync(token, id, Iso(change.AddDays(-1)));
        decimal.Round(before.GetProperty("result").GetProperty("value").GetDecimal(), 3, MidpointRounding.AwayFromZero).Should().Be(18.562m);
        before.GetProperty("result").GetProperty("state").GetString().Should().Be("loose");
        before.GetProperty("densitiesFrom").GetString().Should().Be("2026-01-01");
        before.GetProperty("factors").EnumerateArray().Select(f => (f.GetProperty("name").GetString(), f.GetProperty("value").GetDecimal()))
            .Should().Equal(("density.loose", 1.5m), ("moisture", 0.02m));

        var after = await host.ConvertAsync(token, id, Iso(change));
        after.GetProperty("densitiesFrom").GetString().Should().Be(Iso(change));
        decimal.Round(after.GetProperty("result").GetProperty("value").GetDecimal(), 3, MidpointRounding.AwayFromZero).Should().Be(17.402m, "28.40 / (1.60 × 1.02)");

        var early = await host.SendAsync(ApiCall.Post($"/api/v1/materials/{id}/conversions", Conversion(Iso(Jan1.AddDays(-1)))) with { Token = token });
        early.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(early)).GetProperty("code").GetString().Should().Be("materials.no_density_version");
    }

    [Fact]
    public async Task Densities_change_only_from_tomorrow_and_every_change_is_ledgered()
    {
        var (tenant, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);

        foreach (var past in new[] { Today, Jan1 })
        {
            var refused = await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{Iso(past)}", new { loose = 1.6m, moisture = 0.02m }) with { Token = token });
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Json(refused)).GetProperty("code").GetString().Should().Be("materials.date_in_past");
        }

        var tomorrow = Iso(Today.AddDays(1));
        (await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{tomorrow}", new { bank = 2.56m, loose = 1.6m, moisture = 0.03m }) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var material = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token }));
        material.GetProperty("densities")[1].GetProperty("swell").GetDecimal().Should().Be(0.6m, "2.56 / 1.60 − 1");

        (await host.SendAsync(ApiCall.Delete($"/api/v1/materials/{id}/densities/{tomorrow}") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.SendAsync(ApiCall.Delete($"/api/v1/materials/{id}/densities/{Iso(Jan1)}") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = "Gravillon 8/16", kind = "product" }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Post($"/api/v1/materials/{id}/archive") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{tomorrow}", new { loose = 1.6m, moisture = 0.02m }) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "archived");
        (await host.ConvertAsync(token, id, Iso(Today))).GetProperty("densitiesFrom").GetString().Should().Be("2026-01-01", "an archived material still converts");
        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/materials") with { Token = token }))).Should().BeEmpty();
        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/materials?includeArchived=true") with { Token = token }))).Should().ContainSingle();
        (await host.SendAsync(ApiCall.Post($"/api/v1/materials/{id}/restore") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await host.LedgerAsync(tenant)).Should().Be(
            "materials.material_created.v1,materials.density_version_set.v1,materials.density_version_removed.v1,"
            + "materials.material_changed.v1,materials.material_archived.v1,materials.material_restored.v1");
    }

    [Fact]
    public async Task An_operator_reads_and_converts_but_cannot_change_materials()
    {
        var (tenant, admin) = await host.TenantAsync();
        var id = await host.CreateAsync(admin);
        var operatorToken = TestTokens.ForTenant(tenant, MaterialsHost.Operator);

        (await Items(await host.SendAsync(ApiCall.Get("/api/v1/materials") with { Token = operatorToken }))).Should().ContainSingle();
        (await host.SendAsync(ApiCall.Post($"/api/v1/materials/{id}/conversions", Conversion(null)) with { Token = operatorToken })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Post("/api/v1/materials", Gravel("OTHER")) with { Token = operatorToken })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{Iso(Today.AddDays(1))}", new { loose = 1.6m, moisture = 0m }) with { Token = operatorToken }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("""{"quantity":{"value":10,"unit":"m3","state":"bank"},"unit":"t"}""", "units.density_missing")]
    [InlineData("""{"quantity":{"value":10,"unit":"m3"},"unit":"t"}""", "units.quantity_invalid")]
    [InlineData("""{"quantity":{"value":10,"unit":"t","state":"loose"},"unit":"kg"}""", "units.quantity_invalid")]
    [InlineData("""{"quantity":{"value":10,"unit":"yd3","state":null},"unit":"t"}""", "units.quantity_invalid")]
    [InlineData("""{"quantity":{"value":10,"unit":"t"},"unit":"m3"}""", "units.quantity_invalid")]
    [InlineData("""{"quantity":{"value":100,"unit":"l"},"unit":"t"}""", "units.not_convertible")]
    [InlineData("""{"quantity":{"value":10,"unit":"t"},"unit":"m3","state":"loose","moisture":0.5}""", "materials.moisture_invalid")]
    public async Task Conversions_that_make_no_sense_are_explained(string body, string code)
    {
        var (_, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);

        using var json = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        await RefusedAsync(ApiCall.Post($"/api/v1/materials/{id}/conversions", json) with { Token = token }, code);
    }

    [Theory]
    [InlineData("""{"code":"G","name":"x","kind":"stone","densities":{"loose":1.5,"moisture":0}}""", "materials.kind_invalid")]
    [InlineData("""{"code":"G","name":"x","kind":"product"}""", "materials.density_required")]
    [InlineData("""{"code":"G","name":"x","kind":"product","densities":{"loose":0.9,"moisture":0}}""", "materials.density_invalid")]
    [InlineData("""{"code":"G","name":"x","kind":"raw-rock","densities":{"bank":2.0,"loose":1.95,"moisture":0}}""", "materials.swell_invalid")]
    [InlineData("""{"code":"G G","name":"x","kind":"product","densities":{"loose":1.5,"moisture":0}}""", "materials.code_invalid")]
    [InlineData("""{"code":"G","name":"","kind":"product","densities":{"loose":1.5,"moisture":0}}""", "materials.name_invalid")]
    public async Task Invalid_materials_are_explained(string body, string code)
    {
        var (_, token) = await host.TenantAsync();

        using var json = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        await RefusedAsync(ApiCall.Post("/api/v1/materials", json) with { Token = token }, code);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_change_made_from_an_old_version_is_refused_and_the_newer_change_is_kept()
    {
        // Hardening plan H-C1: two people opened the same material; the second to save must not overwrite the first.
        var (tenant, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);
        var opened = await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token });
        var version = opened.Headers.ETag!.Tag;
        (await Json(opened)).GetProperty("version").GetString().Should().Be(version, "body and header carry the same version");

        var first = await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = "Gravier lavé", kind = "product" }) with { Token = token, IfMatch = version });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag!.Tag.Should().NotBe(version, "every saved change makes a new version");

        var second = await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = "Gravier concassé", kind = "product" }) with { Token = token, IfMatch = version });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token }))).GetProperty("name").GetString().Should().Be("Gravier lavé");
        (await host.LedgerAsync(tenant)).Should().Be("materials.material_created.v1,materials.material_changed.v1", "the refused change left no trace");

        var retried = await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = "Gravier concassé", kind = "product" }) with { Token = token, IfMatch = first.Headers.ETag.Tag });
        retried.StatusCode.Should().Be(HttpStatusCode.OK, "from the current version, the same change goes through");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Of_many_saves_from_one_version_at_the_same_moment_exactly_one_is_applied()
    {
        // The race between loading and saving: the check in the UPDATE (xmin), not only the comparison in the service.
        var (tenant, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);
        var version = (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token }))).GetProperty("version").GetString()!;

        var saves = await Task.WhenAll(Enumerable.Range(1, 8).Select(n =>
            host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = $"Nom {n}", kind = "product" }) with { Token = token, IfMatch = version })));

        saves.Count(s => s.StatusCode == HttpStatusCode.OK).Should().Be(1);
        saves.Count(s => s.StatusCode == HttpStatusCode.Conflict).Should().Be(7, "every other save is a version conflict, never a 500");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'materials.material_changed.v1'"))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Densities_set_for_different_dates_at_the_same_moment_are_never_lost()
    {
        // The densities live in the material's row: without the record version, each save rewrote the list it had
        // loaded and silently dropped the others' dates, while every caller was told 200.
        var (tenant, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);

        var saves = await Task.WhenAll(Enumerable.Range(1, 6).Select(days =>
            host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}/densities/{Iso(Today.AddDays(days))}", new { loose = 1.5m + (days / 100m), moisture = 0.02m }) with { Token = token })));

        saves.Should().OnlyContain(s => s.StatusCode == HttpStatusCode.OK || s.StatusCode == HttpStatusCode.Conflict);
        var accepted = saves.Count(s => s.StatusCode == HttpStatusCode.OK);
        accepted.Should().BeGreaterThan(0);
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token }))).GetProperty("densities").GetArrayLength()
            .Should().Be(1 + accepted, "every date answered 200 is kept, next to the first version");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'materials.density_version_set.v1'"))
            .Should().Be(accepted);
    }

    [Theory]
    [Trait("Story", "P1.18a")]
    [InlineData("4711")]
    [InlineData("\"abc\"")]
    [InlineData("\"1\", \"2\"")]
    public async Task A_malformed_if_match_is_refused_and_nothing_changes(string ifMatch)
    {
        var (_, token) = await host.TenantAsync();
        var id = await host.CreateAsync(token);

        var response = await host.SendAsync(ApiCall.Put($"/api/v1/materials/{id}", new { name = "Autre", kind = "product" }) with { Token = token, IfMatch = ifMatch });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be("request.if_match_invalid");
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/materials/{id}") with { Token = token }))).GetProperty("name").GetString().Should().Be("Gravier 8/16");
    }

    private async Task RefusedAsync(ApiCall call, string code)
    {
        using var response = await host.SendAsync(call);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be(code);
    }
}
