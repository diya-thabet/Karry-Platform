using System.Net;
using System.Text.Json;
using Karry.Modules.Integrity.Contracts;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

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
        var tenant = await host.ProvisionAsync();
        var (dispense, site) = (new FlagSubject("fuel_dispense", Guid.CreateVersion7()), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(dispense, site, IntegrityRules.FuelConsumption));
        var flag = (await ListAsync(Admin(tenant), "")).Single();

        var opened = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Loader 2 burns too much", flagIds = new[] { Id(flag) } }));
        var path = $"{Cases}/{Id(opened.GetProperty("case"))}";
        var assigned = await host.CaseAsync(new(tenant, HttpMethod.Put, $"{path}/assignee", new { assignee = "admin-2" }) { Of = opened });
        await host.CaseAsync(new(tenant, HttpMethod.Post, $"{path}/comments", new { text = "Attendant asked; the hose leaks." }));
        var resolved = await host.CaseAsync(new(tenant, HttpMethod.Post, $"{path}/resolve", new { resolution = "explained", comment = "Hose replaced." }) { Of = assigned });
        await host.SyncAsync(tenant, Found(dispense, site, IntegrityRules.FuelConsumption));

        resolved.GetProperty("case").GetProperty("resolution").GetString().Should().Be("explained");
        resolved.GetProperty("case").GetProperty("assignee").GetString().Should().Be("admin-2");
        resolved.GetProperty("comments").EnumerateArray().Select(c => c.GetProperty("text").GetString()).Should().Equal("Attendant asked; the hose leaks.");
        resolved.GetProperty("flags")[0].GetProperty("closeReason").GetString().Should().Be("case:explained");
        (await ListAsync(Admin(tenant), "")).Should().BeEmpty("a resolved flag is no longer open, and the rule finding the same again raises nothing");
        (await ListAsync(Admin(tenant), "?status=all")).Should().ContainSingle();
        (await host.CaseEventsAsync(tenant)).Should().Equal(
            "integrity.case_opened.v1", "integrity.case_assigned.v1", "integrity.case_commented.v1", "integrity.case_resolved.v1");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_is_not_a_way_round_a_settlement_a_signature_of_ones_own_or_the_permission()
    {
        var tenant = await host.ProvisionAsync();
        var (site, entry) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, site, [Gap("a>b", entry)]));
        var gap = (await ListAsync(Admin(tenant), "")).Single();
        var gapCase = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Gap", flagIds = new[] { Id(gap) } }));
        var conclusion = new { resolution = "false_alarm", comment = "Nothing." };
        var resolve = new CaseCall(tenant, HttpMethod.Post, $"{Cases}/{Id(gapCase.GetProperty("case"))}/resolve", conclusion) { Of = gapCase };

        var unsettled = await host.RefusedAsync(resolve);
        var taken = await host.RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Again", flagIds = new[] { Id(gap) } }));
        var operatorOpens = await host.RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Mine", flagIds = new[] { Id(gap) } }) { Subject = IntegrityHost.Operator });
        var elsewhere = await host.RefusedAsync(resolve with { Tenant = await host.ProvisionAsync() });

        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site, IntegrityRules.FuelConsumption));
        var fuel = (await ListAsync(Admin(tenant), "?rule=RULE-FUEL-05")).Single();
        var fuelCase = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Fuel", flagIds = new[] { Id(fuel) } }));
        var other = new CaseCall(tenant, HttpMethod.Post, $"{Cases}/{Id(fuelCase.GetProperty("case"))}/resolve", conclusion) { Of = fuelCase };
        var staleSignIn = await host.RefusedAsync(other with { Recent = false });
        var stranger = await host.RefusedAsync(new(tenant, HttpMethod.Put, $"{Cases}/{Id(fuelCase.GetProperty("case"))}/assignee", new { assignee = "nobody" }) { Of = fuelCase });
        host.FieldAccountOf["signer-1"] = Guid.CreateVersion7();
        host.SignedBy[fuel.GetProperty("related")[0].GetProperty("id").GetGuid()] = host.FieldAccountOf["signer-1"];
        var own = await host.RefusedAsync(other with { Subject = "signer-1" });

        unsettled.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_needs_settlement"));
        taken.Should().Be((HttpStatusCode.Conflict, "integrity.case_flag_taken"));
        operatorOpens.Status.Should().Be(HttpStatusCode.Forbidden);
        elsewhere.Should().Be((HttpStatusCode.NotFound, "integrity.case_not_found"));
        staleSignIn.Status.Should().Be(HttpStatusCode.Unauthorized);
        stranger.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_unknown"));
        own.Should().Be((HttpStatusCode.Forbidden, "integrity.sod_own_record"));
        (await ListAsync(Admin(tenant), "")).Should().HaveCount(2, "nothing was closed");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_site_manager_handles_the_cases_of_their_site_only()
    {
        var tenant = await host.ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine, IntegrityRules.FuelConsumption));
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs, IntegrityRules.FuelConsumption));
        var flags = await ListAsync(Admin(tenant), "");
        var both = new { title = "Both", flagIds = flags.Select(Id).ToArray() };
        var far = new { title = "Far", flagIds = flags.Where(f => f.GetProperty("siteId").GetGuid() == theirs).Select(Id).ToArray() };

        var mixed = await host.RefusedAsync(new(tenant, HttpMethod.Post, Cases, both));
        var outside = await host.RefusedAsync(new(tenant, HttpMethod.Post, Cases, far) { Subject = IntegrityHost.SiteManager });
        var farCase = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, far));
        var unseen = await host.RefusedAsync(new(tenant, HttpMethod.Get, $"{Cases}/{Id(farCase.GetProperty("case"))}") { Subject = IntegrityHost.SiteManager });
        var listed = await host.CaseAsync(new(tenant, HttpMethod.Get, Cases) { Subject = IntegrityHost.SiteManager });

        mixed.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_mixed_sites"));
        outside.Status.Should().Be(HttpStatusCode.NotFound);
        unseen.Status.Should().Be(HttpStatusCode.NotFound);
        listed.GetProperty("items").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_is_given_only_to_someone_who_may_handle_cases_at_its_site()
    {
        var tenant = await host.ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine, IntegrityRules.FuelConsumption));
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs, IntegrityRules.FuelConsumption));
        var flags = await ListAsync(Admin(tenant), "");
        Guid[] On(Guid site) => [.. flags.Where(f => f.GetProperty("siteId").GetGuid() == site).Select(Id)];
        var near = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Near", flagIds = On(mine) }));
        CaseCall Give(JsonElement file, string assignee) => new(tenant, HttpMethod.Put, $"{Cases}/{Id(file.GetProperty("case"))}/assignee", new { assignee }) { Of = file };

        var otherSite = await host.RefusedAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Far", flagIds = On(theirs), assignee = IntegrityHost.SiteManager }));
        var noRole = await host.RefusedAsync(Give(near, IntegrityHost.Operator));
        var given = await host.CaseAsync(Give(near, IntegrityHost.SiteManager));

        otherSite.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_not_allowed"));
        noRole.Should().Be((HttpStatusCode.BadRequest, "integrity.case_assignee_not_allowed"));
        given.GetProperty("case").GetProperty("assignee").GetString().Should().Be(IntegrityHost.SiteManager);
        (await ListAsync(Admin(tenant), "")).Should().HaveCount(2, "the refused case took no flag");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_case_offers_the_people_it_may_be_given_to_and_nobody_else()
    {
        var tenant = await host.ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), mine, IntegrityRules.FuelConsumption));
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), theirs, IntegrityRules.FuelConsumption));
        var flags = await ListAsync(Admin(tenant), "");
        async Task<string> CaseOnAsync(Guid site) => $"{Cases}/{Id((await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Case", flagIds = flags.Where(f => f.GetProperty("siteId").GetGuid() == site).Select(Id).ToArray() }))).GetProperty("case"))}/assignees";
        var (near, far) = (await CaseOnAsync(mine), await CaseOnAsync(theirs));
        async Task<IEnumerable<string?>> OfferedAsync(string path) =>
            (await host.CaseAsync(new(tenant, HttpMethod.Get, path))).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("subject").GetString());

        (await OfferedAsync(near)).Should().Equal("admin-1", "admin-2", IntegrityHost.SiteManager);
        (await OfferedAsync(far)).Should().Equal("admin-1", "admin-2");
        (await host.RefusedAsync(new(tenant, HttpMethod.Get, far) { Subject = IntegrityHost.SiteManager })).Status.Should().Be(HttpStatusCode.NotFound);
        (await host.RefusedAsync(new(tenant, HttpMethod.Get, near) { Subject = IntegrityHost.Operator })).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_resolved_flag_about_a_truck_is_raised_again_when_the_rule_finds_it_again()
    {
        var tenant = await host.ProvisionAsync();
        var (truck, site) = (new FlagSubject("truck", Guid.CreateVersion7()), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(truck, site, IntegrityRules.UnverifiedTruck));

        await ResolveAsync(tenant, (await ListAsync(Admin(tenant), "")).Single(), "explained");
        await host.SyncAsync(tenant, Found(truck, site, IntegrityRules.UnverifiedTruck));

        (await ListAsync(Admin(tenant), "")).Should().ContainSingle("a truck's key stands for whatever happens to it next");
        (await ListAsync(Admin(tenant), "?status=all")).Should().HaveCount(2);
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task No_case_dismisses_a_security_flag_or_calls_a_record_corrected_while_its_flag_holds()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        await host.SyncAsync(tenant, Found(new FlagSubject("signature_envelope", Guid.CreateVersion7()), site, IntegrityRules.UnknownSigner));
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site, IntegrityRules.FuelConsumption));
        var flags = await ListAsync(Admin(tenant), "");

        var security = await ResolveAsync(tenant, flags.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.UnknownSigner), "false_alarm");
        var corrected = await ResolveAsync(tenant, flags.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.FuelConsumption), "data_corrected");

        security.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_security_flag"));
        corrected.Should().Be((HttpStatusCode.UnprocessableEntity, "integrity.case_not_corrected"));
        (await ListAsync(Admin(tenant), "")).Should().HaveCount(2);
    }

    /// <summary>Opens a case on the flag and resolves it.</summary>
    private async Task<(HttpStatusCode Status, string? Code)> ResolveAsync(Guid tenant, JsonElement flag, string resolution)
    {
        var opened = await host.CaseAsync(new(tenant, HttpMethod.Post, Cases, new { title = "Case", flagIds = new[] { Id(flag) } }));
        var path = $"{Cases}/{Id(opened.GetProperty("case"))}/resolve";
        return await host.RefusedAsync(new(tenant, HttpMethod.Post, path, new { resolution, comment = "Looked at." }) { Of = opened });
    }

    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();

    /// <summary>What a rule finds on a subject: one finding, the same every time.</summary>
    private static RuleFindings Found(FlagSubject subject, Guid site, string rule) =>
        new(subject, rule, site, [new Finding("key", [subject], [], new Dictionary<string, string>())]);
}
