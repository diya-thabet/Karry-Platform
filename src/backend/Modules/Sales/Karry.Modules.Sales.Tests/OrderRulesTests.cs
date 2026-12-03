using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Sales.Tests;

/// <summary>The rules of an order (ADR-0051 §5) without a database.</summary>
[Trait("Story", "US-P3-SAL-03")]
public sealed class OrderRulesTests
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));

    private static OrderTerms Terms(decimal quantity = 100m) => new()
    {
        CustomerId = Guid.NewGuid(),
        SiteId = Guid.NewGuid(),
        ProductId = Guid.NewGuid(),
        Quantity = quantity,
        Unit = "t",
        DeliverFrom = new DateOnly(2026, 12, 3),
        DeliverTo = new DateOnly(2026, 12, 17),
    };

    [Theory]
    [Trait("TestCase", "TC-P3-SAL-005")]
    [InlineData(100, 0, 110, false)] // exactly at the tolerance: not past it
    [InlineData(100, 0, 110.001, true)]
    [InlineData(100, 100, 10.001, true)] // what is delivered plus the ticket being weighed
    [InlineData(100, 0, 100, false)]
    public void An_order_is_past_its_tolerance_only_beyond_quantity_and_percent(decimal ordered, decimal delivered, decimal adding, bool past) =>
        OrderRules.OverTolerance(ordered, delivered, adding, 10m).Should().Be(past);

    [Theory]
    [InlineData(0.001, true)]
    [InlineData(1_000_000, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(0.0005, false)]
    [InlineData(1_000_000.001, false)]
    public void A_quantity_is_positive_bounded_and_to_the_kilogram(decimal quantity, bool valid) => OrderRules.IsQuantity(quantity).Should().Be(valid);

    [Fact]
    public void The_same_terms_change_nothing_and_a_closed_order_refuses_new_ones()
    {
        var order = SalesOrder.Create(Clock, new TenantId(Guid.NewGuid()), Terms(), "commercial-1").Value;
        order.ClearDomainEvents();

        order.Change(Clock, order.Terms with { }, "commercial-1").Should().BeNull();
        order.DomainEvents.Should().BeEmpty();

        order.Fulfil(Clock, "commercial-1").Should().BeNull();
        order.Change(Clock, Terms(120m), "commercial-1").Should().Be(OrderRules.Closed);
        order.Fulfil(Clock, "commercial-1").Should().Be(OrderRules.Closed);
    }

    [Fact]
    public void The_tolerance_is_a_percent_to_one_decimal()
    {
        var settings = SalesSettings.Defaults(new TenantId(Guid.NewGuid()));

        settings.OrderTolerancePercent.Should().Be(10m);
        settings.SetTolerance(12.55m, "admin-1", Clock).Should().Be(SalesSettings.ToleranceInvalid);
        settings.SetTolerance(-1m, "admin-1", Clock).Should().Be(SalesSettings.ToleranceInvalid);
        settings.SetTolerance(0m, "admin-1", Clock).Should().BeNull();
        settings.OrderTolerancePercent.Should().Be(0m);
    }
}
