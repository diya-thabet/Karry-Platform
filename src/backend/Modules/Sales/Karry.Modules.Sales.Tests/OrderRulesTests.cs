using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Sales.Tests;

/// <summary>The rules of an order (ADR-0051 §5) without a database.</summary>
[Trait("Story", "US-P3-SAL-03")]
public sealed class OrderRulesTests
{
    private static readonly Acting By = new() { Clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)), Actor = "commercial-1" };

    private static readonly OrderTerms Terms = new()
    {
        CustomerId = Guid.NewGuid(),
        SiteId = Guid.NewGuid(),
        ProductId = Guid.NewGuid(),
        Quantity = 100m,
        Unit = "t",
        DeliverFrom = new DateOnly(2026, 12, 3),
        DeliverTo = new DateOnly(2026, 12, 17),
    };

    [Theory]
    [Trait("TestCase", "TC-P3-SAL-005")]
    [InlineData(110, false)] // exactly at the tolerance: not past it
    [InlineData(110.001, true)]
    [InlineData(100, false)]
    public void An_order_is_past_its_tolerance_only_beyond_quantity_and_percent(decimal delivered, bool past) =>
        SalesSettings.Defaults(new TenantId(Guid.NewGuid())).Exceeded(Terms, delivered).Should().Be(past);

    [Theory]
    [InlineData(0.001, true)]
    [InlineData(1_000_000, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(0.0005, false)]
    [InlineData(1_000_000.001, false)]
    public void A_quantity_is_positive_bounded_and_to_the_kilogram(decimal quantity, bool valid) =>
        (OrderRules.Problem(Terms with { Quantity = quantity }) is null).Should().Be(valid);

    [Fact]
    public void The_same_terms_change_nothing_and_a_closed_order_refuses_new_ones()
    {
        var order = SalesOrder.Create(By, new TenantId(Guid.NewGuid()), Terms).Value;
        order.ClearDomainEvents();

        order.Change(By, Terms with { }).Should().BeNull();
        order.DomainEvents.Should().BeEmpty();

        order.Fulfil(By).Should().BeNull();
        order.Change(By, Terms with { Quantity = 120m }).Should().Be(OrderRules.Closed);
        order.Cancel(By, "Too late").Should().Be(OrderRules.Closed);
        order.CancelReason.Should().BeNull("a refused cancellation leaves no reason");
    }

    [Fact]
    public void The_tolerance_is_a_percent_to_one_decimal()
    {
        var settings = SalesSettings.Defaults(new TenantId(Guid.NewGuid()));

        settings.OrderTolerancePercent.Should().Be(10m);
        settings.SetTolerance(By, 12.55m).Should().Be(SalesSettings.ToleranceInvalid);
        settings.SetTolerance(By, -1m).Should().Be(SalesSettings.ToleranceInvalid);
        settings.SetTolerance(By, 100.5m).Should().Be(SalesSettings.ToleranceInvalid);
        settings.SetTolerance(By, 0m).Should().BeNull();
        settings.OrderTolerancePercent.Should().Be(0m);
    }
}
