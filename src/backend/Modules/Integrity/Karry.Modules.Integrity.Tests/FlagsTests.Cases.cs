using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Integrity.Tests;

/// <summary>Cases (US-P3-INT-01 AC3, ADR-0048): one or more flags assigned, commented and resolved.</summary>
public sealed partial class FlagsTests
{
    private const string Cases = "/api/v1/integrity/cases";

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    [Trait("TestCase", "TC-P3-INT-001")]
    public async Task A_flag_assigned_and_resolved_leaves_the_open_ones_is_in_the_ledger_and_is_not_raised_again()
    {
        var tenant = await ProvisionAsync();
        var (dispense, site) = (new FlagSubject("fuel_dispense", Guid.CreateVersion7()), Guid.CreateVersion7());
        await FindAsync(tenant, dispense, site);
        var flag = (await ListAsync(tenant, "")).Single();

        var opened = await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Loader 2 burns too much", flagIds = new[] { Id(flag) } }));
        var path = $"{Cases}/{Id(opened.GetProperty("case"))}";
        var assigned = await CaseAsync(new(tenant, HttpMethod.Put, $"{path}/assignee", new { assignee = "admin-2" }) { Of = opened });
        await CaseAsync(new(tenant, HttpMethod.Post, $"{path}/comments", new { text = "Attendant asked; the hose leaks." }));
        var resolved = await CaseAsync(new(tenant, HttpMethod.Post, $"{path}/resolve", new { resolution = "explained", comment = "Hose replaced." }) { Of = assigned });
        await FindAsync(tenant, dispense, site);

        resolved.GetProperty("case").GetProperty("resolution").GetString().Should().Be("explained");
        resolved.GetProperty("case").GetProperty("assignee").GetString().Should().Be("admin-2");
        resolved.GetProperty("comments").EnumerateArray().Select(c => c.GetProperty("text").GetString()).Should().Equal("Attendant asked; the hose leaks.");
        resolved.GetProperty("flags")[0].GetProperty("closeReason").GetString().Should().Be("case:explained");
        (await ListAsync(tenant, "")).Should().BeEmpty("a resolved flag is no longer open, and the rule finding the same again raises nothing");
        (await ListAsync(tenant, "?status=all")).Should().ContainSingle();
        (await CaseEventsAsync(tenant)).Should().Equal(
            "integrity.case_opened.v1", "integrity.case_assigned.v1", "integrity.case_commented.v1", "integrity.case_resolved.v1");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_is_not_a_way_round_a_settlement_a_signature_of_ones_own_or_the_permission()
    {
        var tenant = await ProvisionAsync();
        var (site, entry) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SyncAsync(tenant, new FlagSubject("meter", Guid.CreateVersion7()), site, [Gap("a>b", entry)]);
        var gap = (await ListAsync(tenant, "")).Single();
        var gapCase = await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Gap", flagIds = new[] { Id(gap) } }));
        var conclusion = new { resolution = "false_alarm", comment = "Nothing." };
        var resolve = new CaseCall(tenant, HttpMethod.Post, $"{Cases}/{Id(gapCase.GetProperty("case"))}/resolve", conclusion) { Of = gapCase };

        var unsettled = await RefusedAsync(resolve);
        var taken = await RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Again", flagIds = new[] { Id(gap) } }));
        var operatorOpens = await RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Mine", flagIds = new[] { Id(gap) } }) { Subject = IntegrityHost.Operator });
        var elsewhere = await RefusedAsync(resolve with { Tenant = await ProvisionAsync() });

        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site);
        var fuel = (await ListAsync(tenant, "?rule=RULE-FUEL-05")).Single();
        var fuelCase = await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Fuel", flagIds = new[] { Id(fuel) } }));
        var other = new CaseCall(tenant, HttpMethod.Post, $"{Cases}/{Id(fuelCase.GetProperty("case"))}/resolve", conclusion) { Of = fuelCase };
        var staleSignIn = await RefusedAsync(other with { Recent = false });
        var stranger = await RefusedAsync(new(tenant, HttpMethod.Put, $"{Cases}/{Id(fuelCase.GetProperty("case"))}/assignee", new { assignee = "nobody" }) { Of = fuelCase });
        host.FieldAccountOf["signer-1"] = Guid.CreateVersion7();
        host.SignedBy[fuel.GetProperty("related")[0].GetProperty("id").GetGuid()] = host.FieldAccountOf["signer-1"];
        var own = await RefusedAsync(other with { Subject = "signer-1" });

        unsettled.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_needs_settlement"));
        taken.Should().Be((HttpStatusCode.Conflict, "integrity.case_flag_taken"));
        operatorOpens.Status.Should().Be(HttpStatusCode.Forbidden);
        elsewhere.Should().Be((HttpStatusCode.NotFound, "integrity.case_not_found"));
        staleSignIn.Status.Should().Be(HttpStatusCode.Unauthorized);
        stranger.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_unknown"));
        own.Should().Be((HttpStatusCode.Forbidden, "integrity.sod_own_record"));
        (await ListAsync(tenant, "")).Should().HaveCount(2, "nothing was closed");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_site_manager_handles_the_cases_of_their_site_only()
    {
        var tenant = await ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine);
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs);
        var flags = await ListAsync(tenant, "");
        var both = new { title = "Both", flagIds = flags.Select(Id).ToArray() };
        var far = new { title = "Far", flagIds = flags.Where(f => f.GetProperty("siteId").GetGuid() == theirs).Select(Id).ToArray() };

        var mixed = await RefusedAsync(new(tenant, HttpMethod.Post, Cases, both));
        var outside = await RefusedAsync(new(tenant, HttpMethod.Post, Cases, far) { Subject = IntegrityHost.SiteManager });
        var farCase = await CaseAsync(new(tenant, HttpMethod.Post, Cases, far));
        var unseen = await RefusedAsync(new(tenant, HttpMethod.Get, $"{Cases}/{Id(farCase.GetProperty("case"))}") { Subject = IntegrityHost.SiteManager });
        var listed = await CaseAsync(new(tenant, HttpMethod.Get, Cases) { Subject = IntegrityHost.SiteManager });

        mixed.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_mixed_sites"));
        outside.Status.Should().Be(HttpStatusCode.NotFound);
        unseen.Status.Should().Be(HttpStatusCode.NotFound);
        listed.GetProperty("items").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_is_given_only_to_someone_who_may_handle_cases_at_its_site()
    {
        var tenant = await ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine);
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs);
        var flags = await ListAsync(tenant, "");
        Guid[] On(Guid site) => [.. flags.Where(f => f.GetProperty("siteId").GetGuid() == site).Select(Id)];
        var near = await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Near", flagIds = On(mine) }));
        CaseCall Give(JsonElement file, string assignee) => new(tenant, HttpMethod.Put, $"{Cases}/{Id(file.GetProperty("case"))}/assignee", new { assignee }) { Of = file };

        var otherSite = await RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Far", flagIds = On(theirs), assignee = IntegrityHost.SiteManager }));
        var noRole = await RefusedAsync(Give(near, IntegrityHost.Operator));
        var given = await CaseAsync(Give(near, IntegrityHost.SiteManager));

        otherSite.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_not_allowed"));
        noRole.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_not_allowed"));
        given.GetProperty("case").GetProperty("assignee").GetString().Should().Be(IntegrityHost.SiteManager);
        (await ListAsync(tenant, "")).Should().HaveCount(2, "the refused case took no flag");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_offers_the_people_it_may_be_given_to_and_nobody_else()
    {
        var tenant = await ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine);
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs);
        var flags = await ListAsync(tenant, "");
        async Task<string> CaseOnAsync(Guid site) => $"{Cases}/{Id((await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Case", flagIds = flags.Where(f => f.GetProperty("siteId").GetGuid() == site).Select(Id).ToArray() }))).GetProperty("case"))}/assignees";
        var (near, far) = (await CaseOnAsync(mine), await CaseOnAsync(theirs));
        async Task<IEnumerable<string?>> OfferedAsync(string path) =>
            (await CaseAsync(new(tenant, HttpMethod.Get, path))).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("subject").GetString());

        (await OfferedAsync(near)).Should().Equal("admin-1", "admin-2", IntegrityHost.SiteManager);
        (await OfferedAsync(far)).Should().Equal("admin-1", "admin-2");
        (await RefusedAsync(new(tenant, HttpMethod.Get, far) { Subject = IntegrityHost.SiteManager })).Status.Should().Be(HttpStatusCode.NotFound);
        (await RefusedAsync(new(tenant, HttpMethod.Get, near) { Subject = IntegrityHost.Operator })).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_resolved_flag_about_a_truck_is_raised_again_when_the_rule_finds_it_again()
    {
        var tenant = await ProvisionAsync();
        var (truck, site) = (new FlagSubject("truck", Guid.CreateVersion7()), Guid.CreateVersion7());
        await FindAsync(tenant, truck, site, IntegrityRules.UnverifiedTruck);

        await ResolveAsync(tenant, (await ListAsync(tenant, "")).Single(), "explained");
        await FindAsync(tenant, truck, site, IntegrityRules.UnverifiedTruck);

        (await ListAsync(tenant, "")).Should().ContainSingle("a truck's key stands for whatever happens to it next");
        (await ListAsync(tenant, "?status=all")).Should().HaveCount(2);
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task No_case_dismisses_a_security_flag_or_calls_a_record_corrected_while_its_flag_holds()
    {
        var tenant = await ProvisionAsync();
        var site = Guid.CreateVersion7();
        await FindAsync(tenant, new FlagSubject("signature_envelope", Guid.CreateVersion7()), site, IntegrityRules.UnknownSigner);
        await FindAsync(tenant, new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site);
        var flags = await ListAsync(tenant, "");

        var security = await ResolveAsync(tenant, flags.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.UnknownSigner), "false_alarm");
        var corrected = await ResolveAsync(tenant, flags.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.FuelConsumption), "data_corrected");

        security.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_security_flag"));
        corrected.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_not_corrected"));
        (await ListAsync(tenant, "")).Should().HaveCount(2);
    }

    /// <summary>Opens a case on the flag and resolves it.</summary>
    private async Task<(HttpStatusCode Status, string? Code)> ResolveAsync(Guid tenant, JsonElement flag, string resolution)
    {
        var opened = await CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Case", flagIds = new[] { Id(flag) } }));
        var path = $"{Cases}/{Id(opened.GetProperty("case"))}/resolve";
        return await RefusedAsync(new(tenant, HttpMethod.Post, path, new { resolution, comment = "Looked at." }) { Of = opened });
    }

    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();

    /// <summary>Runs a rule on a subject as its module would: one finding, the same every time.</summary>
    private async Task FindAsync(Guid tenant, FlagSubject subject, Guid site, string rule = IntegrityRules.FuelConsumption)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var finding = new Finding("key", [subject], [], new Dictionary<string, string>());
        await scope.ServiceProvider.GetRequiredService<IIntegrityFlags>().SyncAsync(connection, transaction, subject, rule, site, [finding], Ct);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>One request on cases, by default from a company administrator who has just signed in.</summary>
    private sealed record CaseCall(Guid Tenant, HttpMethod Method, string Path, object? Body = null)
    {
        public string Subject { get; init; } = "admin-1";

        public bool Recent { get; init; } = true;

        /// <summary>The case file whose version the request is made on.</summary>
        public JsonElement? Of { get; init; }
    }

    private async Task<HttpResponseMessage> SendAsync(CaseCall call)
    {
        var claims = new List<(string, string)> { (TenantResolutionMiddleware.TenantClaim, call.Tenant.ToString()) };
        if (call.Recent)
        {
            claims.Add((PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        using var request = new HttpRequestMessage(call.Method, call.Path);
        request.Content = call.Body is null ? null : JsonContent.Create(call.Body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(call.Subject, [.. claims]));
        if (call.Of is { } file)
        {
            request.Headers.TryAddWithoutValidation("If-Match", file.GetProperty("case").GetProperty("version").GetString());
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private async Task<JsonElement> CaseAsync(CaseCall call)
    {
        using var response = await SendAsync(call);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<(HttpStatusCode Status, string? Code)> RefusedAsync(CaseCall call)
    {
        using var response = await SendAsync(call);
        var said = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, said.Contains("\"code\"", StringComparison.Ordinal) ? JsonDocument.Parse(said).RootElement.GetProperty("code").GetString() : null);
    }

    private async Task<List<string>> CaseEventsAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT event_type FROM audit.ledger_entries WHERE tenant_id = $1 AND event_type LIKE 'integrity.case%' ORDER BY seq", connection);
        command.Parameters.AddWithValue(tenant);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var events = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            events.Add(reader.GetString(0));
        }

        return events;
    }
}
