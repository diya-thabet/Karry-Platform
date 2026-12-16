using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The date a task counts from on a machine: baseline, accepted round, skip (US-P4-MNT-07 AC2, decision 4).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class PlanRoundsTests
{
    private static readonly TenantId Tenant = TenantId.From(Guid.CreateVersion7());

    private readonly Guid task = Guid.CreateVersion7();

    private readonly Guid machine = Guid.CreateVersion7();

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));

    private static readonly WorkPlan Planned = new(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero), ["mechanic-1"]);

    private WorkOrder Round(params string[] steps)
    {
        var request = new WorkRequest
        {
            AssetId = machine,
            AssetCode = "EXC-1",
            SiteId = Guid.CreateVersion7(),
            Type = WorkOrderType.Preventive,
            Priority = WorkOrderPriority.Normal,
            Description = "250 h service",
            DowntimeRequired = false,
            Tasks = [],
            PlanTaskId = task,
        };
        var order = WorkOrder.Request(new Doer(clock, "planner"), new NewWorkOrder { Tenant = Tenant, Year = 2026, Sequence = 1, Request = request }).Value;
        foreach (var step in steps)
        {
            clock.Advance(TimeSpan.FromDays(1));
            order.Take(new Doer(clock, "planner"), new WorkStep(step, step == "cancel" ? "skipped" : null, step == "schedule" ? Planned : null)).IsSuccess.Should().BeTrue();
        }

        return order;
    }

    private async Task<RoundAnchor> AnchorAsync(DateOnly? baseline, params WorkOrder[] orders)
    {
        var plans = new Plans(baseline is { } day ? [new PlanBaseline(Tenant, task, machine, day)] : []);
        var found = await new PlanRounds(plans, new Orders(orders)).OfAsync([task], TestContext.Current.CancellationToken);
        return found.GetValueOrDefault((task, machine), RoundAnchor.Unknown);
    }

    [Fact]
    public async Task Without_a_baseline_or_a_round_nothing_is_known()
    {
        (await AnchorAsync(null)).Should().Be(RoundAnchor.Unknown);
    }

    [Fact]
    public async Task The_baseline_is_where_the_count_starts()
    {
        (await AnchorAsync(new DateOnly(2026, 11, 1))).Since.Should().Be(new DateOnly(2026, 11, 1));
    }

    [Fact]
    public async Task An_accepted_round_counts_from_the_day_it_was_completed_not_the_day_it_was_verified()
    {
        var done = Round("approve", "schedule", "start", "complete", "verify", "close");

        var anchor = await AnchorAsync(new DateOnly(2026, 11, 1), done);

        anchor.Since.Should().Be(new DateOnly(2026, 12, 5));
        anchor.OpenWorkOrder.Should().BeNull();
    }

    [Fact]
    public async Task A_round_only_completed_does_not_reset_the_count_and_stays_open()
    {
        var waiting = Round("approve", "schedule", "start", "complete");

        var anchor = await AnchorAsync(new DateOnly(2026, 11, 1), waiting);

        anchor.Since.Should().Be(new DateOnly(2026, 11, 1));
        anchor.OpenWorkOrder.Should().Be(waiting.Id.Value);
    }

    [Fact]
    public async Task A_cancelled_round_is_a_skip_that_moves_the_count_to_the_day_of_the_cancellation()
    {
        var skipped = Round("approve", "cancel");

        var anchor = await AnchorAsync(new DateOnly(2026, 11, 1), skipped);

        anchor.Since.Should().Be(new DateOnly(2026, 12, 3));
        anchor.OpenWorkOrder.Should().BeNull();
    }

    [Fact]
    public async Task The_latest_of_the_baseline_and_the_rounds_wins()
    {
        var done = Round("approve", "schedule", "start", "complete", "verify");

        (await AnchorAsync(new DateOnly(2027, 3, 1), done)).Since.Should().Be(new DateOnly(2027, 3, 1));
    }

    private sealed class Plans(IReadOnlyList<PlanBaseline> baselines) : IPlanStore
    {
        public Task<IReadOnlyList<PlanBaseline>> BaselinesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken) => Task.FromResult(baselines);

        public Task<PreventivePlan?> FindAsync(PlanId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PreventivePlan>> ListAsync(bool withArchived, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(PreventivePlan plan, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveBaselinesAsync(IReadOnlyList<PlanBaseline> wanted, bool overwrite, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Orders(IReadOnlyList<WorkOrder> orders) : IWorkOrderStore
    {
        public Task<IReadOnlyList<WorkOrder>> OfPlanTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken) => Task.FromResult(orders);

        public Task<WorkOrder?> FindAsync(WorkOrderId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkOrder>> ListAsync(WorkOrderFilter filter, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<WaitingWork>> WaitingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(WorkOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
