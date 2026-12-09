using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// Fuel given to something that is not a machine (US-P3-FUEL-05, ADR-0046): signed on a tablet with its reason, pending
/// until a site manager decides in the portal, once, never on their own record.
/// </summary>
[Trait("Story", "US-P3-FUEL-05")]
public sealed class OtherUseTests(FuelHost host) : IClassFixture<FuelHost>
{
    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-014")]
    public async Task An_other_use_stands_pending_until_a_site_manager_approves_it_once()
    {
        var yard = await FuelYard.CreateAsync(host);
        var approver = FuelYard.SignedIn(host, yard.Tenant, "user-1");
        var use = OtherUse(yard.StorageId);
        var payload = yard.Tablet.Signed(use, OtherUseRecord.Type, "otherUseId");

        var id = Guid.Parse(use["otherUseId"]!.GetValue<string>());
        (await yard.Tablet.SendAsync(RecordOtherUse.Name, payload)).Should().Be(new HandlerOutcome.Accepted(id));
        (await yard.Tablet.SendAsync(RecordOtherUse.Name, payload)).Should().Be(new HandlerOutcome.Accepted(id));
        (await yard.Tablet.SendAsync(RecordOtherUse.Name, yard.Tablet.Signed(use, OtherUseRecord.Type, "otherUseId"))).Should().Be(new HandlerOutcome.Rejected("fuel.other_use_exists", false));
        var pending = (await Items(yard)).Single();
        (pending.GetProperty("kind").GetString(), pending.GetProperty("litres").GetDecimal(), pending.GetProperty("counterparty").GetString()).Should().Be(("generator", 40m, "Groupe électrogène du chantier"));
        pending.GetProperty("decision").ValueKind.Should().Be(JsonValueKind.Null);

        (await approver.PostAsync($"/api/v1/fuel/other-uses/{id}/decision", new { decision = "approve" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var decided = (await Items(yard)).Single().GetProperty("decision");
        decided.GetProperty("verdict").GetString().Should().Be("approved");
        var again = await approver.PostAsync($"/api/v1/fuel/other-uses/{id}/decision", new { decision = "decline", note = "Changed my mind about this one" });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await FuelYard.Json(again)).GetProperty("code").GetString().Should().Be("fuel.other_use_decided");
    }

    [Fact]
    public async Task A_decision_needs_a_note_to_decline_the_right_person_and_a_verdict_from_the_list()
    {
        var yard = await FuelYard.CreateAsync(host);
        var approver = FuelYard.SignedIn(host, yard.Tenant, "user-1");
        var use = OtherUse(yard.StorageId);
        await yard.Tablet.SendAsync(RecordOtherUse.Name, yard.Tablet.Signed(use, OtherUseRecord.Type, "otherUseId"));
        var url = $"/api/v1/fuel/other-uses/{use["otherUseId"]!.GetValue<string>()}/decision";

        (await approver.PostAsync(url, new { decision = "decline" })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a decline needs a reason");
        (await approver.PostAsync(url, new { decision = "decline", note = "short" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await approver.PostAsync(url, new { decision = "maybe" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var attendant = FuelYard.SignedIn(host, yard.Tenant, FuelHost.Attendant);
        (await attendant.PostAsync(url, new { decision = "approve" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await approver.PostAsync($"/api/v1/fuel/other-uses/{Guid.NewGuid()}/decision", new { decision = "approve" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        host.Reviewers.Link("user-1", yard.Tablet.Signer);
        try
        {
            var own = await approver.PostAsync(url, new { decision = "approve" });
            own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await FuelYard.Json(own)).GetProperty("code").GetString().Should().Be("fuel.approver_is_signer");
        }
        finally
        {
            host.Reviewers.Link("user-1", Guid.Empty);
        }

        var declined = await approver.PostAsync(url, new { decision = "decline", note = "No generator is registered on this site" });
        (await FuelYard.Json(declined)).GetProperty("decision").GetProperty("verdict").GetString().Should().Be("declined");
    }

    [Fact]
    public async Task An_other_use_with_something_off_is_stored_with_its_flags_and_a_wrong_shape_is_refused_for_good()
    {
        var yard = await FuelYard.CreateAsync(host);
        var elsewhere = host.Tablet(yard.Tenant, await FuelYard.SiteAsync(yard.Admin));
        (await elsewhere.SendAsync(RecordOtherUse.Name, elsewhere.Signed(OtherUse(yard.StorageId), OtherUseRecord.Type, "otherUseId"))).Should().BeOfType<HandlerOutcome.Conflict>()
            .Which.Flags.Should().Contain("STORAGE_NOT_ON_SITE");

        var invalid = new HandlerOutcome.Rejected("fuel.other_use_invalid", false);
        var cases = new (string Why, Action<JsonObject> Change)[]
        {
            ("an unknown kind", d => d["kind"] = "tractor"),
            ("no counterparty", d => d["counterparty"] = " "),
            ("a short reason", d => d["reason"] = "short"),
            ("no litres", d => d["litres"] = 0),
            ("too many litres", d => d["litres"] = 50_001),
            ("a bad photo", d => d["photoAfter"] = "nope"),
            ("an extra member", d => d["approved"] = true),
        };

        foreach (var (why, change) in cases)
        {
            var use = OtherUse(yard.StorageId);
            change(use);
            (await yard.Tablet.SendAsync(RecordOtherUse.Name, yard.Tablet.Signed(use, OtherUseRecord.Type, "otherUseId"))).Should().Be(invalid, why);
        }

        (await yard.Tablet.SendAsync(RecordOtherUse.Name, yard.Tablet.Signed(OtherUse(Guid.NewGuid()), OtherUseRecord.Type, "otherUseId"))).Should().Be(new HandlerOutcome.Rejected("fuel.storage_unknown", false));
        var other = yard.Tablet.Signed(OtherUse(yard.StorageId), OtherUseRecord.Type, "otherUseId");
        other["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await yard.Tablet.SendAsync(RecordOtherUse.Name, other)).Should().Be(new HandlerOutcome.Rejected("fuel.envelope_mismatch", false));
    }

    private static JsonObject OtherUse(Guid storage) => new()
    {
        ["otherUseId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["kind"] = "generator",
        ["counterparty"] = "Groupe électrogène du chantier",
        ["litres"] = 40,
        ["reason"] = "Le groupe du chantier est tombé en panne sèche",
        ["totalizerBefore"] = 7000,
        ["totalizerAfter"] = 7040,
        ["at"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["photoBefore"] = "sha256:" + new string('4', 64),
        ["photoAfter"] = "sha256:" + new string('5', 64),
    };

    private static async Task<IReadOnlyList<JsonElement>> Items(FuelYard yard) =>
        [.. (await FuelYard.Json(await yard.Admin.GetAsync($"{yard.Storage}/other-uses"))).GetProperty("items").EnumerateArray()];
}
