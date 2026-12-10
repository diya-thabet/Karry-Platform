using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>How a segment follows the one before it: handovers, gaps and late entries.</summary>
public sealed partial class ShiftEntryHandlersTests
{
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
}
