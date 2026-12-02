using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Ticket numbering over HTTP (P3.3, ADR-0043): a desk reserves the next block of its own site's numbers (never another
/// site's, never twice the same number, even at once); the company's administrator sets the policy and voids what a
/// block has left, with a recent sign-in; numbers never go back, in the database too.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class NumberingApiTests(WeighbridgeHost host) : IClassFixture<WeighbridgeHost>
{
    private const string Blocks = "/api/v1/weighbridge/number-blocks";
    private const string Settings = "/api/v1/weighbridge/numbering";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_desk_reserves_its_sites_next_blocks_in_a_row_and_reads_its_own_numbering()
    {
        var (tenant, _) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());

        var first = await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { }));
        var second = await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { size = 10 }));

        (first.GetProperty("first").GetInt64(), first.GetProperty("last").GetInt64(), first.GetProperty("next").GetInt64()).Should().Be((1, 50, 1));
        (second.GetProperty("first").GetInt64(), second.GetProperty("last").GetInt64()).Should().Be((51, 60));
        first.GetProperty("siteId").GetGuid().Should().Be(desk.Site, "the site is the desk's own");
        first.GetProperty("deviceId").GetGuid().Should().Be(desk.Id);
        var mine = await Json(await desk.SendAsync(HttpMethod.Get, $"{Settings}/desk"));
        mine.GetProperty("policy").GetString().Should().Be("online_only", "the default until the legal memo");
        mine.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("first").GetInt64()).Should().BeEquivalentTo([1L, 51L]);
        (await LedgerAsync(tenant)).Should().Be("weighbridge.number_block_reserved.v1,weighbridge.number_block_reserved.v1");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-007")]
    public async Task Desks_of_one_site_reserving_at_once_never_share_a_number()
    {
        var (tenant, _) = await TenantAsync();
        var site = Guid.CreateVersion7();
        using var a = host.Desk(tenant, site);
        using var b = host.Desk(tenant, site);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? a : b).SendAsync(HttpMethod.Post, Blocks, new { size = 3 })));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created);
        var ranges = (await Task.WhenAll(responses.Select(Json))).Select(r => (First: r.GetProperty("first").GetInt64(), Last: r.GetProperty("last").GetInt64())).ToList();
        ranges.SelectMany(r => Enumerable.Range((int)r.First, (int)(r.Last - r.First + 1))).Should().BeEquivalentTo(Enumerable.Range(1, 60),
            "twenty blocks of three cover 1 to 60, each number once");
    }

    [Fact]
    public async Task Each_site_has_its_own_numbers_and_a_block_size_out_of_range_reserves_nothing()
    {
        var (tenant, _) = await TenantAsync();
        using var north = host.Desk(tenant, Guid.CreateVersion7());
        using var south = host.Desk(tenant, Guid.CreateVersion7());

        foreach (var size in new[] { 0, 501 })
        {
            var refused = await north.SendAsync(HttpMethod.Post, Blocks, new { size });
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Json(refused)).GetProperty("code").GetString().Should().Be("weighbridge.block_size_invalid");
        }

        (await Json(await north.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("first").GetInt64().Should().Be(1, "a refused size reserved nothing");
        (await Json(await south.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("first").GetInt64().Should().Be(1, "another site counts on its own");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-018")]
    public async Task The_policy_changes_with_a_recent_sign_in_and_its_version_and_the_desk_sees_it()
    {
        var (tenant, token) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());
        var settings = await SendAsync(HttpMethod.Get, Settings, token);
        (await Json(settings)).GetProperty("policy").GetString().Should().Be("online_only");
        var version = settings.Headers.ETag!.Tag;

        var noStepUp = await PutPolicyAsync(token, new PolicyChange("provisional_allowed", version));
        noStepUp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(noStepUp)).GetProperty("code").GetString().Should().Be(PermissionMiddleware.StepUpCode);
        var recent = Recent(tenant);
        (await Json(await PutPolicyAsync(recent, new PolicyChange("sometimes", version)))).GetProperty("code").GetString()
            .Should().Be("weighbridge.numbering_policy_invalid");

        var changed = await PutPolicyAsync(recent, new PolicyChange("provisional_allowed", version));
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(changed)).GetProperty("policy").GetString().Should().Be("provisional_allowed");
        (await PutPolicyAsync(recent, new PolicyChange("online_only", version))).StatusCode.Should().Be(HttpStatusCode.Conflict,
            "the form was filled from the version before");
        (await Json(await desk.SendAsync(HttpMethod.Get, $"{Settings}/desk"))).GetProperty("policy").GetString().Should().Be("provisional_allowed");
        (await LedgerAsync(tenant)).Should().Be("weighbridge.numbering_policy_changed.v1");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task A_single_pass_on_the_stored_tare_is_allowed_with_a_recent_sign_in_and_the_desk_sees_it()
    {
        var (tenant, token) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());
        var settings = await SendAsync(HttpMethod.Get, Settings, token);
        (await Json(settings)).GetProperty("storedTareAllowed").GetBoolean().Should().BeFalse("off by default");
        var version = settings.Headers.ETag!.Tag;

        (await PutStoredTareAsync(token, new StoredTareChange(true, version))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var recent = Recent(tenant);
        (await Json(await PutStoredTareAsync(recent, new StoredTareChange(null, version)))).GetProperty("code").GetString()
            .Should().Be("weighbridge.stored_tare_invalid");

        var allowed = await PutStoredTareAsync(recent, new StoredTareChange(true, version));
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(allowed);
        (body.GetProperty("storedTareAllowed").GetBoolean(), body.GetProperty("policy").GetString()).Should().Be((true, "online_only"));
        (await PutStoredTareAsync(recent, new StoredTareChange(false, version))).StatusCode.Should().Be(HttpStatusCode.Conflict,
            "the form was filled from the version before");
        (await PutStoredTareAsync(recent, new StoredTareChange(true, allowed.Headers.ETag!.Tag))).StatusCode.Should().Be(HttpStatusCode.OK,
            "the setting in force again changes nothing");
        (await Json(await desk.SendAsync(HttpMethod.Get, $"{Settings}/desk"))).GetProperty("storedTareAllowed").GetBoolean().Should().BeTrue();
        (await LedgerAsync(tenant)).Should().Be("weighbridge.stored_tare_policy_changed.v1");
    }

    [Fact]
    public async Task What_a_block_has_left_is_voided_with_a_reason_and_never_handed_out_again()
    {
        var (tenant, token) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());
        var block = (await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("id").GetGuid();
        var recent = Recent(tenant);

        (await SendAsync(HttpMethod.Post, $"{Blocks}/{block}/void", token, new { reason = "desk retired" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(await SendAsync(HttpMethod.Post, $"{Blocks}/{block}/void", recent, new { reason = " " }))).GetProperty("code").GetString()
            .Should().Be("weighbridge.void_reason_invalid");
        var voided = await SendAsync(HttpMethod.Post, $"{Blocks}/{block}/void", recent, new { reason = "desk retired" });

        voided.StatusCode.Should().Be(HttpStatusCode.OK);
        var range = await Json(voided);
        (range.GetProperty("first").GetInt64(), range.GetProperty("last").GetInt64(), range.GetProperty("reason").GetString()).Should().Be((1, 5, "desk retired"));
        (await SendAsync(HttpMethod.Post, $"{Blocks}/{block}/void", recent, new { reason = "again" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("first").GetInt64().Should().Be(6, "voided numbers are never handed out again");
        (await Json(await desk.SendAsync(HttpMethod.Get, $"{Settings}/desk"))).GetProperty("blocks").GetArrayLength().Should().Be(1, "only the open block");
        var all = await Json(await SendAsync(HttpMethod.Get, $"{Blocks}?includeClosed=true", token));
        all.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("status").GetString()).Should().BeEquivalentTo(["open", "voided"]);
        (await LedgerAsync(tenant)).Should().Contain("weighbridge.number_range_voided.v1");
    }

    [Fact]
    public async Task Another_companys_blocks_are_invisible_and_cannot_be_voided()
    {
        var (mine, _) = await TenantAsync();
        var (theirs, theirToken) = await TenantAsync();
        using var desk = host.Desk(mine, Guid.CreateVersion7());
        var block = (await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("id").GetGuid();

        (await Json(await SendAsync(HttpMethod.Get, $"{Blocks}?includeClosed=true", theirToken))).GetProperty("items").GetArrayLength().Should().Be(0);
        (await SendAsync(HttpMethod.Post, $"{Blocks}/{block}/void", Recent(theirs), new { reason = "not ours" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_person_cannot_reserve_as_a_desk_and_a_desk_cannot_manage_the_numbering()
    {
        var (tenant, token) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());

        (await SendAsync(HttpMethod.Post, Blocks, token, new { size = 5 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await desk.SendAsync(HttpMethod.Get, Settings)).StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await desk.SendAsync(HttpMethod.Put, Settings, new { policy = "provisional_allowed" })).StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, Settings, new Office(TestTokens.ForTenant(tenant, WeighbridgeHost.Weighmaster)))).StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the numbering is the administrator's");
    }

    [Fact]
    public async Task In_the_database_numbers_never_go_back_and_blocks_and_counters_are_never_deleted()
    {
        var (tenant, _) = await TenantAsync();
        using var desk = host.Desk(tenant, Guid.CreateVersion7());
        var block = (await Json(await desk.SendAsync(HttpMethod.Post, Blocks, new { size = 5 }))).GetProperty("id").GetGuid();

        foreach (var sql in new[]
        {
            $"UPDATE weighbridge.site_ticket_counters SET next = 1 WHERE tenant_id = '{tenant}'",
            $"UPDATE weighbridge.number_blocks SET last = 3 WHERE id = '{block}'",
            $"UPDATE weighbridge.number_blocks SET device_id = '{Guid.CreateVersion7()}' WHERE id = '{block}'",
            $"DELETE FROM weighbridge.number_blocks WHERE id = '{block}'",
            $"DELETE FROM weighbridge.site_ticket_counters WHERE tenant_id = '{tenant}'",
        })
        {
            var refused = async () => await ExecuteAsync(sql);
            await refused.Should().ThrowAsync<PostgresException>(sql);
        }
    }

    /// <summary>A token of the administrator who just typed their password (step-up done).</summary>
    private static Office Recent(Guid tenant) =>
        new(TestTokens.Create("user-1", (TenantResolutionMiddleware.TenantClaim, tenant.ToString()),
            (PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))));

    private async Task<(Guid Tenant, Office Token)> TenantAsync()
    {
        var slug = $"n-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", new Office(TestTokens.ForPlatformOperator()), new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return (tenant, new Office(TestTokens.ForTenant(tenant)));
    }

    private async Task<string?> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'weighbridge.%'", connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Office who, object? body = null)
    {
        using var request = Request(method, path, who, body);
        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>A policy change from the form filled at its version (<c>If-Match</c>).</summary>
    private async Task<HttpResponseMessage> PutPolicyAsync(Office who, PolicyChange change)
    {
        using var request = Request(HttpMethod.Put, Settings, who, new { policy = change.Policy });
        request.Headers.TryAddWithoutValidation("If-Match", change.Version);
        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>A stored-tare change from the form filled at its version (<c>If-Match</c>).</summary>
    private async Task<HttpResponseMessage> PutStoredTareAsync(Office who, StoredTareChange change)
    {
        using var request = Request(HttpMethod.Put, $"{Settings}/stored-tare", who, new { allowed = change.Allowed });
        request.Headers.TryAddWithoutValidation("If-Match", change.Version);
        return await host.Client.SendAsync(request, Ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, Office who, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return request;
    }

    /// <summary>Whether a single pass on the stored tare is allowed (null: not said), from the form filled at <c>Version</c>.</summary>
    private sealed record StoredTareChange(bool? Allowed, string Version);

    /// <summary>A person of the company's office, by their bearer token.</summary>
    private readonly record struct Office(string Token);

    /// <summary>The policy asked for, and the settings version the form was filled from.</summary>
    private sealed record PolicyChange(string Policy, string Version);

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
