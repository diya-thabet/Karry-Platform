using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>A site's day totals (ADR-0051 §6): an effectively reversed ticket counts for nothing, lines are sorted, walk-in sales are one line.</summary>
[Trait("TestCase", "TC-P3-WB-022")]
public sealed class DayTotalsTests
{
    private static readonly Guid Gravel = Guid.Parse("0197abcd-0000-7000-8000-00000000b002");
    private static readonly Guid Sand = Guid.Parse("0197abcd-0000-7000-8000-00000000b001");
    private static readonly Guid Customer = Guid.Parse("0197abcd-0000-7000-8000-00000000c001");

    [Fact]
    public void An_effectively_reversed_ticket_is_counted_apart_and_lines_are_sorted_with_walk_in_sales_first()
    {
        DayTicket[] tickets =
        [
            new() { ProductId = Gravel, CustomerId = Customer, NetKg = 24_000 },
            new() { ProductId = Sand, NetKg = 10_000 },
            new() { ProductId = Gravel, CustomerId = Customer, NetKg = 25_000, Reversed = true },
            new() { ProductId = Gravel, CustomerId = Customer, NetKg = 26_480 },
        ];

        var totals = DayTotals.Of(tickets);

        (totals.Tickets, totals.Reversed, totals.NetKg).Should().Be((3, 1, 60_480L));
        totals.Products.Should().Equal(new TotalLine { Id = Sand, Tickets = 1, NetKg = 10_000 }, new TotalLine { Id = Gravel, Tickets = 2, NetKg = 50_480 });
        totals.Customers.Should().Equal(new TotalLine { Id = null, Tickets = 1, NetKg = 10_000 }, new TotalLine { Id = Customer, Tickets = 2, NetKg = 50_480 });
    }

    [Fact]
    public void The_totals_hash_does_not_depend_on_the_order_the_tickets_came_in()
    {
        var one = new DayTicket { ProductId = Gravel, CustomerId = Customer, NetKg = 24_000 };
        var two = new DayTicket { ProductId = Sand, NetKg = 10_000 };

        DayTotalsReading.HashOf(DayTotals.Of([one, two])).Should().Be(DayTotalsReading.HashOf(DayTotals.Of([two, one])))
            .And.StartWith("sha256:");
        DayTotalsReading.HashOf(DayTotals.Of([one])).Should().NotBe(DayTotalsReading.HashOf(DayTotals.Of([one, two])));
    }
}
