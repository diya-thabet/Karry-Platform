using System.Globalization;
using System.Net;
using Karry.Modules.Weighbridge.Application;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Weighbridge.Tests.WeighbridgeCalls;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Trucks and haulers over HTTP (US-P3-SAL-04, ADR-0042): one truck per plate however it is typed; the desk finds a truck
/// by any part of its plate; an unknown plate becomes an unverified truck with a review flag that only someone else
/// verifies; every change in the company's ledger.
/// </summary>
[Trait("Story", "US-P3-SAL-04")]
public sealed class TrucksApiTests(WeighbridgeHost host) : IClassFixture<WeighbridgeHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Yesterday => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object Truck(string plate, Guid? hauler = null) => new
    {
        plate,
        haulerId = hauler,
        tare = new { kg = 14_250m, on = Yesterday, method = "weighed" },
        maxPayloadKg = 26_000m,
        axles = "2+3",
    };

    [Fact]
    [Trait("TestCase", "TC-P3-WB-016")]
    public async Task Spaces_dashes_and_case_never_make_a_second_truck_and_the_desk_finds_any_part_of_the_plate()
    {
        var (tenant, token) = await host.CompanyAsync();
        var hauler = await host.CreatedAsync(ApiCall.Post(Haulers, new { name = "Trans Nord" }) with { Token = token });

        var created = await host.SendAsync(ApiCall.Post(Trucks, Truck(" 123  tu 4567 ", hauler)) with { Token = token });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var truck = await Json(created);
        truck.GetProperty("plate").GetString().Should().Be("123 TU 4567");
        truck.GetProperty("plateKey").GetString().Should().Be("123TU4567");
        truck.GetProperty("status").GetString().Should().Be("active");
        truck.GetProperty("tare").GetProperty("kg").GetDecimal().Should().Be(14_250m);
        truck.GetProperty("tare").GetProperty("method").GetString().Should().Be("weighed");
        truck.GetProperty("axles").GetString().Should().Be("2+3");

        foreach (var same in new[] { "123TU4567", "123-tu-4567", "123 Tu 4567" })
        {
            var duplicate = await host.SendAsync(ApiCall.Post(Trucks, Truck(same)) with { Token = token });
            duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict, $"'{same}' is the same plate");
            (await Error(duplicate)).Should().Be("weighbridge.truck_plate_taken");
            (await host.SendAsync(ApiCall.Post(Trucks + "/unknown", new { plate = same }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        await host.SendAsync(ApiCall.Post(Trucks, Truck("88 TU 1234")) with { Token = token });
        (await Items(await host.SendAsync(ApiCall.Get(Trucks + "?plate=4567") with { Token = token }))).Select(t => t.GetProperty("plate").GetString())
            .Should().Equal("123 TU 4567");
        (await Items(await host.SendAsync(ApiCall.Get(Trucks + "?plate=tu") with { Token = token }))).Should().HaveCount(2);
        (await Items(await host.SendAsync(ApiCall.Get($"{Trucks}?haulerId={hauler}") with { Token = token }))).Should().ContainSingle();
        (await host.ScalarAsync<long>($"SELECT count(*) FROM weighbridge.trucks WHERE tenant_id = '{tenant}'")).Should().Be(2);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-017")]
    public async Task An_unknown_plate_at_the_desk_is_unverified_and_flagged_until_someone_else_verifies_it()
    {
        var (tenant, admin) = await host.CompanyAsync();
        var weighmaster = TestTokens.ForTenant(tenant, WeighbridgeHost.Weighmaster);

        var created = await host.SendAsync(ApiCall.Post(Trucks + "/unknown", new { plate = "tn 999 x" }) with { Token = weighmaster });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var truck = await Json(created);
        truck.GetProperty("status").GetString().Should().Be("unverified");
        var id = truck.GetProperty("id").GetGuid();
        (await FlagAsync(tenant, id)).Should().Be(("open", null), "the review flag is raised with the truck, in one transaction");

        (await host.SendAsync(ApiCall.Post($"{Trucks}/{id}/verify") with { Token = weighmaster })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "the person who met the plate does not clear their own flag");

        var changed = await host.SendAsync(ApiCall.Put($"{Trucks}/{id}", Truck("ignored")) with { Token = weighmaster, IfMatch = truck.GetProperty("version").GetString() });
        changed.StatusCode.Should().Be(HttpStatusCode.OK, "the details can be completed at the desk");
        (await Json(changed)).GetProperty("status").GetString().Should().Be("unverified", "completing details is not verifying");

        var verified = await host.SendAsync(ApiCall.Post($"{Trucks}/{id}/verify") with { Token = TestTokens.ForTenant(tenant, WeighbridgeHost.SiteManager) });
        verified.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(verified)).GetProperty("status").GetString().Should().Be("active");
        (await FlagAsync(tenant, id)).Should().Be(("closed", "re-evaluated"));

        (await host.LedgerAsync(tenant)).Should().Be("weighbridge.truck_created.v1,weighbridge.truck_changed.v1,weighbridge.truck_verified.v1");
        _ = admin;
    }

    [Fact]
    public async Task A_registered_truck_raises_no_flag_and_archiving_and_restoring_it_is_ledgered()
    {
        var (tenant, token) = await host.CompanyAsync();
        var id = (await Json(await host.SendAsync(ApiCall.Post(Trucks, Truck("200 TU 1")) with { Token = token }))).GetProperty("id").GetGuid();
        (await host.ScalarAsync<long>($"SELECT count(*) FROM integrity.flags WHERE tenant_id = '{tenant}'")).Should().Be(0);

        (await Json(await host.SendAsync(ApiCall.Post($"{Trucks}/{id}/archive") with { Token = token }))).GetProperty("status").GetString().Should().Be("archived");
        (await Items(await host.SendAsync(ApiCall.Get(Trucks + "?status=active") with { Token = token }))).Should().BeEmpty();
        (await Json(await host.SendAsync(ApiCall.Post($"{Trucks}/{id}/restore") with { Token = token }))).GetProperty("status").GetString().Should().Be("active");
        (await host.LedgerAsync(tenant)).Should().Be("weighbridge.truck_created.v1,weighbridge.truck_archived.v1,weighbridge.truck_restored.v1");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task A_weighbridge_desk_downloads_the_company_s_trucks_an_archived_one_as_a_remove_and_a_field_tablet_none()
    {
        var (tenant, token) = await host.CompanyAsync();
        var kept = (await Json(await host.SendAsync(ApiCall.Post(Trucks, Truck("201 TU 7")) with { Token = token }))).GetProperty("id").GetGuid();
        var archived = (await Json(await host.SendAsync(ApiCall.Post(Trucks, Truck("202 TU 8")) with { Token = token }))).GetProperty("id").GetGuid();
        (await host.SendAsync(ApiCall.Post($"{Trucks}/{archived}/archive") with { Token = token })).IsSuccessStatusCode.Should().BeTrue();
        var desk = new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), Guid.NewGuid()) { Role = "weighbridge" };

        var snapshot = await TruckChangesAsync(tenant, desk, null);
        var delta = await TruckChangesAsync(tenant, desk, DateTimeOffset.UtcNow.AddHours(-1));

        var row = snapshot.Single().Upserts.Cast<Infrastructure.TruckSyncRow>().Single();
        row.Id.Should().Be(kept, "an archived truck is not in a snapshot");
        (row.PlateKey, row.Status, row.TareKg, row.MaxPayloadKg).Should().Be(("201TU7", "active", 14_250m, 26_000m));
        delta.Single().Removes.Should().Equal(archived);
        (await TruckChangesAsync(tenant, desk with { Role = "field" }, null)).Should().BeEmpty("a field tablet gets no trucks");
    }

    public static TheoryData<TruckInput, string> RefusedTrucks => new()
    {
        { Plated("X"), "weighbridge.truck_plate_invalid" },
        { Plated("12 TU 5") with { Tare = Declared(-5m) }, "weighbridge.truck_tare_invalid" },
        { Plated("12 TU 5") with { Tare = Declared(14250.5m) }, "weighbridge.truck_tare_invalid" },
        { Plated("12 TU 5") with { MaxPayloadKg = 0m }, "weighbridge.truck_payload_invalid" },
        { Plated("12 TU 5") with { Axles = "2+3+4+5+6" }, "weighbridge.truck_axles_invalid" },
        { Plated("12 TU 5") with { Axles = "1" }, "weighbridge.truck_axles_invalid" },
    };

    private static TruckInput Plated(string plate) => new(plate, null, null, null, null);

    private static TareInput Declared(decimal kg) => new(kg, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), "declared");

    [Theory]
    [MemberData(nameof(RefusedTrucks))]
    public async Task Invalid_details_are_refused_with_their_code(TruckInput truck, string code)
    {
        var (_, token) = await host.CompanyAsync();

        var refused = await host.SendAsync(ApiCall.Post(Trucks, truck) with { Token = token });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Error(refused)).Should().Be(code);
    }

    [Fact]
    public async Task A_tare_established_in_the_future_or_without_its_method_is_refused()
    {
        var (_, token) = await host.CompanyAsync();
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        (await Error(await host.SendAsync(ApiCall.Post(Trucks, new { plate = "1 TU 1", tare = new { kg = 14000m, on = tomorrow, method = "weighed" } }) with { Token = token })))
            .Should().Be("weighbridge.truck_tare_invalid");
        (await Error(await host.SendAsync(ApiCall.Post(Trucks, new { plate = "1 TU 1", tare = new { kg = 14000m, on = Yesterday, method = "guessed" } }) with { Token = token })))
            .Should().Be("weighbridge.truck_tare_invalid");
    }

    [Fact]
    public async Task Hauler_names_are_unique_however_written_and_an_archived_hauler_takes_no_new_truck()
    {
        var (_, token) = await host.CompanyAsync();
        var created = await Json(await host.SendAsync(ApiCall.Post(Haulers, new { name = "Trans-Nord", phone = "+216 71 000 000" }) with { Token = token }));
        (await host.SendAsync(ApiCall.Post(Haulers, new { name = "trans nord" }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var id = created.GetProperty("id").GetGuid();
        (await host.SendAsync(ApiCall.Put($"{Haulers}/{id}", new { name = "Trans-Nord", status = "archived" }) with { Token = token, IfMatch = created.GetProperty("version").GetString() }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Items(await host.SendAsync(ApiCall.Get(Haulers) with { Token = token }))).Should().BeEmpty();
        var refused = await host.SendAsync(ApiCall.Post(Trucks + "/unknown", new { plate = "5 TU 5", haulerId = id }) with { Token = token });
        (await Error(refused)).Should().Be("weighbridge.truck_hauler_unknown");
    }

    [Fact]
    public async Task Another_company_sees_none_of_my_trucks_and_may_reuse_the_plate()
    {
        var (_, mine) = await host.CompanyAsync();
        var id = (await Json(await host.SendAsync(ApiCall.Post(Trucks, Truck("777 TU 7")) with { Token = mine }))).GetProperty("id").GetGuid();
        var (_, theirs) = await host.CompanyAsync();

        (await host.SendAsync(ApiCall.Get($"{Trucks}/{id}") with { Token = theirs })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Items(await host.SendAsync(ApiCall.Get(Trucks + "?plate=777") with { Token = theirs }))).Should().BeEmpty();
        (await host.SendAsync(ApiCall.Post(Trucks, Truck("777 TU 7")) with { Token = theirs })).StatusCode.Should().Be(HttpStatusCode.Created, "plates are unique per company");
    }

    private async Task<(string Status, string? Reason)> FlagAsync(Guid tenant, Guid truck)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT closed_at IS NULL, close_reason FROM integrity.flags WHERE tenant_id = '{tenant}' AND rule = 'RULE-WB-09' AND subject_type = 'truck' AND subject_id = '{truck}'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue("the flag exists");
        var open = reader.GetBoolean(0);
        var reason = reader.IsDBNull(1) ? null : reader.GetString(1);
        (await reader.ReadAsync(Ct)).Should().BeFalse("one flag per truck");
        return (open ? "open" : "closed", reason);
    }

    private async Task<IReadOnlyList<BuildingBlocks.Sync.SyncDelta>> TruckChangesAsync(Guid tenant, BuildingBlocks.Sync.SyncScope scope, DateTimeOffset? since)
    {
        await using var services = host.ScopeOf(tenant);
        var source = services.ServiceProvider.GetServices<BuildingBlocks.Sync.ISyncSource>().Single(s => s.GetType().Name == "TrucksSync");
        return await source.ChangesAsync(scope, since, TestContext.Current.CancellationToken);
    }
}
