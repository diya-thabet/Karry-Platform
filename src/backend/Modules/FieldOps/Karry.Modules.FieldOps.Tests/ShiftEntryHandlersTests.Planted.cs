using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Histories with anomalies planted at random: exactly their flags open.</summary>
public sealed partial class ShiftEntryHandlersTests
{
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
}
