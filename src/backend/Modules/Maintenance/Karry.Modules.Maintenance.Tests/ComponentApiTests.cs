using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The catalogue over HTTP (US-P4-MNT-01): kept per company, ledgered, gated by the plan and the role.</summary>
[Trait("Story", "US-P4-MNT-01")]
public sealed class ComponentApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly Uri Parts = new("/api/v1/maintenance/component-types", UriKind.Relative);
    private static readonly Uri AllParts = new($"{Parts}?includeArchived=true", UriKind.Relative);

    private static Uri Part(Guid id, string action = "") => new($"{Parts}/{id}{action}", UriKind.Relative);

    private static readonly Uri Library = new("/api/v1/maintenance/component-library", UriKind.Relative);

    private static Uri FromLibrary(string key) => new($"{Library}/{key}", UriKind.Relative);

    /// <summary>Someone signed in to a company.</summary>
    private sealed record Caller(Guid Tenant, string Token);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Filter(string name = "Filtre à huile", int? leadTimeDays = 7) => new
    {
        name,
        category = "filter",
        assetTypes = new[] { "excavator", "wheel-loader" },
        lives = new[] { new { unit = "hours", amount = 250.5m } },
        criticality = "B",
        leadTimeDays,
        partNumbers = new[] { new { number = "1R-0750", original = true } },
    };

    [Fact]
    public async Task A_part_is_added_read_back_exactly_and_ledgered()
    {
        var planner = await TenantAsync();

        var created = await SendAsync(HttpMethod.Post, Parts, planner, Filter());

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await Json(created)).GetProperty("id").GetGuid();
        var sheet = (await Json(await SendAsync(HttpMethod.Get, Part(id), planner))).GetProperty("sheet");
        sheet.GetProperty("name").GetString().Should().Be("Filtre à huile");
        sheet.GetProperty("lives")[0].GetProperty("amount").GetDecimal().Should().Be(250.5m);
        sheet.GetProperty("partNumbers")[0].GetProperty("original").GetBoolean().Should().BeTrue();
        sheet.GetProperty("assetTypes").EnumerateArray().Select(t => t.GetString()).Should().Equal("excavator", "wheel-loader");
        (await LedgerAsync(planner.Tenant)).Should().Be("maintenance.component_type_created.v1");
    }

    [Fact]
    public async Task A_name_is_taken_once_whatever_the_capitals_and_a_wrong_sheet_says_why()
    {
        var planner = await TenantAsync();
        await SendAsync(HttpMethod.Post, Parts, planner, Filter());

        (await SendAsync(HttpMethod.Post, Parts, planner, Filter("filtre à HUILE"))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var refused = await SendAsync(HttpMethod.Post, Parts, planner, Filter("x"));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("maintenance.name_invalid");
    }

    [Fact]
    public async Task A_change_needs_the_version_it_was_read_at_and_archived_parts_leave_the_list()
    {
        var planner = await TenantAsync();
        var created = await Json(await SendAsync(HttpMethod.Post, Parts, planner, Filter()));
        var id = created.GetProperty("id").GetGuid();
        var version = (await SendAsync(HttpMethod.Get, Part(id), planner)).Headers.ETag!;

        (await ChangeAsync(Part(id), planner, Filter(leadTimeDays: 10), version)).Should().Be(HttpStatusCode.OK);
        (await ChangeAsync(Part(id), planner, Filter(leadTimeDays: 12), version)).Should().Be(HttpStatusCode.Conflict);

        (await SendAsync(HttpMethod.Post, Part(id, "/archive"), planner)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Items(await SendAsync(HttpMethod.Get, Parts, planner))).Should().BeEmpty();
        (await Items(await SendAsync(HttpMethod.Get, AllParts, planner))).Should().ContainSingle();
        (await SendAsync(HttpMethod.Post, Part(id, "/restore"), planner)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LedgerAsync(planner.Tenant)).Should().Be(
            "maintenance.component_type_created.v1,maintenance.component_type_changed.v1,maintenance.component_type_archived.v1,maintenance.component_type_restored.v1");
    }

    [Fact]
    public async Task A_mechanic_reads_and_does_not_change_and_a_plan_without_maintenance_is_refused()
    {
        var planner = await TenantAsync();
        var mechanic = planner with { Token = TestTokens.ForTenant(planner.Tenant, subject: MaintenanceHost.Mechanic) };

        (await SendAsync(HttpMethod.Get, Parts, mechanic)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, Parts, mechanic, Filter())).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        host.WithoutMaintenance.Add(planner.Tenant);
        var refused = await SendAsync(HttpMethod.Get, Parts, planner);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("billing.feature_not_in_plan");
    }

    [Fact]
    public async Task Every_library_part_can_be_taken_into_the_catalogue_as_a_draft_to_confirm()
    {
        var planner = await TenantAsync();
        var library = await Items(await SendAsync(HttpMethod.Get, Library, planner));
        library.Count.Should().BeGreaterThan(20);

        foreach (var part in library)
        {
            var key = part.GetProperty("key").GetString()!;
            var added = await SendAsync(HttpMethod.Post, FromLibrary(key), planner, new { name = $"Pièce {key}" });
            added.StatusCode.Should().Be(HttpStatusCode.Created, key);
            (await Json(added)).GetProperty("sheet").GetProperty("unconfirmed").GetBoolean().Should().BeTrue();
        }

        (await SendAsync(HttpMethod.Post, FromLibrary("jaw-plates"), planner, new { name = "Pièce jaw-plates" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var again = await SendAsync(HttpMethod.Post, FromLibrary("jaw-plates"), planner, new { name = "فكوك الكسارة" });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict, "the same part under its name in another language");
        (await Json(again)).GetProperty("code").GetString().Should().Be("maintenance.library_part_taken");
        (await Items(await SendAsync(HttpMethod.Get, Parts, planner))).Should().HaveCount(library.Count)
            .And.ContainSingle(part => part.GetProperty("libraryKey").GetString() == "jaw-plates");
        (await SendAsync(HttpMethod.Post, FromLibrary("flux-capacitor"), planner, new { name = "Autre" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Caller> TenantAsync()
    {
        var slug = $"m-{Guid.NewGuid():N}"[..20];
        var platform = new Caller(Guid.Empty, TestTokens.ForPlatformOperator());
        var response = await SendAsync(HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), platform, new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return new Caller(tenant, TestTokens.ForTenant(tenant));
    }

    /// <summary>A change of a part, saying which version it was made from.</summary>
    private async Task<HttpStatusCode> ChangeAsync(Uri path, Caller caller, object body, EntityTagHeaderValue version)
    {
        using var request = Request(HttpMethod.Put, path, caller, body);
        request.Headers.IfMatch.Add(version);
        return (await host.Client.SendAsync(request, Ct)).StatusCode;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Caller caller, object? body = null)
    {
        using var request = Request(method, path, caller, body);
        return await host.Client.SendAsync(request, Ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri path, Caller caller, object? body)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        return request;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private async Task<string> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'maintenance.%'", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
