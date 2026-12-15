using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>When to order, and the life of an order (US-P4-MNT-12, engine §10.5).</summary>
[Trait("Story", "US-P4-MNT-12")]
public sealed class ProcurementAlertTests
{
    private static readonly AlertFigures Figures = new()
    {
        AssetId = Guid.CreateVersion7(),
        AssetCode = "CON-01",
        SiteId = Guid.CreateVersion7(),
        PartName = "Jaw liner",
        Position = "Fixed jaw",
        DaysLeft = 16,
        Unit = "tonnes",
        Estimated = false,
        LeadTimeDays = 30,
        BufferDays = 7,
        OrderBy = new DateOnly(2026, 11, 24),
        PartNumbers = [],
        Formula = "rul-1",
    };

    private static readonly Doer Planner = new(TimeProvider.System, "p");

    /// <summary>The actions that lead to each state.</summary>
    private static readonly Dictionary<AlertStatus, string[]> Paths = new()
    {
        [AlertStatus.Open] = [],
        [AlertStatus.Acknowledged] = ["acknowledge"],
        [AlertStatus.Ordered] = ["order"],
        [AlertStatus.Received] = ["order", "receive"],
        [AlertStatus.Closed] = ["order", "receive", "close"],
        [AlertStatus.Dismissed] = ["dismiss"],
    };

    private static ProcurementAlert Raised() =>
        ProcurementAlert.Raise(Planner, new TenantId(Guid.CreateVersion7()), (Guid.CreateVersion7(), Figures));

    private static ProcurementAlert In(AlertStatus status)
    {
        var alert = Raised();
        foreach (var action in Paths[status])
        {
            alert.Take(Planner, Step(action)).IsSuccess.Should().BeTrue();
        }

        return alert;
    }

    private static AlertStep Step(string action) => new(action, "PO-77", "Kept in service");

    [Fact]
    public void GE_12_16_days_left_with_30_days_to_deliver_and_7_of_buffer_is_21_days_late()
    {
        var today = new DateOnly(2026, 12, 15);

        var supply = new Supply { DaysLeft = 16, LeadTimeDays = 30, BufferDays = 7 };

        supply.Due.Should().BeTrue();
        supply.OrderBy(today).Should().Be(today.AddDays(-21));
    }

    [Theory]
    [InlineData(38, false)]
    [InlineData(37, true)]
    [InlineData(0, true)]
    public void It_is_due_from_the_day_the_days_left_reach_the_lead_time_and_the_buffer(int daysLeft, bool due) =>
        new Supply { DaysLeft = daysLeft, LeadTimeDays = 30, BufferDays = 7 }.Due.Should().Be(due);

    [Theory]
    [InlineData("acknowledge", "Open")]
    [InlineData("order", "Open,Acknowledged")]
    [InlineData("receive", "Ordered")]
    [InlineData("close", "Received")]
    [InlineData("dismiss", "Open,Acknowledged,Ordered")]
    public void Each_action_is_taken_from_its_states_and_from_no_other(string action, string from)
    {
        foreach (var status in Enum.GetValues<AlertStatus>())
        {
            var taken = In(status).Take(Planner, Step(action));

            taken.IsSuccess.Should().Be(from.Split(',').Contains(status.ToString()), $"{action} from {status}");
        }
    }

    [Theory]
    [InlineData("order", "maintenance.order_reference_required")]
    [InlineData("dismiss", "maintenance.dismiss_reason_required")]
    [InlineData("burn", "maintenance.alert_action_invalid")]
    public void An_order_needs_its_reference_and_a_dismissal_its_reason(string action, string code)
    {
        var refused = Raised().Take(Planner, new AlertStep(action, " ", null));

        refused.Error!.Code.Should().Be(code);
    }

    [Fact]
    public void Taking_the_part_off_closes_the_alert_and_a_finished_one_takes_no_stock_mark()
    {
        var alert = In(AlertStatus.Ordered);
        alert.Stock(Planner, true).Value.Should().BeTrue();
        alert.Stock(Planner, true).Value.Should().BeFalse();

        alert.PartRemoved(Planner);

        alert.Status.Should().Be(AlertStatus.Closed);
        alert.OrderReference.Should().Be("PO-77");
        alert.Stock(Planner, false).IsSuccess.Should().BeFalse();
    }
}
