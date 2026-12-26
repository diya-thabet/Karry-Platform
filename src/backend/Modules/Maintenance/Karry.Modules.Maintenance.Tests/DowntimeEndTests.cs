using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Ending a stop a person recorded (US-P4-MNT-11 AC1).</summary>
[Trait("Story", "US-P4-MNT-11")]
public sealed class DowntimeEndTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider clock = new(Now);

    private Doer Planner => new(clock, "planner-1");

    private DowntimeEvent Open(DateTimeOffset start) =>
        DowntimeEvent.Record(clock, new TenantId(Guid.CreateVersion7()), new NewDowntime { AssetId = Guid.CreateVersion7(), SiteId = Guid.CreateVersion7(), StartedAt = start, Cause = DowntimeCauses.Mechanical }).Value;

    [Fact]
    public void The_end_is_kept_in_the_ledger_under_the_name_of_who_gave_it()
    {
        var stop = Open(Now.AddHours(-6));

        stop.End(Planner, Now.AddHours(-1)).IsSuccess.Should().BeTrue();

        stop.EndedAt.Should().Be(Now.AddHours(-1));
        stop.DomainEvents.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { DowntimeId = stop.Id, stop.AssetId, stop.SiteId, EndedAt = Now.AddHours(-1), Actor = "planner-1", OccurredAt = Now });
    }

    [Fact]
    public void A_stop_open_for_more_than_a_year_can_still_be_ended()
    {
        var stop = Open(Now.AddDays(-300));
        clock.Advance(TimeSpan.FromDays(100));

        stop.End(Planner, Now.AddDays(99)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void What_ends_with_its_work_order_says_nothing_of_its_own_in_the_ledger()
    {
        var stop = Open(Now.AddHours(-6));

        stop.Follow(Now);

        stop.DomainEvents.Should().BeEmpty();
        stop.End(Planner, Now).Error.Should().Be(DowntimeEvent.EndRefused);
    }
}
