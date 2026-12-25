using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Tenancy.Tests;

/// <summary>
/// Company settings over HTTP (US-P1-TEN-04, TC-P1-TEN-007): a change is in the company's ledger and every member sees
/// it at their next read with the token they already have; only holders of <c>tenancy.settings.manage</c> change it.
/// </summary>
[Trait("Story", "US-P1-TEN-04")]
public sealed class TenantSettingsApiTests(TenancyHost host) : IClassFixture<TenancyHost>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ApiCall Current = ApiCall.Get("/api/v1/tenancy/current");

    private static readonly UpdateTenantSettings Settings = new("Carrières du Nord SA", "#1F4E79", "en", "TND", "metric", "Africa/Tunis", 7);

    private static ApiCall Save(UpdateTenantSettings settings) => ApiCall.Put("/api/v1/tenancy/settings", settings);

    /// <summary>The content declared a PNG, whatever it is: the API does not trust the type.</summary>
    private static ApiCall Logo(byte[] content)
    {
        var image = new ByteArrayContent(content);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return ApiCall.Put("/api/v1/tenancy/settings/logo", image);
    }

    [Fact]
    [Trait("TestCase", "TC-P1-TEN-007")]
    public async Task A_change_is_ledgered_and_seen_with_the_same_token_without_signing_in_again()
    {
        var company = await ProvisionAsync();
        var member = TestTokens.ForTenant(company.Id, TenancyHost.Executive);
        var before = await Json(await SendAsync(Current with { Token = member }));
        before.GetProperty("currency").GetString().Should().Be("EUR");
        before.GetProperty("legalName").GetString().Should().StartWith("Carrière");

        var changed = await SendAsync(Save(Settings) with { Token = TestTokens.ForTenant(company.Id, "admin-1") });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(Save(Settings) with { Token = TestTokens.ForTenant(company.Id, "admin-1") }))
            .StatusCode.Should().Be(HttpStatusCode.OK, "repeating changes nothing");

        var after = await Json(await SendAsync(Current with { Token = member }));
        after.GetProperty("legalName").GetString().Should().Be("Carrières du Nord SA");
        after.GetProperty("currency").GetString().Should().Be("TND");
        after.GetProperty("language").GetString().Should().Be("en");
        after.GetProperty("unitSystem").GetString().Should().Be("metric");
        after.GetProperty("timeZone").GetString().Should().Be("Africa/Tunis");
        after.GetProperty("fiscalYearStartMonth").GetInt32().Should().Be(7);
        after.GetProperty("primaryColour").GetString().Should().Be("#1F4E79");

        (await SettingsChangesAsync(company)).Should().Be(1, "one change, one entry; the repeat is not a change");
        var payload = await ScalarAsync<string>(
            $"SELECT payload::text FROM audit.ledger_entries WHERE tenant_id = '{company.Id}' AND event_type = 'tenancy.tenant_settings_changed.v1'");
        payload.Should().Contain("\"EUR\"").And.Contain("\"TND\"").And.Contain("admin-1", "before, after and who");

        var branding = await Json(await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{company.Slug}", UriKind.Relative), Ct));
        branding.GetProperty("primaryColour").GetString().Should().Be("#1F4E79", "the sign-in page shows the colour");
    }

    [Fact]
    [Trait("Story", "US-P5-INV-09")]
    public async Task A_company_keeps_its_currency_while_its_stores_hold_stock_valued_in_it()
    {
        var company = await ProvisionAsync(); // a new company uses EUR
        var admin = TestTokens.ForTenant(company.Id, "admin-1");
        host.ValuedIn[company.Id] = "EUR";

        var refused = await SendAsync(Save(Settings with { Currency = "TND" }) with { Token = admin });

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("tenant.currency_in_use");
        (await SettingsChangesAsync(company)).Should().Be(0);
        (await SendAsync(Save(Settings with { Currency = "EUR" }) with { Token = admin })).StatusCode.Should().Be(HttpStatusCode.OK, "other settings change");

        host.ValuedIn.TryRemove(company.Id, out var _);
        (await SendAsync(Save(Settings with { Currency = "TND" }) with { Token = admin })).StatusCode.Should().Be(HttpStatusCode.OK, "the stores are empty");
    }

    [Fact]
    public async Task Only_holders_of_the_settings_permission_change_them()
    {
        var company = await ProvisionAsync();

        var refused = await SendAsync(Save(Settings) with { Token = TestTokens.ForTenant(company.Id, TenancyHost.Executive) });
        var logo = await SendAsync(Logo(Png) with { Token = TestTokens.ForTenant(company.Id, TenancyHost.Executive) });

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        logo.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SettingsChangesAsync(company)).Should().Be(0);
        (await SendAsync(Save(Settings) with { Token = TestTokens.ForPlatformOperator() }))
            .StatusCode.Should().NotBe(HttpStatusCode.OK, "settings belong to a company");
    }

    public static TheoryData<UpdateTenantSettings, string> Invalid { get; } = new()
    {
        { Settings with { PrimaryColour = "#FFD700" }, "tenant.colour_contrast" },
        { Settings with { Currency = "EUO" }, "tenant.currency_unsupported" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Invalid_settings_are_refused_and_nothing_changes(UpdateTenantSettings asked, string code)
    {
        var company = await ProvisionAsync();

        var response = await SendAsync(Save(asked) with { Token = TestTokens.ForTenant(company.Id) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be(code);
        (await Json(await SendAsync(Current with { Token = TestTokens.ForTenant(company.Id) }))).GetProperty("currency").GetString().Should().Be("EUR");
    }

    [Fact]
    public async Task A_logo_is_stored_served_publicly_as_an_image_and_ledgered_by_its_fingerprint()
    {
        var company = await ProvisionAsync();

        var set = await SendAsync(Logo(Png) with { Token = TestTokens.ForTenant(company.Id) });
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        var address = (await Json(set)).GetProperty("logoUrl").GetString()!;
        address.Should().StartWith($"/api/v1/tenancy/public/{company.Slug}/logo?v=");

        var served = await host.Client.GetAsync(new Uri(address, UriKind.Relative), Ct);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        served.Content.Headers.ContentType!.MediaType.Should().Be("image/png", "the type comes from the content");
        served.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        (await served.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Png);
        (await Json(await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{company.Slug}", UriKind.Relative), Ct)))
            .GetProperty("logoUrl").GetString().Should().Be(address);

        (await LogoChangesAsync(company)).Should().Be(1);
        (await ScalarAsync<string>($"SELECT payload::text FROM audit.ledger_entries WHERE tenant_id = '{company.Id}' AND event_type = 'tenancy.tenant_logo_changed.v1'"))
            .Should().NotContain(Convert.ToBase64String(Png), "the ledger keeps the fingerprint, not the image");

        (await SendAsync(ApiCall.Delete("/api/v1/tenancy/settings/logo") with { Token = TestTokens.ForTenant(company.Id) })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.Client.GetAsync(new Uri(address, UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await LogoChangesAsync(company)).Should().Be(2);
    }

    [Fact]
    public async Task Svg_and_oversized_logos_are_refused()
    {
        var company = await ProvisionAsync();
        var big = new byte[(256 * 1024) + 10];
        Png.CopyTo(big, 0);

        var svg = await SendAsync(Logo("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"u8.ToArray()) with { Token = TestTokens.ForTenant(company.Id) });
        var oversized = await SendAsync(Logo(big) with { Token = TestTokens.ForTenant(company.Id) });

        (await Json(svg)).GetProperty("code").GetString().Should().Be("tenant.logo_type_unsupported", "the declared type is not trusted");
        (await Json(oversized)).GetProperty("code").GetString().Should().Be("tenant.logo_too_large");
        (await LogoChangesAsync(company)).Should().Be(0);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_change_made_from_old_settings_is_refused_and_the_newer_change_is_kept()
    {
        // Hardening plan H-C1: two administrators opened the settings; the second to save must not overwrite the first.
        var company = await ProvisionAsync();
        var admin = TestTokens.ForTenant(company.Id, "admin-1");
        var opened = await SendAsync(Current with { Token = admin });
        var version = opened.Headers.ETag!.Tag;
        (await Json(opened)).GetProperty("version").GetString().Should().Be(version, "body and header carry the same version");

        var first = await SendAsync(Save(Settings with { Currency = "TND" }) with { Token = admin, IfMatch = version });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag!.Tag.Should().NotBe(version, "every saved change makes a new version");

        var second = await SendAsync(Save(Settings with { Currency = "MAD" }) with { Token = admin, IfMatch = version });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await SendAsync(Current with { Token = admin }))).GetProperty("currency").GetString().Should().Be("TND");
        (await SettingsChangesAsync(company)).Should().Be(1, "the refused change left no trace");
        (await SendAsync(Save(Settings with { Currency = "MAD" }) with { Token = admin, IfMatch = first.Headers.ETag.Tag }))
            .StatusCode.Should().Be(HttpStatusCode.OK, "from the current version, the same change goes through");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Of_many_saves_from_one_version_at_the_same_moment_exactly_one_is_applied()
    {
        var company = await ProvisionAsync();
        var admin = TestTokens.ForTenant(company.Id, "admin-1");
        var version = (await SendAsync(Current with { Token = admin })).Headers.ETag!.Tag;

        var saves = await Task.WhenAll(Enumerable.Range(1, 8).Select(n =>
            SendAsync(Save(Settings with { PrimaryColour = $"#1F4E{n:D2}" }) with { Token = admin, IfMatch = version })));

        saves.Count(s => s.StatusCode == HttpStatusCode.OK).Should().Be(1);
        saves.Count(s => s.StatusCode == HttpStatusCode.Conflict).Should().Be(7, "every other save is a version conflict, never a 500");
        (await SettingsChangesAsync(company)).Should().Be(1);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Logos_sent_at_the_same_moment_never_leave_the_company_without_the_logo_it_shows()
    {
        // The old logo is deleted by a command of its own. Before, it ran outside the save's transaction: a save refused
        // by the version check had already deleted the logo the winner stored, and the company pointed at nothing.
        var company = await ProvisionAsync();
        var logos = Enumerable.Range(0, 6).Select(n => (byte[])[.. Png, (byte)n]).ToArray();

        var sets = await Task.WhenAll(logos.Select(logo => SendAsync(Logo(logo) with { Token = TestTokens.ForTenant(company.Id) })));

        sets.Should().OnlyContain(s => s.StatusCode == HttpStatusCode.OK || s.StatusCode == HttpStatusCode.Conflict);
        var address = (await Json(await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{company.Slug}", UriKind.Relative), Ct))).GetProperty("logoUrl").GetString()!;
        var served = await host.Client.GetAsync(new Uri(address, UriKind.Relative), Ct);
        served.StatusCode.Should().Be(HttpStatusCode.OK, "the logo the company shows is stored");
        logos.Should().ContainEquivalentOf(await served.Content.ReadAsByteArrayAsync(Ct));
        (await ScalarAsync<long>($"SELECT count(*) FROM tenancy.tenant_logos WHERE tenant_id = '{company.Id}'")).Should().Be(1);
        (await LogoChangesAsync(company)).Should().Be(sets.Count(s => s.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_logo_save_refused_after_someone_else_changed_the_logo_leaves_their_logo_stored()
    {
        // The interleaving the race above only sometimes produces, made certain: this save loaded the company before the
        // other logo was saved. Its delete of the old logo must roll back with the refused save, or the company shows
        // a logo that no longer exists.
        var company = await ProvisionAsync();
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company.Id));
        var store = scope.ServiceProvider.GetRequiredService<ITenantSettingsStore>();
        var stale = (await store.FindAsync(new TenantId(company.Id), Ct))!;

        (await SendAsync(Logo(Png) with { Token = TestTokens.ForTenant(company.Id) })).StatusCode.Should().Be(HttpStatusCode.OK);

        var mine = TenantLogo.Create(company.Id, [.. Png, 1], DateTimeOffset.UtcNow).Value;
        stale.ChangeLogo(mine, "admin-2", DateTimeOffset.UtcNow).Should().BeTrue();
        (await store.TrySaveAsync(stale, mine, removeLogo: false, Ct)).Should().BeFalse("the company changed since this save loaded it");

        var address = (await Json(await host.Client.GetAsync(new Uri($"/api/v1/tenancy/public/{company.Slug}", UriKind.Relative), Ct))).GetProperty("logoUrl").GetString()!;
        var served = await host.Client.GetAsync(new Uri(address, UriKind.Relative), Ct);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Png);
    }

    [Theory]
    [Trait("Story", "P1.18a")]
    [InlineData("4711")]
    [InlineData("\"abc\"")]
    public async Task A_malformed_if_match_is_refused_and_nothing_changes(string ifMatch)
    {
        var company = await ProvisionAsync();

        var response = await SendAsync(Save(Settings) with { Token = TestTokens.ForTenant(company.Id, "admin-1"), IfMatch = ifMatch });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be("request.if_match_invalid");
        (await SettingsChangesAsync(company)).Should().Be(0);
    }

    /// <summary>A company provisioned for one test.</summary>
    private sealed record Company(Guid Id, string Slug);

    private async Task<Company> ProvisionAsync()
    {
        var slug = $"s-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return new Company((await Json(response)).GetProperty("id").GetGuid(), slug);
    }

    private Task<HttpResponseMessage> SendAsync(ApiCall call) => host.Client.SendAsync(call, Ct);

    private static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    private Task<long> SettingsChangesAsync(Company company) =>
        ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{company.Id}' AND event_type = 'tenancy.tenant_settings_changed.v1'");

    private Task<long> LogoChangesAsync(Company company) =>
        ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{company.Id}' AND event_type = 'tenancy.tenant_logo_changed.v1'");

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
