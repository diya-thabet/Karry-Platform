using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The life cycle of a work order (US-P4-MNT-08 AC1).</summary>
[Trait("Story", "US-P4-MNT-08")]
public sealed class WorkOrderTests
{
    private static readonly Doer Planner = new(TimeProvider.System, "planner");

    private static readonly WorkPlan Plan = new(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero), ["mechanic-1"]);

    /// <summary>What each action asks for beyond its name.</summary>
    private static WorkStep Step(string action) => new(action, action is "cancel" or "rework" ? "because" : null, action == "schedule" ? Plan : null);

    /// <summary>The actions that lead to each state.</summary>
    private static readonly Dictionary<WorkOrderStatus, string[]> Paths = new()
    {
        [WorkOrderStatus.Requested] = [],
        [WorkOrderStatus.Approved] = ["approve"],
        [WorkOrderStatus.Scheduled] = ["approve", "schedule"],
        [WorkOrderStatus.InProgress] = ["approve", "schedule", "start"],
        [WorkOrderStatus.Completed] = ["approve", "schedule", "start", "complete"],
        [WorkOrderStatus.Verified] = ["approve", "schedule", "start", "complete", "verify"],
        [WorkOrderStatus.Closed] = ["approve", "schedule", "start", "complete", "verify", "close"],
        [WorkOrderStatus.Cancelled] = ["cancel"],
    };

    /// <summary>The states each action may start from, written out here as the specification says.</summary>
    private static readonly Dictionary<string, WorkOrderStatus[]> Allowed = new()
    {
        ["approve"] = [WorkOrderStatus.Requested],
        ["schedule"] = [WorkOrderStatus.Approved, WorkOrderStatus.Scheduled],
        ["start"] = [WorkOrderStatus.Scheduled],
        ["complete"] = [WorkOrderStatus.InProgress],
        ["verify"] = [WorkOrderStatus.Completed],
        ["rework"] = [WorkOrderStatus.Completed],
        ["close"] = [WorkOrderStatus.Verified],
        ["cancel"] = [WorkOrderStatus.Requested, WorkOrderStatus.Approved, WorkOrderStatus.Scheduled],
    };

    public static TheoryData<string, WorkOrderStatus> EveryActionFromEveryState()
    {
        var data = new TheoryData<string, WorkOrderStatus>();
        foreach (var action in Allowed.Keys)
        {
            foreach (var status in Enum.GetValues<WorkOrderStatus>())
            {
                data.Add(action, status);
            }
        }

        return data;
    }

    private static WorkRequest Asked(WorkOrderType type = WorkOrderType.Corrective, params string[] tasks) => new()
    {
        AssetId = Guid.CreateVersion7(),
        AssetCode = "PEL-01",
        SiteId = Guid.CreateVersion7(),
        Type = type,
        Priority = WorkOrderPriority.Normal,
        Description = "Hydraulic leak",
        DowntimeRequired = true,
        Tasks = tasks,
        Replacement = type == WorkOrderType.Replacement ? new PartToReplace(Guid.CreateVersion7(), null) : null,
    };

    private static NewWorkOrder Numbered(WorkRequest request, int sequence = 7) =>
        new() { Tenant = new TenantId(Guid.CreateVersion7()), Year = 2026, Sequence = sequence, Request = request };

    private static WorkOrder Raised(params string[] tasks) => WorkOrder.Request(Planner, Numbered(Asked(WorkOrderType.Corrective, tasks))).Value;

    private static WorkOrder In(WorkOrderStatus status, params string[] tasks)
    {
        var order = Raised(tasks);
        foreach (var action in Paths[status])
        {
            if (action == "complete")
            {
                order.Report(Planner, new WorkReport { DoneTasks = [.. Enumerable.Range(0, tasks.Length)], Labour = [], Parts = [] }).IsSuccess.Should().BeTrue();
            }

            order.Take(Planner, Step(action)).IsSuccess.Should().BeTrue(action);
        }

        return order;
    }

    [Fact]
    public void A_request_has_its_number_and_waits_to_be_approved()
    {
        var order = WorkOrder.Request(Planner, Numbered(Asked(), sequence: 7)).Value;

        order.Number.Should().Be("OT-2026-0007");
        order.Status.Should().Be(WorkOrderStatus.Requested);
        order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<WorkOrderRequested>().Which.Number.Should().Be("OT-2026-0007");
    }

    [Theory]
    [MemberData(nameof(EveryActionFromEveryState))]
    public void An_action_is_taken_from_the_states_it_starts_from_and_from_no_other(string action, WorkOrderStatus from)
    {
        var order = In(from);

        var taken = order.Take(Planner, Step(action));

        taken.IsSuccess.Should().Be(Allowed[action].Contains(from));
        if (!taken.IsSuccess)
        {
            taken.Error!.Code.Should().Be("maintenance.workorder_step_refused");
            order.Status.Should().Be(from);
        }
    }

    [Fact]
    public void An_action_that_does_not_exist_is_refused()
    {
        Raised().Take(Planner, new WorkStep("hurry", null, null)).Error!.Code.Should().Be("maintenance.workorder_action_invalid");
    }

    [Theory]
    [InlineData("cancel", WorkOrderStatus.Requested)]
    [InlineData("rework", WorkOrderStatus.Completed)]
    public void A_cancellation_and_a_rework_say_why(string action, WorkOrderStatus from)
    {
        foreach (var reason in new[] { null, " ", new string('x', 1001) })
        {
            In(from).Take(Planner, new WorkStep(action, reason, null)).Error!.Code.Should().Be("maintenance.workorder_reason_required");
        }
    }

    [Fact]
    public void A_schedule_needs_an_end_after_its_start_and_one_to_ten_different_mechanics()
    {
        const string mechanic = "mechanic-1";
        var invalid = new[]
        {
            null,
            Plan with { End = Plan.Start },
            Plan with { Mechanics = [] },
            Plan with { Mechanics = [mechanic, mechanic] },
            Plan with { Mechanics = [.. Enumerable.Range(0, 11).Select(n => $"m-{n}")] },
        };

        foreach (var plan in invalid)
        {
            In(WorkOrderStatus.Approved).Take(Planner, new WorkStep("schedule", null, plan)).Error!.Code.Should().Be("maintenance.workorder_plan_invalid");
        }
    }

    [Fact]
    public void The_work_is_not_complete_while_a_task_is_open()
    {
        var order = In(WorkOrderStatus.InProgress, "Replace the hose", "Test the circuit");

        order.Take(Planner, Step("complete")).Error!.Code.Should().Be("maintenance.workorder_tasks_open");
        order.Report(Planner, new WorkReport { DoneTasks = [0, 1], Labour = [new LabourLine("mechanic-1", 2.5m)], Parts = [new PartLine(" Hose ", 1)] })
            .IsSuccess.Should().BeTrue();

        order.Take(Planner, Step("complete")).IsSuccess.Should().BeTrue();
        order.Labour.Should().ContainSingle().Which.Hours.Should().Be(2.5m);
        order.Parts.Should().ContainSingle().Which.Name.Should().Be("Hose");
    }

    private static readonly DateTimeOffset Asking = new(2026, 12, 14, 7, 0, 0, TimeSpan.Zero);

    /// <summary>A report signed on the tablet, for work from <paramref name="from"/> to <paramref name="signed"/>, received two days after the request.</summary>
    private static (WorkOrder Order, DateTimeOffset Received) ReceivedLater(DateTimeOffset from, DateTimeOffset signed)
    {
        var clock = new FakeTimeProvider(Asking);
        var planner = new Doer(clock, "planner");
        var order = WorkOrder.Request(planner, Numbered(Asked())).Value;
        order.Take(planner, Step("approve"));
        order.Take(planner, Step("schedule"));
        clock.Advance(TimeSpan.FromDays(2));
        order.Receive(planner, new FieldWork { DoneTasks = [], StartedAt = from, SignedAt = signed, Labour = [new LabourLine("mechanic-1", 3m)], Parts = [], Complete = true })
            .Should().BeEmpty();
        return (order, clock.GetUtcNow());
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-09")]
    public void Work_signed_without_a_network_started_and_ended_when_it_was_done()
    {
        var (order, received) = ReceivedLater(Asking.AddHours(1), Asking.AddHours(4));

        order.StartedAt.Should().Be(Asking.AddHours(1));
        order.CompletedAt.Should().Be(Asking.AddHours(4));
        order.ChangedAt.Should().Be(received, "the tablets read what changed since they last asked");
        var downtime = WorkDowntime.Follow(order, null)!;
        (downtime.EndedAt - downtime.StartedAt).Should().Be(TimeSpan.FromHours(3));
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-09")]
    public void A_tablets_wrong_clock_cannot_date_work_before_it_was_asked_nor_after_it_was_received()
    {
        var (early, _) = ReceivedLater(Asking.AddDays(-30), Asking.AddDays(-29));
        var (late, received) = ReceivedLater(Asking.AddDays(30), Asking.AddDays(31));

        (early.StartedAt, early.CompletedAt).Should().Be((Asking, Asking));
        (late.StartedAt, late.CompletedAt).Should().Be((received, received));
    }

    [Fact]
    public void A_report_is_taken_in_progress_only_and_only_if_it_makes_sense()
    {
        var empty = new WorkReport { DoneTasks = [], Labour = [], Parts = [] };
        In(WorkOrderStatus.Scheduled).Report(Planner, empty).Error!.Code.Should().Be("maintenance.workorder_step_refused");

        var order = In(WorkOrderStatus.InProgress, "One");
        const string mechanic = "mechanic-1";
        var wrong = new[]
        {
            empty with { DoneTasks = [1] },
            empty with { DoneTasks = [-1] },
            empty with { Labour = [new LabourLine(mechanic, 0)] },
            empty with { Labour = [new LabourLine(mechanic, 1001)] },
            empty with { Parts = [new PartLine(" ", 1)] },
            empty with { Parts = [new PartLine("Hose", 0)] },
        };

        foreach (var report in wrong)
        {
            order.Report(Planner, report).Error!.Code.Should().Be("maintenance.workorder_report_invalid");
        }
    }

    [Fact]
    public void A_request_says_what_is_to_be_done_with_tasks_that_are_short_and_a_replacement_names_its_part()
    {
        var bad = new (WorkRequest Request, string Code)[]
        {
            (Asked() with { Description = " " }, "maintenance.workorder_description_invalid"),
            (Asked() with { Description = new string('x', 1001) }, "maintenance.workorder_description_invalid"),
            (Asked(WorkOrderType.Corrective, " ") , "maintenance.workorder_tasks_invalid"),
            (Asked(WorkOrderType.Corrective, new string('x', 201)), "maintenance.workorder_tasks_invalid"),
            (Asked(WorkOrderType.Replacement) with { Replacement = null }, "maintenance.workorder_part_required"),
        };

        foreach (var (request, code) in bad)
        {
            WorkOrder.Request(Planner, Numbered(request)).Error!.Code.Should().Be(code);
        }
    }
}
