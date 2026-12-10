using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>What follows an entry: correction, review, the missing end and who may sign.</summary>
public sealed partial class ShiftEntryHandlersTests
{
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
}
