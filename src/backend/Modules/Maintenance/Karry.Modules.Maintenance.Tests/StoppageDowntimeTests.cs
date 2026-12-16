using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Downtime from shift stoppages (US-P4-MNT-11 AC1, decision 4 of the P4.8 plan).</summary>
[Trait("Story", "US-P4-MNT-11")]
public sealed class StoppageDowntimeTests
{
    private static readonly DateTimeOffset Six = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static readonly MachineAt Machine = new(new TenantId(Guid.CreateVersion7()), Guid.CreateVersion7(), Guid.CreateVersion7());

    private static ShiftSegment Segment(params Stop[] stops) => new(Six, Six.AddHours(8), stops);

    [Fact]
    public void Stops_are_placed_at_the_end_of_the_segment_going_back_and_mapped_to_causes()
    {
        var events = StoppageDowntime.Of(Machine, [Segment(new Stop("weather", 60), new Stop("no_operator", 30))], []);

        events.Should().HaveCount(2);
        var operational = events.Single(e => e.Cause == DowntimeCauses.Operational);
        operational.EndedAt.Should().Be(Six.AddHours(8));
        operational.StartedAt.Should().Be(Six.AddHours(8).AddMinutes(-30));
        var weather = events.Single(e => e.Cause == DowntimeCauses.Weather);
        weather.EndedAt.Should().Be(operational.StartedAt);
        weather.StartedAt.Should().Be(Six.AddHours(7).AddMinutes(30).AddMinutes(-60));
        events.Should().OnlyContain(e => e.Placed && e.Source == DowntimeSources.ShiftStoppage && e.WorkOrderId == null);
    }

    [Fact]
    public void A_breakdown_stop_is_left_out_when_maintenance_downtime_already_covers_the_segment_and_kept_otherwise()
    {
        var work = DowntimeEvent.Record(TimeProvider.System, Machine.Tenant, new NewDowntime
        {
            AssetId = Machine.AssetId,
            SiteId = Machine.SiteId,
            StartedAt = Six.AddHours(1),
            EndedAt = Six.AddHours(2),
            Cause = DowntimeCauses.Mechanical,
        }).Value;
        var segment = Segment(new Stop("breakdown", 45), new Stop("weather", 15));

        StoppageDowntime.Of(Machine, [segment], [work]).Should().ContainSingle().Which.Cause.Should().Be(DowntimeCauses.Weather);
        StoppageDowntime.Of(Machine, [segment], []).Should().HaveCount(2);
    }

    [Fact]
    public void Stops_longer_than_the_segment_are_cut_at_its_start()
    {
        var events = StoppageDowntime.Of(Machine, [Segment(new Stop("weather", 600))], []);

        events.Should().ContainSingle().Which.StartedAt.Should().Be(Six);
    }
}
