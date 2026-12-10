using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.FieldOps.Infrastructure;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Infrastructure;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Trust.Infrastructure;
using Karry.Modules.Verification.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>One PostgreSQL server for the class; each test gets its own migrated database.</summary>
public sealed class FieldOpsDatabase : IAsyncLifetime
{
    public PostgresServer Server { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Server = await PostgresServer.StartAsync();

    public async ValueTask DisposeAsync() => await Server.DisposeAsync();
}

/// <summary>
/// The start and end handlers of a shift entry (ADR-0034) on real PostgreSQL with the real roles, migrations and
/// envelope recorder: each signed fact is stored with its envelope in the upload's transaction, flagged when it needs
/// a look, and refused only for a structural problem.
/// </summary>
[Trait("Story", "US-P2-FO-01")]
public sealed partial class ShiftEntryHandlersTests(FieldOpsDatabase postgres) : IClassFixture<FieldOpsDatabase>, IAsyncLifetime
{
    private static readonly Guid TenantA = Guid.Parse("01970000-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("01970000-0000-7000-8000-00000000000b");
    private static readonly Guid Site = Guid.Parse("01970000-0000-7000-8000-000000000c01");
    private static readonly Guid OtherSite = Guid.Parse("01970000-0000-7000-8000-000000000c02");
    private static readonly Guid Asset = Guid.Parse("01970000-0000-7000-8000-000000000a01");
    private static readonly Guid HourMeter = Guid.Parse("01970000-0000-7000-8000-000000000b01");
    private static readonly Guid Device = Guid.Parse("01970000-0000-7000-8000-000000000d01");
    private static readonly Guid Operator = Guid.Parse("01970000-0000-7000-8000-000000000501");
    private static readonly Guid NextOperator = Guid.Parse("01970000-0000-7000-8000-000000000502");
    private static readonly DateTimeOffset ShiftStart = new(2026, 11, 9, 6, 0, 0, TimeSpan.Zero);
    private static readonly ResolvedShift DayShift = new(new DateOnly(2026, 11, 9), "D", "Day", ShiftStart, ShiftStart.AddHours(8), "Etc/UTC");
    private static readonly string Photo = "sha256:" + new string('a', 64);

    private readonly Meters meters = new();
    private readonly KnownMeterEvents meterEvents = new();
    private readonly Shifts shifts = new();
    private readonly Devices devices = new();
    private readonly Geofence geofence = new();
    private readonly KnownSigners signers = new();
    private KarryDatabase database = null!;
    private ServiceProvider services = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        database = await postgres.Server.NewKarryDatabaseAsync();
        await using (var migrations = new ServiceCollection().AddLogging().AddTrustInfrastructure(database.App).AddFieldOpsInfrastructure(database.App).AddIntegrityInfrastructure(database.App).AddVerificationInfrastructure(database.App).BuildServiceProvider())
        {
            await MigrationRunner.MigrateAsync(migrations, database.Owner, CancellationToken.None);
        }

        services = new ServiceCollection().AddLogging()
            .AddTrustInfrastructure(database.App).AddFieldOpsInfrastructure(database.App).AddIntegrityInfrastructure(database.App).AddVerificationInfrastructure(database.App)
            .AddSingleton<IDeviceDirectory>(devices).AddSingleton<IMeterDirectory>(meters).AddSingleton<IMeterEvents>(meterEvents).AddSingleton<IShiftCalendar>(shifts).AddSingleton<ISiteGeofence>(geofence).AddSingleton<IFieldSigners>(signers)
            .AddSingleton<IAssetDirectory>(new NoChecklistMachines())
            .BuildServiceProvider(validateScopes: true);
        meters.All[HourMeter] = new MeterSummary(HourMeter, Asset, "EX-01", "hours", "ok", [new AssetSiteAssignment(Site, ShiftStart.AddDays(-30))]);
        shifts.Shift = DayShift;
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        devices.Dispose();
        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_start_then_an_end_store_two_versions_each_with_its_envelope_and_ledger_entry()
    {
        var root = Guid.CreateVersion7();

        var start = await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart.AddMinutes(5), "12482.5", new StartOptions
        {
            Remarks = "cold start",
        }));
        var end = await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "12490.0", new EndOptions
        {
            Stoppages = """[{"reason":"weather","minutes":30}]""",
        }));

        start.Should().Be(new HandlerOutcome.Accepted(root));
        end.Should().Be(new HandlerOutcome.Accepted(root));
        var rows = await RowsAsync(TenantA, "SELECT version || '|' || status || '|' || operator_id || '|' || meter_kind || '|' || segment_no || '|' || shift_code || '|' || shift_date || '|' "
            + "|| start_value || '|' || coalesce(end_value::text, '-') || '|' || coalesce(remarks, '-') || '|' || stoppages::text || '|' || estimated FROM fieldops.shift_entries ORDER BY version");
        rows.Should().Equal(
            $"1|Open|{Operator}|hours|1|D|2026-11-09|12482.5|-|cold start|[]|false",
            $"2|Closed|{Operator}|hours|1|D|2026-11-09|12482.5|12490.0|cold start|[{{\"reason\": \"weather\", \"minutes\": 30}}]|false");
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.signature_envelopes")).Should().Be(2);
        (await ScalarAsync<long>(database.Admin, $"SELECT count(*) FROM audit.ledger_entries WHERE event_type = '{EnvelopeLedger.ReceivedEvent}'")).Should().Be(2);
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM fieldops.shift_entries e JOIN audit.signature_envelopes s ON s.envelope_id = e.envelope_id")).Should().Be(2);
    }

    [Fact]
    public async Task Where_the_tablet_was_when_the_start_and_the_end_were_signed_is_kept_on_the_entry()
    {
        var root = Guid.CreateVersion7();

        (await HandleAsync(TenantA, StartShiftEntry.Name, Signed(Record(root, ShiftStart, "10.0"), 1, new SignedContext(Geo: Geo(36.80451234, 10.0056, 12.2)))))
            .Should().Be(new HandlerOutcome.Accepted(root));
        (await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "18.0", new EndOptions { Geo = Geo(-36.8, -10.5, 0) })))
            .Should().Be(new HandlerOutcome.Accepted(root));

        (await RowsAsync(TenantA, "SELECT version || '|' || coalesce(start_latitude || ',' || start_longitude || ',' || start_accuracy_m, '-') || '|' "
            + "|| coalesce(end_latitude || ',' || end_longitude || ',' || end_accuracy_m, '-') FROM fieldops.shift_entries ORDER BY version"))
            .Should().Equal("1|36.804512,10.005600,13|-", "2|36.804512,10.005600,13|-36.800000,-10.500000,0");
    }

    [Fact]
    public async Task A_position_out_of_range_is_refused_with_its_envelope()
    {
        var outcome = await HandleAsync(TenantA, StartShiftEntry.Name, Signed(Record(Guid.CreateVersion7(), ShiftStart, "10.0"), 1, new SignedContext(Geo: Geo(91, 10, 5))));

        outcome.Should().Be(new HandlerOutcome.Rejected(EnvelopeCodes.Invalid, false));
        await NothingWrittenAsync();
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-005")]
    public async Task An_hour_meter_running_beyond_the_segment_going_backwards_or_ending_before_its_start_is_stored_and_flagged()
    {
        // 8 h of real time + 0.5 h tolerance: 8.5 h is fine, 8.6 h is not.
        (await StartAndEndAsync(ShiftStart, "100.0", ShiftStart.AddHours(8), "108.5")).Should().BeOfType<HandlerOutcome.Accepted>();
        (await StartAndEndAsync(ShiftStart, "100.0", ShiftStart.AddHours(8), "108.6")).Should().BeEquivalentTo(Flagged(ShiftEntryFlags.Delta));
        (await StartAndEndAsync(ShiftStart, "100.0", ShiftStart.AddHours(8), "99.9")).Should().BeEquivalentTo(Flagged(ShiftEntryFlags.Delta));
        (await StartAndEndAsync(ShiftStart, "100.0", ShiftStart, "100.0")).Should().BeEquivalentTo(Flagged(ShiftEntryFlags.EndBeforeStart));

        (await RowsAsync(TenantA, "SELECT array_to_string(flags, ',') FROM fieldops.shift_entries WHERE version = 2 ORDER BY end_value, ended_at"))
            .Should().Equal("RULE-FO-02", "END_BEFORE_START", "", "RULE-FO-02");
    }

    [Fact]
    public async Task A_kilometre_meter_is_not_held_to_the_hour_tolerance()
    {
        var kmMeter = Guid.CreateVersion7();
        meters.All[kmMeter] = new MeterSummary(kmMeter, Asset, "EX-01", "km", "ok", [new AssetSiteAssignment(Site, ShiftStart.AddDays(-1))]);
        var root = Guid.CreateVersion7();

        await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart, "1000.0", new StartOptions { Meter = kmMeter }));
        var end = await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "1240.0"));

        end.Should().Be(new HandlerOutcome.Accepted(root));
    }

    [Fact]
    public async Task A_start_in_no_shift_with_a_machine_on_another_site_is_stored_without_a_shift_and_flagged()
    {
        shifts.Shift = null;
        meters.All[HourMeter] = meters.All[HourMeter] with { Sites = [new AssetSiteAssignment(Site, ShiftStart.AddDays(-30)), new AssetSiteAssignment(OtherSite, ShiftStart.AddDays(-1))] };
        var root = Guid.CreateVersion7();

        var outcome = await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart, "10.0"));

        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(root, [ShiftEntryFlags.AssetNotOnSite, ShiftEntryFlags.OutsidePattern]));
        (await RowsAsync(TenantA, "SELECT coalesce(shift_code, '-') || '|' || array_to_string(flags, ',') FROM fieldops.shift_entries"))
            .Should().Equal("-|ASSET_NOT_ON_SITE,SHIFT_OUTSIDE_PATTERN");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-010")]
    public async Task A_start_on_a_failed_meter_is_marked_estimated()
    {
        meters.All[HourMeter] = meters.All[HourMeter] with { Status = "failed" };

        await HandleAsync(TenantA, StartShiftEntry.Name, Start(Guid.CreateVersion7(), ShiftStart, "10.0"));

        (await RowsAsync(TenantA, "SELECT estimated::text FROM fieldops.shift_entries")).Should().Equal("true");
    }

    [Theory]
    [InlineData("startValue", "\"12482.55\"")]
    [InlineData("startValue", "12482.5")]
    [InlineData("startValue", "\"-1.0\"")]
    [InlineData("startValue", "\"10000000.0\"")]
    [InlineData("startValue", "\"01.0\"")]
    [InlineData("fuelStartPercent", "101")]
    [InlineData("startPhoto", "\"sha256:abc\"")]
    [InlineData("startedAt", "\"2026-11-09 06:00\"")]
    [InlineData("remarks", "\"   \"")]
    [InlineData("remarks", "null")]
    [InlineData("operatorId", "\"01970000-0000-7000-8000-000000000999\"")]
    [InlineData("version", "2")]
    public async Task A_start_record_of_the_wrong_shape_is_rejected_for_good_and_nothing_is_written(string field, string json)
    {
        var record = Record(Guid.CreateVersion7(), ShiftStart, "10.0");
        record[field] = JsonNode.Parse(json);

        var outcome = await HandleAsync(TenantA, StartShiftEntry.Name, Signed(record, 1));

        outcome.Should().Be(SignedRecord.Invalid);
        await NothingWrittenAsync();
    }

    [Fact]
    [Trait("TestCase", "TC-P2-SIG-002")]
    public async Task A_record_that_is_not_the_one_the_envelope_names_or_was_signed_for_is_rejected_and_nothing_is_written()
    {
        var root = Guid.CreateVersion7();
        var payload = Signed(Record(root, ShiftStart, "10.0"), 1);
        var changedRecord = payload.DeepClone().AsObject();
        changedRecord["record"]!["startValue"] = "11.0";
        var otherRecordId = Signed(Record(root, ShiftStart, "10.0"), 1);
        otherRecordId["envelope"]!["recordId"] = Guid.CreateVersion7().ToString();
        var badSignature = Signed(Record(Guid.CreateVersion7(), ShiftStart, "10.0"), 1);
        badSignature["envelope"]!["context"]!["appVersion"] = "9.9.9";
        var otherTablet = Signed(Record(Guid.CreateVersion7(), ShiftStart, "10.0"), 1);

        (await HandleAsync(TenantA, StartShiftEntry.Name, changedRecord)).Should().Be(SignedRecord.EnvelopeMismatch);
        (await HandleAsync(TenantA, StartShiftEntry.Name, otherRecordId)).Should().Be(SignedRecord.EnvelopeMismatch);
        (await HandleAsync(TenantA, StartShiftEntry.Name, badSignature)).Should().Be(new HandlerOutcome.Rejected(EnvelopeCodes.SignatureInvalid, false));
        (await HandleAsync(TenantA, StartShiftEntry.Name, otherTablet, new Tablet(Device: Guid.CreateVersion7()))).Should().Be(new HandlerOutcome.Rejected(EnvelopeCodes.DeviceMismatch, false));
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task A_meter_that_is_unknown_or_not_the_machines_is_rejected_for_good()
    {
        var otherAssetMeter = Guid.CreateVersion7();
        meters.All[otherAssetMeter] = meters.All[HourMeter] with { MeterId = otherAssetMeter, AssetId = Guid.CreateVersion7() };

        (await HandleAsync(TenantA, StartShiftEntry.Name, Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions
        {
            Meter = Guid.CreateVersion7(),
        }))).Should().Be(StartShiftEntry.MeterUnknown);
        (await HandleAsync(TenantA, StartShiftEntry.Name, Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions
        {
            Meter = otherAssetMeter,
        }))).Should().Be(StartShiftEntry.MeterUnknown);
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task An_end_before_its_start_is_retried_later_and_an_end_twice_or_a_second_start_is_rejected()
    {
        var root = Guid.CreateVersion7();

        (await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "18.0"))).Should().Be(EndShiftEntry.EntryUnknown);
        EndShiftEntry.EntryUnknown.Retryable.Should().BeTrue();
        (await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart, "10.0"))).Should().Be(new HandlerOutcome.Accepted(root));
        (await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart, "10.0"))).Should().Be(StartShiftEntry.EntryExists);
        (await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "18.0", new EndOptions { Version = 3 }))).Should().Be(EndShiftEntry.VersionConflict);
        (await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "18.0"))).Should().Be(new HandlerOutcome.Accepted(root));
        (await HandleAsync(TenantA, EndShiftEntry.Name, End(root, ShiftStart.AddHours(8), "18.0", new EndOptions { Version = 3 }))).Should().Be(EndShiftEntry.VersionConflict);

        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM fieldops.shift_entries")).Should().Be(2);
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.signature_envelopes")).Should().Be(2);
    }
}
