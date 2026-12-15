using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Keeping a plan: its scope, its tasks, and archiving (US-P4-MNT-07 AC1).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class PreventivePlanTests
{
    private static readonly Doer Planner = new(TimeProvider.System, "planner");

    private static readonly TenantId Tenant = TenantId.From(Guid.CreateVersion7());

    private static PlanTask Task(string name, PlanInterval? interval = null) => new()
    {
        Id = Guid.CreateVersion7(),
        Name = name,
        Interval = interval ?? new PlanInterval { Use = 250m, Unit = PlanInterval.Hours },
        Checklist = ["Change the oil", "Grease the boom"],
        Kit = [new KitLine("Oil filter", 2m)],
        EstimatedMinutes = 120,
    };

    private static PlanDraft Draft(string name = "Excavators", params PlanTask[] tasks) => new()
    {
        Name = name,
        Scope = new PlanScope { AssetType = "excavator" },
        Tasks = tasks.Length == 0 ? [Task("250 h service")] : tasks,
    };

    [Fact]
    public void A_plan_for_a_type_is_made_with_its_tasks_and_says_so()
    {
        var made = PreventivePlan.Create(Planner, Tenant, Draft());

        made.IsSuccess.Should().BeTrue();
        made.Value.AssetType.Should().Be("excavator");
        made.Value.SiteId.Should().BeNull();
        made.Value.Tasks.Should().ContainSingle().Which.Name.Should().Be("250 h service");
        made.Value.DomainEvents.OfType<PlanSaved>().Should().ContainSingle().Which.Tasks.Should().Be(1);
    }

    [Fact]
    public void A_plan_for_one_machine_keeps_the_site_of_the_machine_and_a_plan_for_a_type_keeps_none()
    {
        var site = Guid.CreateVersion7();
        var machine = new PlanDraft { Name = "PEL-01", Scope = new PlanScope { AssetId = Guid.CreateVersion7() }, SiteId = site, Tasks = [Task("Greasing", new PlanInterval { Days = 7 })] };
        var type = Draft() with { SiteId = site };

        PreventivePlan.Create(Planner, Tenant, machine).Value.SiteId.Should().Be(site);
        PreventivePlan.Create(Planner, Tenant, type).Value.SiteId.Should().BeNull();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("excavator", true)]
    public void A_plan_is_for_a_type_or_for_a_machine_never_both_or_neither(string? type, bool withMachine)
    {
        var scope = new PlanScope { AssetType = type, AssetId = withMachine ? Guid.CreateVersion7() : null };

        PreventivePlan.Create(Planner, Tenant, Draft() with { Scope = scope }).Error!.Code.Should().Be("maintenance.plan_scope_invalid");
    }

    [Fact]
    public void A_plan_needs_a_name_and_between_one_and_thirty_valid_tasks_with_distinct_names()
    {
        PreventivePlan.Create(Planner, Tenant, Draft(" ")).Error!.Code.Should().Be("maintenance.plan_name_invalid");
        PreventivePlan.Create(Planner, Tenant, Draft() with { Tasks = [] }).Error!.Code.Should().Be("maintenance.plan_tasks_invalid");
        PreventivePlan.Create(Planner, Tenant, Draft(tasks: Task("A", new PlanInterval()))).Error!.Code.Should().Be("maintenance.plan_tasks_invalid");
        PreventivePlan.Create(Planner, Tenant, Draft(tasks: [Task("Service"), Task(" service ")])).Error!.Code.Should().Be("maintenance.plan_task_names_repeat");
        PreventivePlan.Create(Planner, Tenant, Draft(tasks: [.. Enumerable.Range(0, 31).Select(i => Task($"T{i}"))])).Error!.Code.Should().Be("maintenance.plan_tasks_invalid");
    }

    [Fact]
    public void Revising_replaces_the_name_and_the_tasks_and_keeps_what_the_plan_is_for()
    {
        var plan = PreventivePlan.Create(Planner, Tenant, Draft()).Value;
        var revised = plan.Revise(Planner, Draft("Excavators 2027", Task("500 h service"), Task("Weekly greasing", new PlanInterval { Days = 7 })));

        revised.IsSuccess.Should().BeTrue();
        plan.Name.Should().Be("Excavators 2027");
        plan.Tasks.Select(t => t.Name).Should().Equal("500 h service", "Weekly greasing");
        plan.AssetType.Should().Be("excavator");
    }

    [Fact]
    public void An_archived_plan_cannot_be_changed_and_archiving_twice_changes_nothing()
    {
        var plan = PreventivePlan.Create(Planner, Tenant, Draft()).Value;

        plan.Archive(Planner).Value.Should().BeTrue();
        plan.Archive(Planner).Value.Should().BeFalse();
        plan.Revise(Planner, Draft("Again")).Error!.Code.Should().Be("maintenance.plan_archived");
        plan.DomainEvents.OfType<PlanSaved>().Count(e => e.Archived).Should().Be(1);
    }
}
