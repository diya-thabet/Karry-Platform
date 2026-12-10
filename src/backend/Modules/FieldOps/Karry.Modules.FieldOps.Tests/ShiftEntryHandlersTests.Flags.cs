using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.FieldOps.Infrastructure;
using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>What gets a signed fact flagged, and what the tablet pulls back.</summary>
public sealed partial class ShiftEntryHandlersTests
{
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
}
