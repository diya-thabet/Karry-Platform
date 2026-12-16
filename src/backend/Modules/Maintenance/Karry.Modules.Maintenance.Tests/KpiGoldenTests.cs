using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>TC-P4-MNT-013: the golden set of docs/03-domain/maintenance-kpis.md, December 2026 (744 hours per machine).</summary>
[Trait("Story", "US-P4-MNT-11")]
public sealed class KpiGoldenTests
{
    private static readonly DateTimeOffset December = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly KpiPeriod Period = new(December, December.AddMonths(1), December.AddMonths(2));

    private static DowntimeEvent Event(DateTimeOffset from, double hours, string cause) =>
        DowntimeEvent.Record(new FakeTimeProvider(December.AddMonths(2)), new TenantId(Guid.CreateVersion7()), new NewDowntime
        {
            AssetId = Guid.CreateVersion7(),
            SiteId = Guid.CreateVersion7(),
            StartedAt = from,
            EndedAt = from.AddHours(hours),
            Cause = cause,
        }).Value;

    private static KpiSums MachineA() => Kpis.Of(Period, [
        Event(December.AddDays(1), 10, DowntimeCauses.PlannedMaintenance),
        Event(December.AddDays(3), 6, DowntimeCauses.Mechanical),
        Event(December.AddDays(8), 4, DowntimeCauses.Mechanical),
        Event(December.AddDays(12), 20, DowntimeCauses.Weather),
    ], 400m);

    private static KpiSums MachineB() => Kpis.Of(Period, [Event(December.AddDays(5), 30, DowntimeCauses.Mechanical)], 300m);

    [Fact]
    public void A_machine_with_planned_work_two_failures_and_weather()
    {
        var a = MachineA();

        a.Availability.Should().Be(97.31m);
        a.Mttr.Should().Be(5m);
        a.Mtbf.Should().Be(200m);
    }

    [Fact]
    public void A_machine_with_one_long_failure()
    {
        var b = MachineB();

        b.Availability.Should().Be(95.97m);
        b.Mttr.Should().Be(30m);
        b.Mtbf.Should().Be(300m);
    }

    [Fact]
    public void A_failure_that_started_before_the_period_counts_its_hours_but_not_as_a_failure_of_it()
    {
        var c = Kpis.Of(Period, [Event(December.AddHours(-2), 6, DowntimeCauses.Mechanical)], 200m);

        c.Availability.Should().Be(99.46m);
        c.Mttr.Should().BeNull();
        c.Mtbf.Should().BeNull();
        c.MtbfUnknown.Should().Be("no_failure");
    }

    [Fact]
    public void A_machine_with_nothing_and_no_hours_meter_is_available_and_has_no_mtbf()
    {
        var d = Kpis.Of(Period, [], null);

        d.Availability.Should().Be(100m);
        d.Mtbf.Should().BeNull();
        d.MtbfUnknown.Should().Be("no_hours_meter");
    }

    [Fact]
    public void A_type_is_computed_from_the_sums_never_an_average_of_averages()
    {
        var both = MachineA() + MachineB();

        both.PeriodHours.Should().Be(1488m);
        both.Availability.Should().Be(96.64m);
        both.Mttr.Should().Be(13.33m);
        both.Mtbf.Should().Be(233.33m);
    }

    [Fact]
    public void A_minute_down_twice_counts_once_and_a_period_still_running_stops_now()
    {
        var overlapping = Kpis.Of(Period, [Event(December, 4, DowntimeCauses.Mechanical), Event(December.AddHours(2), 4, DowntimeCauses.PlannedMaintenance)], null);
        overlapping.UnplannedHours.Should().Be(4m);
        overlapping.PlannedHours.Should().Be(2m);

        var running = Kpis.Of(new KpiPeriod(December, December.AddMonths(1), December.AddHours(100)), [Event(December, 10, DowntimeCauses.Mechanical)], null);
        running.PeriodHours.Should().Be(100m);
        running.Availability.Should().Be(90m);
    }
}
