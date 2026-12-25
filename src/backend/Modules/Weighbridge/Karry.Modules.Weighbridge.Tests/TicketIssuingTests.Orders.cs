using System.Net;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Weighbridge.Tests.WeighbridgeCalls;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// A ticket naming a sales order (ADR-0051 §5, P3.6 slice 8): the order must be the ticket's customer's, at the desk's
/// site, for its product, and not cancelled; a ticket taking the order past its tolerance is kept, flagged
/// <c>ORDER_OVER_TOLERANCE</c> for review (TC-P3-SAL-005). Each ticket weighs 26.48 t.
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task A_ticket_past_its_orders_tolerance_is_kept_flagged_for_review_and_the_order_shows_it()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var order = await OrderAsync(quarry, new OrderFor { Quantity = 30m });

        var first = Naming(Record(quarry, TicketNumber.Final(block.First)), order);
        (await HandleAsync(quarry, Signed(quarry, first))).Should().BeOfType<HandlerOutcome.Accepted>("26.48 t of 30 t");
        var second = Naming(Record(quarry, TicketNumber.Final(block.First + 1)), order);
        var outcome = await HandleAsync(quarry, Signed(quarry, second));

        var id = second["ticketId"]!.GetValue<string>();
        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(Guid.Parse(id), [TicketFlags.OrderOverTolerance]), "52.96 t is past 33 t, and never refused");
        (await TicketAsync(quarry, second)).Parties.OrderId.Should().Be(order);
        (await host.ScalarAsync<string>($"SELECT flags::text FROM verification.review_items WHERE record_id = '{id}'")).Should().Contain(TicketFlags.OrderOverTolerance);
        var read = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/sales/orders/{order}") with { Token = quarry.Office.Token }));
        (read.GetProperty("delivered").GetDecimal(), read.GetProperty("tickets").GetInt32(), read.GetProperty("overTolerance").GetBoolean()).Should().Be((52.96m, 2, true));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task A_ticket_exactly_at_its_orders_limit_is_not_flagged()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        (await host.SendAsync(ApiCall.Put("/api/v1/sales/settings/order-tolerance", new { orderTolerancePercent = 0m }) with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.OK);
        var order = await OrderAsync(quarry, new OrderFor { Quantity = 26.48m });

        var record = Naming(Record(quarry, TicketNumber.Final(block.First)), order);

        (await HandleAsync(quarry, Signed(quarry, record))).Should().BeOfType<HandlerOutcome.Accepted>("exactly at the limit is not past it");
    }

    [Fact]
    [Trait("Story", "US-P3-SAL-03")]
    public async Task A_ticket_naming_an_unknown_cancelled_or_anothers_order_is_refused_and_consumes_no_number()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var other = await host.CreatedAsync(ApiCall.Post("/api/v1/sales/customers", new { code = "CLI-2", legalName = "Routes du Sud", basis = "t" }) with { Token = quarry.Office.Token });
        var anothers = await OrderAsync(quarry, new OrderFor { Quantity = 100m, Customer = other });
        var cancelled = await OrderAsync(quarry, new OrderFor { Quantity = 100m });
        (await host.SendAsync(ApiCall.Post($"/api/v1/sales/orders/{cancelled}/cancel", new { reason = "Chantier arrêté" }) with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.OK);

        var refusals = new List<HandlerOutcome>();
        foreach (var order in new[] { Guid.CreateVersion7(), anothers, cancelled })
        {
            refusals.Add(await HandleAsync(quarry, Signed(quarry, Naming(Record(quarry, TicketNumber.Final(block.First)), order))));
        }

        refusals.Should().Equal(
            new HandlerOutcome.Rejected(TicketOrders.OrderUnknown.Code, false),
            new HandlerOutcome.Rejected(TicketOrders.OrderMismatch.Code, false),
            new HandlerOutcome.Rejected(TicketOrders.OrderCancelled.Code, false));
        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.First))))).Should().BeOfType<HandlerOutcome.Accepted>("a refused ticket consumed no number");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task An_orders_day_is_read_by_the_second_pass_on_the_sites_clock_midnight_belonging_to_the_new_day()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var order = await OrderAsync(quarry, new OrderFor { Quantity = 500m });
        // The first pass was yesterday; the day of a load is its second pass's.
        var midnight = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero); // the test sites keep UTC
        var record = Naming(Record(quarry, TicketNumber.Final(block.First)), order);
        record["firstPass"] = Pass(14_250, midnight.AddMinutes(-20));
        record["secondPass"] = Pass(40_730, midnight);
        var outcome = await HandleAsync(quarry, Signed(quarry, record));
        outcome.Should().NotBeOfType<HandlerOutcome.Rejected>($"the ticket is kept: {outcome}");
        var today = DateOnly.FromDateTime(midnight.UtcDateTime);

        var yesterdays = await OrderDayAsync(quarry, order, today.AddDays(-1));
        var todays = await OrderDayAsync(quarry, order, today);

        yesterdays.Should().BeEmpty("a day ends before the next one's midnight");
        todays.Select(t => t.Number).Should().Equal([(long)block.First]);
    }

    /// <summary>The order's day as Documents reads it, in the quarry's company.</summary>
    private async Task<IReadOnlyList<Contracts.TicketFacts>> OrderDayAsync(Quarry quarry, Guid order, DateOnly day)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        var query = new Contracts.OrderDay { OrderId = order, SiteId = quarry.Site, Day = day };
        return await scope.ServiceProvider.GetRequiredService<Contracts.ITicketFacts>().OfOrderDayAsync(query, Ct);
    }

    private static JsonObject Naming(JsonObject record, Guid order)
    {
        record["orderId"] = order.ToString();
        return record;
    }

    /// <summary>An order of the quarry's product at its site, today, for its customer unless another is given.</summary>
    private async Task<Guid> OrderAsync(Quarry quarry, OrderFor order) =>
        await host.CreatedAsync(ApiCall.Post("/api/v1/sales/orders", new
        {
            customerId = order.Customer ?? quarry.Customer,
            siteId = quarry.Site,
            productId = quarry.Product,
            quantity = order.Quantity,
            deliverFrom = Today,
            deliverTo = Today,
            reference = "BC-1",
        }) with
        { Token = quarry.Office.Token });

    private sealed record OrderFor
    {
        public required decimal Quantity { get; init; }

        public Guid? Customer { get; init; }
    }
}
