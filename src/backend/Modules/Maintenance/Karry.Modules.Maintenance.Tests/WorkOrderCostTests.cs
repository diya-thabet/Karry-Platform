using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What a work order cost (US-P4-MNT-10 AC1).</summary>
[Trait("Story", "US-P4-MNT-10")]
public sealed class WorkOrderCostTests
{
    private static readonly Doer Planner = new(TimeProvider.System, "planner");

    private static WorkCosts Costs(decimal? rate = 12.5m, decimal parts = 100m, decimal external = 50m, string currency = "TND") =>
        new() { Currency = currency, LabourRate = rate, PartsCost = parts, ExternalCost = external };

    private static WorkOrder InProgress()
    {
        var request = new WorkRequest
        {
            AssetId = Guid.CreateVersion7(),
            AssetCode = "PEL-01",
            SiteId = Guid.CreateVersion7(),
            Type = WorkOrderType.Corrective,
            Priority = WorkOrderPriority.Normal,
            Description = "Leak",
            DowntimeRequired = false,
            Tasks = [],
        };
        var order = WorkOrder.Request(Planner, new NewWorkOrder { Tenant = new TenantId(Guid.CreateVersion7()), Year = 2026, Sequence = 1, Request = request }).Value;
        var plan = new WorkPlan(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero), ["m-1"]);
        foreach (var step in new[] { new WorkStep("approve", null, null), new WorkStep("schedule", null, plan), new WorkStep("start", null, null) })
        {
            order.Take(Planner, step).IsSuccess.Should().BeTrue();
        }

        order.Report(Planner, new WorkReport { DoneTasks = [], Labour = [new LabourLine("m-1", 2m), new LabourLine("m-2", 1.5m)], Parts = [] }).IsSuccess.Should().BeTrue();
        return order;
    }

    [Fact]
    public void Labour_is_the_hours_times_the_rate_and_the_total_adds_the_parts_and_the_external_services()
    {
        var order = InProgress();

        order.Cost(Planner, Costs()).Value.Should().BeTrue();

        order.LabourHours.Should().Be(3.5m);
        order.LabourCost.Should().Be(43.75m);
        order.TotalCost.Should().Be(193.75m);
        order.Costs!.Currency.Should().Be("TND");
    }

    [Fact]
    public void Without_a_rate_the_labour_is_not_priced_and_without_costs_there_is_no_total()
    {
        var order = InProgress();
        order.TotalCost.Should().BeNull();

        order.Cost(Planner, Costs(rate: null)).IsSuccess.Should().BeTrue();

        order.LabourCost.Should().BeNull();
        order.TotalCost.Should().Be(150m);
    }

    [Fact]
    public void The_same_costs_twice_change_nothing_and_a_change_is_in_the_ledger()
    {
        var order = InProgress();
        order.Cost(Planner, Costs()).Value.Should().BeTrue();
        order.Cost(Planner, Costs()).Value.Should().BeFalse();
        order.Cost(Planner, Costs(parts: 120m)).Value.Should().BeTrue();

        order.DomainEvents.OfType<WorkOrderCosted>().Should().HaveCount(2);
    }

    [Theory]
    [InlineData(-1, "TND")]
    [InlineData(1.2345, "TND")]
    [InlineData(1_000_000_001, "TND")]
    [InlineData(10, "ZZZ")]
    [InlineData(10, "")]
    public void An_amount_is_not_negative_nor_too_precise_nor_in_a_currency_nobody_knows(double parts, string currency)
    {
        var refused = InProgress().Cost(Planner, Costs(parts: (decimal)parts, currency: currency));

        refused.Error!.Code.Should().Be("maintenance.workorder_costs_invalid");
    }

    /// <summary>The steps after the work is in progress, up to each state.</summary>
    private static readonly Dictionary<WorkOrderStatus, string[]> After = new()
    {
        [WorkOrderStatus.InProgress] = [],
        [WorkOrderStatus.Completed] = ["complete"],
        [WorkOrderStatus.Verified] = ["complete", "verify"],
        [WorkOrderStatus.Closed] = ["complete", "verify", "close"],
    };

    [Theory]
    [InlineData(WorkOrderStatus.InProgress)]
    [InlineData(WorkOrderStatus.Completed)]
    [InlineData(WorkOrderStatus.Verified)]
    public void Costs_are_entered_from_the_start_of_the_work_to_its_verification(WorkOrderStatus status)
    {
        InProgressUpTo(status).Cost(Planner, Costs()).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Costs_are_not_entered_before_the_work_starts_nor_once_it_is_closed()
    {
        InProgressUpTo(WorkOrderStatus.Closed).Cost(Planner, Costs()).Error!.Code.Should().Be("maintenance.workorder_step_refused");

        var asked = new WorkRequest
        {
            AssetId = Guid.CreateVersion7(),
            AssetCode = "P",
            SiteId = Guid.CreateVersion7(),
            Type = WorkOrderType.Inspection,
            Priority = WorkOrderPriority.Low,
            Description = "Look",
            DowntimeRequired = false,
            Tasks = [],
        };
        var waiting = WorkOrder.Request(Planner, new NewWorkOrder { Tenant = new TenantId(Guid.CreateVersion7()), Year = 2026, Sequence = 2, Request = asked }).Value;
        waiting.Cost(Planner, Costs()).Error!.Code.Should().Be("maintenance.workorder_step_refused");
    }

    private static WorkOrder InProgressUpTo(WorkOrderStatus status)
    {
        var order = InProgress();
        foreach (var action in After[status])
        {
            order.Take(Planner, new WorkStep(action, null, null)).IsSuccess.Should().BeTrue();
        }

        return order;
    }
}
