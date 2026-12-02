using System.Buffers.Text;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.FieldOps.Infrastructure;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Integrity.Infrastructure;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Trust.Infrastructure;
using Karry.Modules.Verification.Contracts;
using Karry.Modules.Verification.Infrastructure;
using Karry.SharedKernel.Tenancy;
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
public sealed class ShiftEntryHandlersTests(FieldOpsDatabase postgres) : IClassFixture<FieldOpsDatabase>, IAsyncLifetime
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

    [Fact]
    [Trait("Story", "US-P2-FO-05")]
    public async Task A_handover_start_waits_for_the_previous_segment_then_becomes_the_next_segment_signed_by_the_incoming_operator()
    {
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var handover = Start(second, ShiftStart.AddHours(4), "14.0", new StartOptions { Previous = first, Signer = NextOperator });

        (await HandleAsync(TenantA, StartShiftEntry.Name, handover)).Should().Be(StartShiftEntry.PreviousUnknown);
        StartShiftEntry.PreviousUnknown.Retryable.Should().BeTrue();
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(first, ShiftStart, "10.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(first, ShiftStart.AddHours(4), "14.0"));
        (await HandleAsync(TenantA, StartShiftEntry.Name, handover)).Should().Be(new HandlerOutcome.Accepted(second));

        (await RowsAsync(TenantA, $"SELECT segment_no || '|' || operator_id || '|' || previous_root_id FROM fieldops.shift_entries WHERE root_id = '{second}'"))
            .Should().Equal($"2|{NextOperator}|{first}");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-05")]
    [Trait("TestCase", "TC-P2-FO-006")]
    public async Task A_handover_start_that_is_not_the_previous_end_is_stored_and_flagged()
    {
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(first, ShiftStart, "10.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(first, ShiftStart.AddHours(4), "14.0"));

        var outcome = await HandleAsync(TenantA, StartShiftEntry.Name, Start(second, ShiftStart.AddHours(4), "14.5", new StartOptions
        {
            Previous = first,
            Signer = NextOperator,
        }));

        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(second, [ShiftEntryFlags.Continuity]));
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-003")]
    [Trait("TestCase", "TC-P2-FO-007")]
    public async Task A_start_that_is_not_the_meters_last_end_is_stored_and_flagged_and_one_that_is_passes()
    {
        var (day, night, nextDay, early) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(day, ShiftStart, "100.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(day, ShiftStart.AddHours(8), "108.0"));

        var continues = await HandleAsync(TenantA, StartShiftEntry.Name, Start(night, ShiftStart.AddHours(8), "108.0", new StartOptions
        {
            Signer = NextOperator,
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(night, ShiftStart.AddHours(16), "116.0"));
        var lower = await HandleAsync(TenantA, StartShiftEntry.Name, Start(nextDay, ShiftStart.AddDays(1), "115.0"));
        var beforeAnyEnd = await HandleAsync(TenantA, StartShiftEntry.Name, Start(early, ShiftStart.AddDays(-1), "50.0", new StartOptions
        {
            Signer = Guid.CreateVersion7(),
        }));

        continues.Should().Be(new HandlerOutcome.Accepted(night));
        lower.Should().BeEquivalentTo(new HandlerOutcome.Conflict(nextDay, [ShiftEntryFlags.Continuity]), "the night shift ended at 116.0 (TC-P2-FO-007)");
        beforeAnyEnd.Should().Be(new HandlerOutcome.Accepted(early), "no end of the meter comes before it: nothing to compare with");

        var ended = await HandleAsync(TenantA, EndShiftEntry.Name, End(nextDay, ShiftStart.AddDays(1).AddHours(8), "123.0"));
        ended.Should().Be(new HandlerOutcome.Accepted(nextDay), "the end raises nothing new");
        (await RowsAsync(TenantA, $"SELECT version || ':' || array_to_string(flags, ',') FROM fieldops.shift_entries WHERE root_id = '{nextDay}' ORDER BY version"))
            .Should().Equal("1:RULE-FO-01", "2:RULE-FO-01");
    }

    [Fact]
    public async Task A_start_after_a_segment_whose_end_never_came_is_not_compared()
    {
        var (day, forgotten, next) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(day, ShiftStart, "100.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(day, ShiftStart.AddHours(8), "108.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(forgotten, ShiftStart.AddHours(8), "108.0", new StartOptions { Signer = NextOperator }));

        var outcome = await HandleAsync(TenantA, StartShiftEntry.Name, Start(next, ShiftStart.AddDays(1), "116.0", new StartOptions
        {
            Signer = Guid.CreateVersion7(),
        }));

        outcome.Should().Be(new HandlerOutcome.Accepted(next), "the last segment's end is missing (RULE-FO-08, P2.7), so 108.0 is not the value to continue");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-05")]
    public async Task A_segment_whose_end_never_came_does_not_overlap_the_operators_later_shifts()
    {
        var (forgotten, inShift, today) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var otherMeter = Guid.CreateVersion7();
        meters.All[otherMeter] = meters.All[HourMeter] with { MeterId = otherMeter };
        shifts.Shift = null;
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(forgotten, ShiftStart.AddDays(-2), "10.0"));
        shifts.Shift = DayShift with { StartsAt = ShiftStart.AddDays(-1), EndsAt = ShiftStart.AddDays(-1).AddHours(8) };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(inShift, ShiftStart.AddDays(-1), "500.0", new StartOptions { Meter = otherMeter }));
        shifts.Shift = DayShift;

        var late = await HandleAsync(TenantA, StartShiftEntry.Name, Start(today, ShiftStart, "10.0"));

        late.Should().Be(new HandlerOutcome.Accepted(today),
            "a segment without an end runs to its shift's end, or 12 h without a shift; the missing end is RULE-FO-08's business (P2.7)");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-05")]
    [Trait("TestCase", "TC-P2-FO-011")]
    public async Task An_operator_with_a_segment_still_running_on_another_machine_is_flagged_and_one_after_an_end_is_not()
    {
        var otherMeter = Guid.CreateVersion7();
        meters.All[otherMeter] = new MeterSummary(otherMeter, Guid.CreateVersion7(), "DUM-02", "hours", "ok", [new AssetSiteAssignment(Site, ShiftStart.AddDays(-30))]);
        var (excavator, truck, later) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(excavator, ShiftStart, "10.0"));

        var second = await HandleAsync(TenantA, StartShiftEntry.Name, Start(truck, ShiftStart.AddHours(1), "500.0", new StartOptions
        {
            Meter = otherMeter,
            Asset = meters.All[otherMeter].AssetId,
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(excavator, ShiftStart.AddHours(2), "12.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(truck, ShiftStart.AddHours(3), "502.0"));
        var afterBoth = await HandleAsync(TenantA, StartShiftEntry.Name, Start(later, ShiftStart.AddHours(3), "12.0"));

        second.Should().BeEquivalentTo(new HandlerOutcome.Conflict(truck, [ShiftEntryFlags.Overlap]));
        afterBoth.Should().Be(new HandlerOutcome.Accepted(later), "both earlier segments ended by then");
        (await RowsAsync(TenantA, $"SELECT version || ':' || array_to_string(flags, ',') FROM fieldops.shift_entries WHERE root_id = '{truck}' ORDER BY version"))
            .Should().Equal("1:OVERLAP", "2:OVERLAP");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-07")]
    [Trait("TestCase", "TC-P2-FO-007")]
    public async Task A_night_start_that_is_not_the_day_end_opens_an_integrity_flag_on_the_meter_linking_both_entries_and_photos()
    {
        var (meter, day, night) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(day, ShiftStart, "100.0", new StartOptions { Meter = meter }));
        var (dayEnd, nightStart) = ("sha256:" + new string('1', 64), "sha256:" + new string('2', 64));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(day, ShiftStart.AddHours(8), "108.0", new EndOptions { Photo = dayEnd }));

        await HandleAsync(TenantA, StartShiftEntry.Name, Start(night, ShiftStart.AddHours(12), "110.5", new StartOptions
        {
            Meter = meter,
            Signer = NextOperator,
            Photo = nightStart,
        }));

        (await FlagsAsync(TenantA)).Should().Equal(
            $"RULE-FO-01|high|meter|{meter}|{day}>{night}|{Site}|open|[{{\"id\": \"{day}\", \"type\": \"shift_entry\"}}, {{\"id\": \"{night}\", \"type\": \"shift_entry\"}}]"
            + $"|[\"{dayEnd}\", \"{nightStart}\"]|{{\"meterKind\": \"hours\", \"difference\": \"2.5\", \"foundValue\": \"110.5\", \"expectedValue\": \"108.0\"}}");
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.ledger_entries WHERE event_type = 'integrity.flag_opened.v1'")).Should().Be(1,
            "the continuity flag only: every photo here has its capture record and is used once");
        (await RowsAsync(TenantB, "SELECT key FROM integrity.flags")).Should().BeEmpty();
    }

    [Fact]
    [Trait("Story", "US-P2-FO-07")]
    [Trait("TestCase", "TC-P2-FO-008")]
    public async Task A_late_entry_is_compared_with_its_real_neighbours_and_closes_the_gap_it_explains()
    {
        var (meter, monday, tuesday, wednesday) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(monday, ShiftStart, "100.0", new StartOptions { Meter = meter }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(monday, ShiftStart.AddHours(8), "108.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(wednesday, ShiftStart.AddDays(2), "116.0", new StartOptions
        {
            Meter = meter,
            Signer = NextOperator,
        }));
        (await FlagsAsync(TenantA, brief: true)).Should().Equal($"{monday}>{wednesday}|open");

        // Tuesday's entry was kept offline: it arrives last, starts where Monday ended and ends short of Wednesday's start.
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(tuesday, ShiftStart.AddDays(1), "108.0", new StartOptions
        {
            Meter = meter,
            Signer = Guid.CreateVersion7(),
        }));
        (await FlagsAsync(TenantA, brief: true)).Should().Equal(
            [$"{monday}>{wednesday}|re-evaluated"], "Tuesday is still running: nothing to compare Wednesday with yet");
        await HandleAsync(TenantA, EndShiftEntry.Name, End(tuesday, ShiftStart.AddDays(1).AddHours(8), "115.0"));

        (await FlagsAsync(TenantA, brief: true)).Should().Equal($"{monday}>{wednesday}|re-evaluated", $"{tuesday}>{wednesday}|open");
        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.ledger_entries WHERE event_type = 'integrity.flag_closed.v1'")).Should().Be(1);
    }

    [Fact]
    [Trait("Story", "US-P2-AST-01")]
    [Trait("TestCase", "TC-P2-FO-009")]
    public async Task A_meter_replacement_recorded_after_the_entries_closes_the_gap_it_explains()
    {
        var (meter, day, night) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(day, ShiftStart, "12480.0", new StartOptions { Meter = meter }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(day, ShiftStart.AddHours(8), "12488.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(night, ShiftStart.AddHours(12), "3.0", new StartOptions
        {
            Meter = meter,
            Signer = NextOperator,
        }));
        (await FlagsAsync(TenantA, brief: true)).Should().Equal($"{day}>{night}|open");

        // The manager records the replacement in Assets; its outbox hands it to FieldOps in the dispatcher's transaction.
        var replaced = new MeterEventSummary(Guid.CreateVersion7(), meter, "replaced", ShiftStart.AddHours(10), 12488.0m, 3.0m);
        meterEvents.All[meter] = [replaced];
        await InTransactionAsync(TenantA, (scope, connection, transaction) =>
            scope.GetServices<IMeterEventSubscriber>().Single().HandleAsync(replaced, connection, transaction, Ct));
        await InTransactionAsync(TenantA, (scope, connection, transaction) =>
            scope.GetServices<IMeterEventSubscriber>().Single().HandleAsync(replaced, connection, transaction, Ct));

        (await FlagsAsync(TenantA, brief: true)).Should().Equal([$"{day}>{night}|re-evaluated"], "the replacement explains the jump; handing it on twice changes nothing");
    }

    [Fact]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-005")]
    public async Task A_photo_without_its_capture_record_is_flagged_on_its_signed_fact_and_one_with_it_is_not()
    {
        var (bare, captured) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(bare, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            Captured = false,
        }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(captured, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));

        (await RowsAsync(TenantA, "SELECT f.subject_type || '|' || e.root_id || '|' || f.key || '|' || f.severity FROM integrity.flags f "
            + "JOIN fieldops.shift_entries e ON e.envelope_id = f.subject_id WHERE f.rule = 'RULE-FO-05'"))
            .Should().Equal($"signature_envelope|{bare}|start|high");
    }

    [Fact]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-006")]
    public async Task A_photo_used_by_another_entry_or_for_both_ends_of_one_is_flagged_on_the_later_use()
    {
        var (first, second, same) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var shared = "sha256:" + new string('e', 64);
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(first, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            Photo = shared,
        }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(second, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            Photo = shared,
        }));
        var own = "sha256:" + new string('f', 64);
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(same, ShiftStart, "20.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            Photo = own,
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(same, ShiftStart.AddHours(8), "28.0", new EndOptions { Photo = own }));

        (await RowsAsync(TenantA, "SELECT e.root_id || '|' || f.key || '|' || f.related::text || '|' || (f.details->>'sameAsStart') FROM integrity.flags f "
            + "JOIN fieldops.shift_entries e ON e.envelope_id = f.subject_id WHERE f.rule = 'RULE-FO-06' ORDER BY f.opened_at"))
            .Should().Equal(
                $"{second}|start|[{{\"id\": \"{second}\", \"type\": \"shift_entry\"}}, {{\"id\": \"{first}\", \"type\": \"shift_entry\"}}]|false",
                $"{same}|end|[{{\"id\": \"{same}\", \"type\": \"shift_entry\"}}]|true");
    }

    [Fact]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-003")]
    public async Task A_fact_signed_on_a_skewed_clock_is_flagged_and_one_signed_offline_days_ago_is_not()
    {
        var (known, ahead, late) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var now = DateTimeOffset.UtcNow;
        const long hour = 60 * 60 * 1000;

        // The tablet had measured its clock 3 h ahead of the server when the operator signed.
        await HandleAsync(TenantA, StartShiftEntry.Name,
            WithClock(Start(known, ShiftStart, "10.0", new StartOptions
            {
                Meter = FreshMeter(),
                Signer = Guid.CreateVersion7(),
                DeviceTime = DeviceTime(now.AddHours(3)),
            }), -3 * hour));
        // Its clock was moved 3 h forward after the last measure: the fact says it was signed after it arrived.
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(ahead, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            DeviceTime = DeviceTime(now.AddHours(3)),
        }));
        // Signed two days ago on a right clock, sent today: an offline delay, not a skew.
        await HandleAsync(TenantA, StartShiftEntry.Name,
            WithClock(Start(late, ShiftStart, "10.0", new StartOptions
            {
                Meter = FreshMeter(),
                Signer = Guid.CreateVersion7(),
                DeviceTime = DeviceTime(now.AddDays(-2)),
            }), 2_000));

        (await RowsAsync(TenantA, "SELECT e.root_id || '|' || f.key || '|' || f.severity || '|' || (f.details->>'reason') || '|' || (f.details->>'minutesAhead') "
            + "FROM integrity.flags f JOIN fieldops.shift_entries e ON e.envelope_id = f.subject_id WHERE f.rule = 'RULE-FO-03' ORDER BY f.opened_at"))
            .Should().Equal($"{known}|start|medium|offset|180", $"{ahead}|start|medium|ahead|180");
    }

    [Fact]
    public async Task A_clock_member_that_is_not_a_whole_offset_within_a_year_is_refused()
    {
        foreach (var clock in new JsonNode[] { new JsonObject { ["offsetMs"] = 1.5 }, new JsonObject { ["offsetMs"] = "0" }, new JsonObject(), new JsonArray(),
            new JsonObject { ["offsetMs"] = 0, ["at"] = "x" }, new JsonObject { ["offsetMs"] = ClockSkew.MaxOffsetMs + 1 } })
        {
            var payload = Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions { Meter = FreshMeter(), Signer = Guid.CreateVersion7() });
            payload["clock"] = clock;
            (await HandleAsync(TenantA, StartShiftEntry.Name, payload)).Should().Be(SignedRecord.Invalid, clock.ToJsonString());
        }

        await NothingWrittenAsync();
    }

    [Fact]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-004")]
    public async Task A_start_or_end_signed_beyond_the_margin_outside_the_site_is_flagged_and_one_within_it_or_without_a_position_is_not()
    {
        geofence.Outside = latitude => latitude switch { 36.9m => 250m, 36.81m => 200m, _ => 0m };
        var (outside, unknown) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(outside, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
            Geo = Geo(36.9, 10.0, 15),
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(outside, ShiftStart.AddHours(8), "18.0", new EndOptions { Geo = Geo(36.81, 10.0, 8) }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(unknown, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));

        (await RowsAsync(TenantA, "SELECT e.root_id || '|' || f.key || '|' || f.severity || '|' || (f.details->>'metresOutside') || '|' || (f.details->>'accuracyMetres') "
            + "|| '|' || (f.details->>'marginMetres') FROM integrity.flags f JOIN fieldops.shift_entries e ON e.envelope_id = f.subject_id WHERE f.rule = 'RULE-FO-04'"))
            .Should().Equal($"{outside}|start|medium|250|15|200");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-005")]
    public async Task An_end_with_a_delta_out_of_bounds_opens_an_integrity_flag_on_the_entry_and_a_good_one_does_not()
    {
        var (bad, good) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(bad, ShiftStart, "100.0"));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(bad, ShiftStart.AddHours(8), "99.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(good, ShiftStart.AddHours(9), "99.0", new StartOptions { Signer = NextOperator }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(good, ShiftStart.AddHours(17), "107.0"));

        (await RowsAsync(TenantA, "SELECT rule || '|' || subject_type || '|' || subject_id || '|' || key || '|' || details::text FROM integrity.flags WHERE rule = 'RULE-FO-02'"))
            .Should().Equal($"RULE-FO-02|shift_entry|{bad}|delta|{{\"delta\": \"-1.0\", \"minutes\": \"480\", \"endValue\": \"99.0\", \"meterKind\": \"hours\", \"startValue\": \"100.0\", \"toleranceHours\": \"0.5\"}}");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-005")]
    public async Task The_integrity_flag_of_a_delta_follows_the_company_tolerance_while_the_entry_keeps_the_tablet_rule()
    {
        // US-P2-INT-01 AC3: the company allows 1 h beyond the real length (the catalogue: 0.5 h).
        await ExecuteAsync(database.Admin, $"INSERT INTO integrity.rule_settings (id, tenant_id, rule, enabled, thresholds, changed_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{TenantA}', 'RULE-FO-02', true, '{{\"toleranceHours\": 1.0}}', now())");
        var (within, beyond) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(within, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(within, ShiftStart.AddHours(8), "18.8"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(beyond, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(beyond, ShiftStart.AddHours(8), "19.1"));

        (await RowsAsync(TenantA, "SELECT subject_id || '|' || (details->>'toleranceHours') FROM integrity.flags WHERE rule = 'RULE-FO-02'")).Should().Equal($"{beyond}|1.0");
        (await RowsAsync(TenantA, $"SELECT array_to_string(flags, ',') FROM fieldops.shift_entries WHERE root_id = '{within}' AND version = 2"))
            .Should().Equal("RULE-FO-02");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-SIG-007")]
    public async Task Entries_are_append_only_and_another_company_does_not_see_them()
    {
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(Guid.CreateVersion7(), ShiftStart, "10.0"));

        foreach (var sql in new[] { "UPDATE fieldops.shift_entries SET start_value = 11", "DELETE FROM fieldops.shift_entries", "TRUNCATE fieldops.shift_entries" })
        {
            await FluentActions.Awaiting(() => RowsAsync(TenantA, sql)).Should().ThrowAsync<PostgresException>(sql);
        }

        await FluentActions.Awaiting(() => ExecuteAsync(database.Owner, $"SELECT set_config('app.tenant_id', '{TenantA}', false); UPDATE fieldops.shift_entries SET start_value = 11"))
            .Should().ThrowAsync<PostgresException>("the trigger refuses even the owner");
        (await RowsAsync(TenantB, "SELECT root_id::text FROM fieldops.shift_entries")).Should().BeEmpty();
        (await RowsAsync(TenantA, "SELECT start_value::text FROM fieldops.shift_entries")).Should().Equal("10.0");
    }

    [Fact]
    public async Task A_command_may_carry_its_evidence_list_and_capture_records_and_nothing_else()
    {
        // As the field app sends it (signShiftEntry.ts): the sync module's evidence list and the photos' capture records.
        var withEvidence = Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions { Meter = Guid.CreateVersion7(), Signer = Guid.CreateVersion7() });
        meters.All[Guid.Parse(withEvidence["record"]!["meterId"]!.GetValue<string>())] = meters.All[HourMeter] with { MeterId = Guid.Parse(withEvidence["record"]!["meterId"]!.GetValue<string>()) };
        withEvidence["evidence"] = JsonNode.Parse($$"""[{"sha256":"{{new string('a', 64)}}","size":10,"contentType":"image/webp"}]""");
        withEvidence["captures"] = JsonNode.Parse($$"""[{"sha256":"{{new string('a', 64)}}","capturedAt":"2026-11-09T06:00:00Z","deviceId":"d","appVersion":"1","width":1600,"height":1200}]""");
        var unknown = Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions { Signer = Guid.CreateVersion7() });
        unknown["note"] = "not read by anyone";
        var badCaptures = Start(Guid.CreateVersion7(), ShiftStart, "10.0", new StartOptions { Signer = Guid.CreateVersion7() });
        badCaptures["captures"] = "one";

        (await HandleAsync(TenantA, StartShiftEntry.Name, withEvidence)).Should().BeOfType<HandlerOutcome.Accepted>();
        (await HandleAsync(TenantA, StartShiftEntry.Name, unknown)).Should().Be(SignedRecord.Invalid);
        (await HandleAsync(TenantA, StartShiftEntry.Name, badCaptures)).Should().Be(SignedRecord.Invalid);
    }
    [Fact]
    [Trait("Story", "US-P2-FO-04")]
    public async Task The_tablet_pulls_each_meters_last_end_and_its_running_segment_of_its_own_site_only()
    {
        var (first, second, elsewhere, otherCompany) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (siteMeter, awayMeter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[siteMeter] = meters.All[HourMeter] with { MeterId = siteMeter };
        meters.All[awayMeter] = meters.All[HourMeter] with { MeterId = awayMeter, Sites = [new AssetSiteAssignment(OtherSite, ShiftStart.AddDays(-30))] };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(first, ShiftStart, "100.0", new StartOptions { Meter = siteMeter }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(first, ShiftStart.AddHours(4), "104.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(second, ShiftStart.AddHours(4), "104.0", new StartOptions
        {
            Meter = siteMeter,
            Previous = first,
            Signer = NextOperator,
        }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(elsewhere, ShiftStart, "7.0", new StartOptions
        {
            Meter = awayMeter,
            Signer = Guid.CreateVersion7(),
        }), new Tablet(Site: OtherSite));
        await HandleAsync(TenantB, StartShiftEntry.Name, Start(otherCompany, ShiftStart, "1.0", new StartOptions
        {
            Meter = siteMeter,
            Signer = Guid.CreateVersion7(),
        }));

        var delta = await MeterStatesAsync(TenantA, since: null);

        delta.Name.Should().Be("meterStates");
        delta.Removes.Should().BeEmpty();
        delta.Upserts.Should().BeEquivalentTo([new MeterStateSyncRow(
            siteMeter,
            new MeterEndRow(first, "104.0", ShiftStart.AddHours(4)),
            new OpenSegmentRow(second, 1, NextOperator, ShiftStart.AddHours(4), "104.0", DayShift.Date, DayShift.Code))]);
    }

    [Fact]
    [Trait("Story", "US-P2-FO-04")]
    public async Task A_segment_never_ended_is_not_running_once_a_later_one_started_and_a_delta_sends_only_meters_that_changed()
    {
        var (forgotten, later, quiet) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (meter, quietMeter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        meters.All[quietMeter] = meters.All[HourMeter] with { MeterId = quietMeter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(quiet, ShiftStart, "50.0", new StartOptions
        {
            Meter = quietMeter,
            Signer = Guid.CreateVersion7(),
        }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(forgotten, ShiftStart, "10.0", new StartOptions { Meter = meter }));
        var cursor = DateTimeOffset.UtcNow;
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(later, ShiftStart.AddHours(8), "18.0", new StartOptions
        {
            Meter = meter,
            Signer = NextOperator,
        }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(later, ShiftStart.AddHours(16), "26.0"));

        var delta = await MeterStatesAsync(TenantA, since: cursor);

        delta.Upserts.Should().BeEquivalentTo([new MeterStateSyncRow(meter, new MeterEndRow(later, "26.0", ShiftStart.AddHours(16)), null)],
            "the latest started segment ended; the forgotten one does not count as running any more, and the quiet meter did not change");
        (await MeterStatesAsync(TenantA, since: DateTimeOffset.UtcNow.AddMinutes(1))).Upserts.Should().BeEmpty();
    }

    [Fact]
    public async Task A_meter_whose_new_entries_are_on_another_site_is_removed_from_the_tablet()
    {
        var movedMeter = Guid.CreateVersion7();
        meters.All[movedMeter] = meters.All[HourMeter] with { MeterId = movedMeter, Sites = [new AssetSiteAssignment(OtherSite, ShiftStart.AddDays(-30))] };
        var cursor = DateTimeOffset.UtcNow;
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(Guid.CreateVersion7(), ShiftStart, "70.0", new StartOptions
        {
            Meter = movedMeter,
            Signer = Guid.CreateVersion7(),
        }), new Tablet(Site: OtherSite));

        var delta = await MeterStatesAsync(TenantA, since: cursor);

        delta.Upserts.Should().BeEmpty();
        delta.Removes.Should().Equal(movedMeter);
    }

    private static HandlerOutcome.Conflict Flagged(string flag) => new(null, [flag]);

    [Fact]
    [Trait("Story", "US-P2-VER-04")]
    [Trait("TestCase", "TC-P2-VER-004")]
    public async Task A_correction_is_a_new_version_with_its_author_and_reason_the_meters_flags_follow_it_and_a_big_change_is_material()
    {
        var (meter, day, night) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(day, ShiftStart, "100.0", new StartOptions { Meter = meter }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(day, ShiftStart.AddHours(8), "108.0"));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(night, ShiftStart.AddHours(12), "110.0", new StartOptions
        {
            Meter = meter,
            Signer = NextOperator,
        }));
        (await FlagsAsync(TenantA, brief: true)).Should().Equal($"{day}>{night}|open");

        async Task<CorrectionOutcome> CorrectAsync(Guid root, int version, Dictionary<string, string> fields)
        {
            CorrectionOutcome? outcome = null;
            await InTransactionAsync(TenantA, async (scope, connection, transaction) =>
                outcome = await scope.GetServices<IReviewableRecords>().Single().CorrectAsync(connection, transaction, new CorrectionRequest
                {
                    RecordId = root,
                    Version = version,
                    Fields = fields,
                    Reason = "Photo shows 110.0",
                    Actor = "ctl-1",
                    Thresholds = new CorrectionThresholds(2m, 0.05m),
                }, Ct));
            return outcome!;
        }

        var material = await CorrectAsync(day, 2, new() { ["endValue"] = "110.0" });
        var moved = await CorrectAsync(day, 2, new() { ["fuelEndPercent"] = "35" });
        var notCorrectable = await CorrectAsync(day, 3, new() { ["assetId"] = Guid.CreateVersion7().ToString() });
        var small = await CorrectAsync(day, 3, new() { ["fuelEndPercent"] = "35" });

        material.Should().BeOfType<CorrectionOutcome.Corrected>().Which.Should().Match<CorrectionOutcome.Corrected>(c =>
            c.Version == 3 && c.Material && c.Hash.StartsWith("sha256:", StringComparison.Ordinal) && c.Changes.Single().Before == "108.0" && c.Changes.Single().After == "110.0");
        moved.Should().BeOfType<CorrectionOutcome.Moved>("version 2 is no longer the latest");
        notCorrectable.Should().BeOfType<CorrectionOutcome.Refused>().Which.Code.Should().Be("verification.field_not_correctable");
        small.Should().BeOfType<CorrectionOutcome.Corrected>().Which.Material.Should().BeFalse("fuel only: the meter's Δ did not move");
        (await RowsAsync(TenantA, $"SELECT version || '|' || coalesce(end_value::text, '') || '|' || coalesce(corrected_by, '-') || '|' || (envelope_id = '{Guid.Empty}') FROM fieldops.shift_entries "
            + $"WHERE root_id = '{day}' ORDER BY version")).Should().Equal("1||-|false", "2|108.0|-|false", "3|110.0|ctl-1|true", "4|110.0|ctl-1|true");
        (await FlagsAsync(TenantA, brief: true)).Should().Equal([$"{day}>{night}|re-evaluated"], "the corrected end continues into the night start");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-02")]
    [Trait("TestCase", "TC-P2-VER-001")]
    public async Task Whether_a_person_drove_a_machine_during_a_window_follows_their_segments_on_it_and_a_running_one_counts()
    {
        var (driver, ended, running) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var otherAsset = Guid.CreateVersion7();
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(ended, ShiftStart, "100.0", new StartOptions { Meter = FreshMeter(), Signer = driver }));
        await HandleAsync(TenantA, EndShiftEntry.Name, End(ended, ShiftStart.AddHours(8), "108.0"));
        shifts.Shift = null; // no shift: a segment without an end runs 12 h (MaxOpenRun)
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(running, ShiftStart.AddDays(1), "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = driver,
        }));

        async Task<bool> Drove(Guid person, Guid asset, DateTimeOffset from, DateTimeOffset? to)
        {
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(TenantA));
            return await scope.ServiceProvider.GetServices<Karry.Modules.Verification.Contracts.IReviewableRecords>().Single().OperatedAsync(person, asset, from, to, Ct);
        }

        (await Drove(driver, Asset, ShiftStart.AddHours(7), ShiftStart.AddHours(9))).Should().BeTrue("the ended segment runs until 14:00");
        (await Drove(driver, Asset, ShiftStart.AddHours(8), ShiftStart.AddHours(10))).Should().BeFalse("it ended when this window starts");
        (await Drove(driver, Asset, ShiftStart.AddDays(1).AddHours(3), ShiftStart.AddDays(1).AddHours(4))).Should().BeTrue("a running segment still holds the machine");
        (await Drove(driver, otherAsset, ShiftStart.AddHours(7), ShiftStart.AddHours(9))).Should().BeFalse("another machine");
        (await Drove(Guid.CreateVersion7(), Asset, ShiftStart.AddHours(7), ShiftStart.AddHours(9))).Should().BeFalse("another person");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-08")]
    public async Task A_segment_still_open_an_hour_after_its_shift_ended_is_flagged_once_and_its_end_closes_the_flag()
    {
        var root = Guid.CreateVersion7();
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, ShiftStart.AddMinutes(5), "100.0", new StartOptions { Meter = FreshMeter() }));
        var shiftEnd = ShiftStart.AddHours(8);

        async Task<int> Check(DateTimeOffset now)
        {
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(TenantA));
            return await scope.ServiceProvider.GetRequiredService<MissingEndCheck>().RunAsync(now, Ct);
        }

        async Task<List<string>> Flags() => await RowsAsync(TenantA,
            $"SELECT key || '|' || coalesce(close_reason, 'open') || '|' || (details->>'graceMinutes') FROM integrity.flags WHERE rule = 'RULE-FO-08' AND subject_id = '{root}'");

        var early = await Check(shiftEnd.AddMinutes(59));
        var flaggedNow = await Check(shiftEnd.AddMinutes(61));
        await Check(shiftEnd.AddMinutes(90));
        var raised = await Flags();
        await HandleAsync(TenantA, EndShiftEntry.Name, End(root, shiftEnd.AddMinutes(95), "108.0"));

        early.Should().Be(0, "within the hour of grace");
        flaggedNow.Should().Be(1);
        raised.Should().Equal(["missing_end|open|60"], "raised once, however often the check runs");
        (await Flags()).Should().Equal(["missing_end|re-evaluated|60"], "the end arrived");
        (await Check(shiftEnd.AddHours(3))).Should().Be(0, "an ended segment is not looked at");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-08")]
    public async Task A_company_that_switched_the_missing_end_rule_off_gets_no_flag()
    {
        var root = Guid.CreateVersion7();
        await HandleAsync(TenantB, StartShiftEntry.Name, Start(root, ShiftStart.AddMinutes(5), "100.0", new StartOptions { Meter = FreshMeter() }));
        await ExecuteAsAdminAsync(
            $"INSERT INTO integrity.rule_settings (id, tenant_id, rule, enabled, thresholds, changed_at, changed_by) VALUES (gen_random_uuid(), '{TenantB}', 'RULE-FO-08', false, '{{}}', now(), 'admin')");

        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(TenantB));
        var checkedCount = await scope.ServiceProvider.GetRequiredService<MissingEndCheck>().RunAsync(ShiftStart.AddHours(10), Ct);

        checkedCount.Should().Be(0);
        (await ScalarAsync<long>(database.Admin, $"SELECT count(*) FROM integrity.flags WHERE rule = 'RULE-FO-08' AND tenant_id = '{TenantB}'")).Should().Be(0);
    }

    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task Who_signed_a_gaps_entries_is_any_version_s_operator_of_this_company_only()
    {
        var (driver, entry) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(entry, ShiftStart, "100.0", new StartOptions { Meter = FreshMeter(), Signer = driver }));

        async Task<bool> TookPart(Guid tenant, Guid person, params FlagSubject[] related)
        {
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
            return await scope.ServiceProvider.GetRequiredService<IFlagParticipants>().TookPartAsync(person, related, Ct);
        }

        (await TookPart(TenantA, driver, new FlagSubject("shift_entry", Guid.CreateVersion7()), new FlagSubject("shift_entry", entry))).Should().BeTrue();
        (await TookPart(TenantA, Guid.CreateVersion7(), new FlagSubject("shift_entry", entry))).Should().BeFalse("another person");
        (await TookPart(TenantA, driver, new FlagSubject("meter", entry))).Should().BeFalse("not an entry");
        (await TookPart(TenantB, driver, new FlagSubject("shift_entry", entry))).Should().BeFalse("another company never sees the entry");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-02")]
    public async Task An_ended_entry_is_submitted_for_review_once_bound_to_the_hash_its_operator_signed_and_a_start_alone_is_not()
    {
        var (ended, running) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(ended, ShiftStart, "100.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));
        var end = End(ended, ShiftStart.AddHours(8), "99.0");
        await HandleAsync(TenantA, EndShiftEntry.Name, end);
        await HandleAsync(TenantA, EndShiftEntry.Name, end);
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(running, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = Guid.CreateVersion7(),
        }));

        var signedHash = end["envelope"]!["payloadHash"]!.GetValue<string>();
        (await RowsAsync(TenantA, "SELECT i.record_id || '|' || i.record_version || '|' || i.record_hash || '|' || i.status || '|' || (i.produced_by = e.operator_id) "
            + "|| '|' || i.flags::text FROM verification.review_items i JOIN fieldops.shift_entries e ON e.root_id = i.record_id AND e.version = i.record_version"))
            .Should().Equal($"{ended}|2|{signedHash}|pending|true|[\"RULE-FO-02\"]");
        (await RowsAsync(TenantB, "SELECT record_id::text FROM verification.review_items")).Should().BeEmpty();
    }

    [Fact]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-009")]
    public async Task A_fact_signed_by_someone_the_sites_tablets_do_not_unlock_for_is_stored_and_flagged_with_the_reason()
    {
        var (stranger, gone, fine) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (strangerEntry, goneEntry, fineEntry) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var deactivatedAt = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        signers.Refused[stranger] = new FieldSignerRefusal(FieldSignerRefusals.Unknown);
        signers.Refused[gone] = new FieldSignerRefusal(FieldSignerRefusals.Deactivated, deactivatedAt);

        (await HandleAsync(TenantA, StartShiftEntry.Name, Start(strangerEntry, ShiftStart, "10.0", new StartOptions
        {
            Meter = FreshMeter(),
            Signer = stranger,
        })))
            .Should().BeOfType<HandlerOutcome.Accepted>("a signed fact is never refused for who signed it: it is flagged");
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(goneEntry, ShiftStart, "10.0", new StartOptions { Meter = FreshMeter(), Signer = gone }));
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(fineEntry, ShiftStart, "10.0", new StartOptions { Meter = FreshMeter(), Signer = fine }));
        // The end is signed by the operator of the tablet; the stranger's entry is ended by an allowed person.
        await HandleAsync(TenantA, EndShiftEntry.Name, End(strangerEntry, ShiftStart.AddHours(8), "18.0"));

        (await RowsAsync(TenantA, "SELECT e.root_id || '|' || f.key || '|' || f.severity || '|' || (f.details->>'reason') || '|' || (f.details->>'signer') || '|' "
            + "|| coalesce(f.details->>'deactivatedAt', '-') FROM integrity.flags f JOIN (SELECT DISTINCT envelope_id, root_id FROM fieldops.shift_entries) e "
            + "ON e.envelope_id = f.subject_id WHERE f.rule = 'RULE-FO-09' ORDER BY f.opened_at"))
            .Should().Equal(
                $"{strangerEntry}|start|critical|unknown|{stranger}|-",
                $"{goneEntry}|start|critical|deactivated|{gone}|{deactivatedAt.ToUniversalTime():O}");
        (await RowsAsync(TenantA, "SELECT count(*)::text FROM fieldops.shift_entries")).Should().Equal("4");
    }

    /// <summary>
    /// The generator of P2.7's "done when" (plan §1): shift histories on several meters, each signed start and end
    /// carrying anomalies planted at random (a start that does not continue the meter, a delta out of bounds, a skewed
    /// clock, a position outside the site, a photo without its capture record, a photo already used, a signer the site's
    /// tablets do not unlock for), go through the real
    /// handlers in shift order; the company's open integrity flags are then exactly the planted anomalies, and only those.
    /// Seeded, so a failure replays.
    /// </summary>
    [Theory]
    [Trait("Story", "US-P2-INT-01")]
    [Trait("TestCase", "TC-P2-INT-001")]
    [Trait("TestCase", "TC-P2-INT-002")]
    [Trait("TestCase", "TC-P2-INT-003")]
    [Trait("TestCase", "TC-P2-INT-004")]
    [Trait("TestCase", "TC-P2-INT-005")]
    [Trait("TestCase", "TC-P2-INT-006")]
    [InlineData(20261120)]
    [InlineData(7)]
    [InlineData(1337)]
    public async Task Every_planted_anomaly_comes_out_as_its_flag_and_nothing_else_does(int seed)
    {
        var planter = new AnomalyPlanter(new Random(seed), DateTimeOffset.UtcNow);
        geofence.Outside = latitude => latitude == 36.9m ? 250m : 0m;
        for (var m = 0; m < 4; m++)
        {
            await PlantHistoryAsync(planter, FreshMeter());
        }

        var flags = await RowsAsync(TenantA, "SELECT f.rule || '|' || coalesce(e.root_id, f.subject_id) || '|' || f.key FROM integrity.flags f "
            + "LEFT JOIN (SELECT DISTINCT envelope_id, root_id FROM fieldops.shift_entries) e ON e.envelope_id = f.subject_id WHERE f.closed_at IS NULL");
        flags.Should().BeEquivalentTo(planter.Expected, $"seed {seed} planted {planter.Summary}");
        planter.Planted.Keys.Should().BeEquivalentTo(
            ["RULE-FO-01", "RULE-FO-02", "RULE-FO-03", "RULE-FO-04", "RULE-FO-05", "RULE-FO-06", "RULE-FO-09"], "each seed plants every rule of a signed fact");
    }

    /// <summary>One meter's history: 2 to 5 shifts in order, each a start and an end (the last one maybe still running).</summary>
    private async Task PlantHistoryAsync(AnomalyPlanter planter, Guid meter)
    {
        var shifts = planter.Random.Next(2, 6);
        (Guid Root, decimal End)? before = null;
        for (var i = 0; i < shifts; i++)
        {
            var segment = new PlantedSegment(Guid.CreateVersion7(), meter, ShiftStart.AddHours(12 * i));
            var startValue = planter.StartValue(meter, before, segment.Root);
            await PlantStartAsync(planter, segment, startValue);

            // Every segment ends but the last one in about half the histories: a running segment is not compared.
            if (i == shifts - 1 && planter.Random.Next(2) == 0)
            {
                break;
            }

            var endValue = Math.Max(0m, startValue + planter.Delta(segment.Root));
            await PlantEndAsync(planter, segment, endValue);
            before = (segment.Root, endValue);
        }
    }

    private async Task PlantStartAsync(AnomalyPlanter planter, PlantedSegment segment, decimal startValue)
    {
        var signer = Guid.CreateVersion7();
        if (planter.Flag("RULE-FO-09", segment.Root, "start"))
        {
            signers.Refused[signer] = new FieldSignerRefusal(FieldSignerRefusals.NotOnSite);
        }

        var facts = planter.Facts(segment.Root, "start");
        var start = Start(segment.Root, segment.StartedAt, Text(startValue), new StartOptions
        {
            Meter = segment.Meter,
            Signer = signer,
            Photo = facts.Photo,
            Captured = facts.Captured,
            Geo = facts.Geo,
            DeviceTime = facts.DeviceTime,
        });
        (await HandleAsync(TenantA, StartShiftEntry.Name, start)).Should().NotBeOfType<HandlerOutcome.Rejected>();
    }

    private async Task PlantEndAsync(AnomalyPlanter planter, PlantedSegment segment, decimal endValue)
    {
        var facts = planter.Facts(segment.Root, "end");
        var end = End(segment.Root, segment.StartedAt.AddHours(8), Text(endValue), new EndOptions
        {
            Photo = facts.Photo,
            Captured = facts.Captured,
            Geo = facts.Geo,
            DeviceTime = facts.DeviceTime,
        });
        (await HandleAsync(TenantA, EndShiftEntry.Name, end)).Should().NotBeOfType<HandlerOutcome.Rejected>();
    }

    private sealed record PlantedSegment(Guid Root, Guid Meter, DateTimeOffset StartedAt);

    /// <summary>What a signed fact carries in the seeded test: its photo and, when planted, an anomaly of its own.</summary>
    private sealed record PlantedFacts(string Photo, bool Captured, JsonObject? Geo, string? DeviceTime);

    /// <summary>
    /// Plants anomalies at random and records the flag each must open. The draws happen in a fixed order, so a seed always
    /// plants the same anomalies.
    /// </summary>
    private sealed class AnomalyPlanter(Random random, DateTimeOffset now)
    {
        private readonly List<string> used = [];

        public Random Random => random;

        public List<string> Expected { get; } = [];

        public Dictionary<string, int> Planted { get; } = new(StringComparer.Ordinal);

        public string Summary => string.Join(", ", Planted.Select(p => $"{p.Key} ×{p.Value}"));

        public bool Plant(string rule, double chance)
        {
            var yes = random.NextDouble() < chance;
            if (yes)
            {
                Planted[rule] = Planted.GetValueOrDefault(rule) + 1;
            }

            return yes;
        }

        /// <summary>An anomaly on one signed fact: the flag's subject is its envelope, its key the part (start or end).</summary>
        public bool Flag(string rule, Guid root, string part)
        {
            var yes = Plant(rule, 0.15);
            if (yes)
            {
                Expected.Add($"{rule}|{root}|{part}");
            }

            return yes;
        }

        /// <summary>The photo, then a missing capture record, a position outside the site and a skewed clock, in that order.</summary>
        public PlantedFacts Facts(Guid root, string part) => new(
            Photo(root, part),
            !Flag("RULE-FO-05", root, part),
            Flag("RULE-FO-04", root, part) ? Geo(36.9, 10.0, 15) : null,
            Flag("RULE-FO-03", root, part) ? DeviceTime(now.AddHours(3)) : null);

        /// <summary>A photo of an earlier entry, now and then; otherwise a fresh one.</summary>
        private string Photo(Guid root, string part)
        {
            if (used.Count > 0 && Plant("RULE-FO-06", 0.1))
            {
                Expected.Add($"RULE-FO-06|{root}|{part}");
                return used[random.Next(used.Count)];
            }

            var photo = NextPhoto();
            used.Add(photo);
            return photo;
        }

        /// <summary>The meter's last end (a random first value), or now and then a start that does not continue it.</summary>
        public decimal StartValue(Guid meter, (Guid Root, decimal End)? before, Guid root)
        {
            var due = before?.End ?? 1000m + random.Next(0, 5000);
            if (before is not { } previous || !Plant("RULE-FO-01", 0.3))
            {
                return due;
            }

            var value = due + (random.Next(1, 200) / 10m * (random.Next(2) == 0 ? -1 : 1));
            Expected.Add($"RULE-FO-01|{meter}|{previous.Root}>{root}");
            return value < 0 ? due + 1m : value;
        }

        /// <summary>An ordinary 0 to 8 hours, or now and then a delta out of bounds (negative, or beyond 8.5 h).</summary>
        public decimal Delta(Guid root)
        {
            var delta = random.Next(0, 81) / 10m;
            if (!Plant("RULE-FO-02", 0.25))
            {
                return delta;
            }

            Expected.Add($"RULE-FO-02|{root}|delta");
            return random.Next(2) == 0 ? -random.Next(1, 50) / 10m : 8.5m + (random.Next(1, 100) / 10m);
        }
    }

    private static string Text(decimal value) => value.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Geo(double lat, double lon, double accuracy) => new() { ["lat"] = lat, ["lon"] = lon, ["acc"] = accuracy };

    /// <summary>The tablet's clock offset as it knew it when signing (server − tablet), beside the signed record.</summary>
    private static JsonObject WithClock(JsonObject payload, long offsetMs)
    {
        payload["clock"] = new JsonObject { ["offsetMs"] = offsetMs };
        return payload;
    }

    private static string DeviceTime(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);

    private Guid FreshMeter()
    {
        var meter = Guid.CreateVersion7();
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        return meter;
    }

    /// <summary>One segment on a fresh meter by a fresh operator, so continuity and overlaps stay out of the way.</summary>
    private async Task<HandlerOutcome> StartAndEndAsync(DateTimeOffset startedAt, string startValue, DateTimeOffset endedAt, string endValue)
    {
        var (root, meter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        meters.All[meter] = meters.All[HourMeter] with { MeterId = meter };
        await HandleAsync(TenantA, StartShiftEntry.Name, Start(root, startedAt, startValue, new StartOptions
        {
            Meter = meter,
            Signer = Guid.CreateVersion7(),
        }));
        return await HandleAsync(TenantA, EndShiftEntry.Name, End(root, endedAt, endValue)) switch
        {
            HandlerOutcome.Conflict conflict => conflict with { RecordId = null },
            var other => other,
        };
    }

    private static JsonObject Record(Guid root, DateTimeOffset startedAt, string startValue) => new()
    {
        ["rootId"] = root.ToString(),
        ["version"] = 1,
        ["assetId"] = Asset.ToString(),
        ["meterId"] = HourMeter.ToString(),
        ["startedAt"] = startedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        ["startValue"] = startValue,
        ["fuelStartPercent"] = 75,
        ["startPhoto"] = Photo,
    };

    /// <summary>What a start command may change from the ordinary one: the operator's own, on the hour meter, with a fresh captured photo.</summary>
    private sealed record StartOptions
    {
        public Guid? Meter { get; init; }

        public Guid? Previous { get; init; }

        public string? Remarks { get; init; }

        public Guid? Signer { get; init; }

        public Guid? Asset { get; init; }

        public string? Photo { get; init; }

        public bool Captured { get; init; } = true;

        public JsonObject? Geo { get; init; }

        public string? DeviceTime { get; init; }
    }

    /// <summary>What an end command may change from the ordinary one: no stoppages, a fresh captured photo.</summary>
    private sealed record EndOptions
    {
        /// <summary>The version the end records (2: the version every start makes).</summary>
        public int Version { get; init; } = 2;

        public string? Stoppages { get; init; }

        public JsonObject? Geo { get; init; }

        public string? Photo { get; init; }

        public bool Captured { get; init; } = true;

        public string? DeviceTime { get; init; }
    }

    private JsonObject Start(Guid root, DateTimeOffset startedAt, string startValue, StartOptions? options = null)
    {
        options ??= new StartOptions();
        var record = Record(root, startedAt, startValue);
        record["assetId"] = (options.Asset ?? Asset).ToString();
        record["meterId"] = (options.Meter ?? HourMeter).ToString();
        record["startPhoto"] = options.Photo ?? NextPhoto();
        if (options.Previous is { } id)
        {
            record["previousRootId"] = id.ToString();
        }

        if (options.Remarks is not null)
        {
            record["remarks"] = options.Remarks;
        }

        return Captured(Signed(record, 1, new SignedContext(options.Signer, options.Geo, options.DeviceTime)), record["startPhoto"]!.GetValue<string>(), options.Captured);
    }

    private static int photos;

    /// <summary>A photo no other entry of the test uses (the photo rules, RULE-FO-05/06, stay out of the way).</summary>
    private static string NextPhoto() => "sha256:" + Interlocked.Increment(ref photos).ToString("x64", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The capture record of the command's photo, as the tablet sends it beside the signed record (ADR-0032 §5).</summary>
    private static JsonObject Captured(JsonObject payload, string photo, bool captured)
    {
        if (captured)
        {
            payload["captures"] = new JsonArray(new JsonObject
            {
                ["sha256"] = photo["sha256:".Length..],
                ["capturedAt"] = "2026-11-09T06:00:00Z",
                ["deviceId"] = "d",
                ["appVersion"] = "1",
                ["width"] = 1600,
                ["height"] = 1200,
            });
        }

        return payload;
    }

    private JsonObject End(Guid root, DateTimeOffset endedAt, string endValue, EndOptions? options = null)
    {
        options ??= new EndOptions();
        var version = options.Version;
        var endPhoto = options.Photo ?? NextPhoto();
        var record = new JsonObject
        {
            ["rootId"] = root.ToString(),
            ["version"] = version,
            ["endedAt"] = endedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            ["endValue"] = endValue,
            ["fuelEndPercent"] = 40,
            ["endPhoto"] = endPhoto,
        };
        if (options.Stoppages is not null)
        {
            record["stoppages"] = JsonNode.Parse(options.Stoppages);
        }

        return Captured(Signed(record, version, new SignedContext(Geo: options.Geo, DeviceTime: options.DeviceTime)), endPhoto, options.Captured);
    }

    /// <summary>Who signed (else the operator), where the tablet was and its clock when signing (else the ordinary ones).</summary>
    private sealed record SignedContext(Guid? Signer = null, JsonObject? Geo = null, string? DeviceTime = null);

    /// <summary>The command payload: the record, an envelope naming it, and the tablet's signature over the envelope.</summary>
    private JsonObject Signed(JsonObject record, int version, SignedContext? context = null)
    {
        var (signer, geo, deviceTime) = context ?? new SignedContext();
        using var recordDocument = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = ShiftEntryRules.RecordType,
            ["recordId"] = record["rootId"]!.GetValue<string>(),
            ["recordVersion"] = version,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(recordDocument.RootElement),
            ["signer"] = new JsonObject { ["userId"] = (signer ?? Operator).ToString(), ["role"] = "operator", ["deviceId"] = Device.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = deviceTime ?? "2026-11-09T06:02:11.250+00:00", ["appVersion"] = "1.4.0" },
        };
        if (geo is not null)
        {
            envelope["context"]!["geo"] = geo;
        }

        return new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = devices.Sign(envelope) };
    }

    /// <summary>Runs a handler as the Sync module does: in the tenant, joined to the upload's transaction, rolled back when rejected.</summary>
    /// <summary>The tablet a command came from: this site's, unless the test names another device or site.</summary>
    private sealed record Tablet(Guid? Device = null, Guid? Site = null);

    private async Task<HandlerOutcome> HandleAsync(Guid tenant, string type, JsonObject payload, Tablet? from = null)
    {
        // The signature covers the envelope as built; a test that changes it afterwards gets a bad signature.
        using var document = JsonDocument.Parse(payload.ToJsonString());
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var handlerType = scope.ServiceProvider.GetRequiredService<SyncCommandTypes>().HandlerOf(type)!;
        var handler = (ISyncCommandHandler)scope.ServiceProvider.GetRequiredService(handlerType);
        var now = DateTimeOffset.UtcNow;
        var command = new VerifiedCommand(Guid.CreateVersion7(), from?.Device ?? Device, from?.Site ?? Site, 1, type, document.RootElement.Clone(), now, now, 0, payload.ToJsonString());

        var outcome = await handler.HandleAsync(command, new Joined(connection, transaction), Ct);
        if (outcome is HandlerOutcome.Rejected)
        {
            await transaction.RollbackAsync(Ct);
        }
        else
        {
            await transaction.CommitAsync(Ct);
        }

        return outcome;
    }

    /// <summary>The <c>meterStates</c> part of a pull by this site's tablet, as the Sync module asks for it (in the tenant).</summary>
    private async Task<SyncDelta> MeterStatesAsync(Guid tenant, DateTimeOffset? since)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var deltas = new List<SyncDelta>();
        foreach (var source in scope.ServiceProvider.GetServices<ISyncSource>())
        {
            deltas.AddRange(await source.ChangesAsync(new SyncScope(Device, Site), since, Ct));
        }

        return deltas.Single(d => d.Name == "meterStates");
    }

    /// <summary>Runs work as the outbox dispatcher does: in the tenant, in a transaction committed at the end.</summary>
    private async Task InTransactionAsync(Guid tenant, Func<IServiceProvider, NpgsqlConnection, NpgsqlTransaction, Task> work)
    {
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        await SetTenantAsync(connection, transaction, tenant);

        await work(scope.ServiceProvider, connection, transaction);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>The company's integrity flags, oldest first: in full, or as key and state (open, or the reason it closed).</summary>
    private Task<List<string>> FlagsAsync(Guid tenant, bool brief = false) => RowsAsync(tenant, brief
        ? "SELECT key || '|' || coalesce(close_reason, 'open') FROM integrity.flags WHERE rule = 'RULE-FO-01' ORDER BY opened_at, key"
        : "SELECT rule || '|' || severity || '|' || subject_type || '|' || subject_id || '|' || key || '|' || site_id || '|' || coalesce(close_reason, 'open') || '|' "
            + "|| related::text || '|' || evidence::text || '|' || details::text FROM integrity.flags WHERE rule = 'RULE-FO-01' ORDER BY opened_at, key");

    private async Task NothingWrittenAsync() =>
        (await ScalarAsync<long>(database.Admin, "SELECT (SELECT count(*) FROM fieldops.shift_entries) + (SELECT count(*) FROM audit.signature_envelopes) + (SELECT count(*) FROM audit.ledger_entries)"))
            .Should().Be(0);

    private async Task<List<string>> RowsAsync(Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetTenantAsync(connection, transaction, tenant);

        var rows = new List<string>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(reader.GetString(0));
            }
        }

        await transaction.CommitAsync(Ct);
        return rows;
    }

    /// <summary>Row-level security reads the company from the transaction's <c>app.tenant_id</c>.</summary>
    private static async Task SetTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenant)
    {
        await using var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction);
        await set.ExecuteNonQueryAsync(Ct);
    }

    private Task ExecuteAsAdminAsync(string sql) => ExecuteAsync(database.Admin, sql);

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;

    private sealed class Meters : IMeterDirectory
    {
        public Dictionary<Guid, MeterSummary> All { get; } = [];

        public Task<MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) => Task.FromResult(All.GetValueOrDefault(meterId));
    }

    /// <summary>Organization's geofence: metres outside the site's boundary by latitude; the site has no boundary by default.</summary>
    private sealed class Geofence : ISiteGeofence
    {
        public Func<decimal, decimal?> Outside { get; set; } = _ => null;

        public Task<decimal?> MetresOutsideAsync(Guid siteId, decimal latitude, decimal longitude, CancellationToken cancellationToken) =>
            Task.FromResult(siteId == Site ? Outside(latitude) : null);
    }

    /// <summary>Assets' directory: no machine is known here, so no checklist is required (RULE-FO-10 is tested with the checklists).</summary>
    private sealed class NoChecklistMachines : IAssetDirectory
    {
        public Task<AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult<AssetSummary?>(null);
    }

    private sealed class Shifts : IShiftCalendar
    {
        public ResolvedShift? Shift { get; set; }

        public Task<ResolvedShift?> ResolveAsync(Guid siteId, DateTimeOffset instant, CancellationToken cancellationToken) =>
            Task.FromResult(siteId == Site ? Shift : null);
    }

    /// <summary>The tablet's key (Identity's device directory in the host).</summary>
    private sealed class Devices : IDeviceDirectory, IDisposable
    {
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public string Sign(JsonObject envelope)
        {
            using var document = JsonDocument.Parse(envelope.ToJsonString());
            return Base64Url.EncodeToString(key.SignData(SignatureEnvelopes.Canonical(document.RootElement), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }

        public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken)
        {
            var parameters = key.ExportParameters(false);
            return Task.FromResult(deviceId == Device ? new DeviceKey(deviceId, Guid.Empty, parameters.Q.X!, parameters.Q.Y!, false) : null);
        }

        public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) => Task.FromResult(true);

        public void Dispose() => key.Dispose();
    }
}
