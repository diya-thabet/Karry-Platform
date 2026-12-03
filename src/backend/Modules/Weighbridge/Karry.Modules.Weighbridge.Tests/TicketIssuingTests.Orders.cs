using System.Net;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;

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
        (await ScalarAsync($"SELECT flags::text FROM verification.review_items WHERE record_id = '{id}'")).Should().Contain(TicketFlags.OrderOverTolerance);
        var read = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders/{order}", quarry.Office));
        (read.GetProperty("delivered").GetDecimal(), read.GetProperty("tickets").GetInt32(), read.GetProperty("overTolerance").GetBoolean()).Should().Be((52.96m, 2, true));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task A_ticket_exactly_at_its_orders_limit_is_not_flagged()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        (await SendAsync(HttpMethod.Put, "/api/v1/sales/settings/order-tolerance", quarry.Office, new { orderTolerancePercent = 0m })).StatusCode.Should().Be(HttpStatusCode.OK);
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
        var other = await CreatedAsync("/api/v1/sales/customers", quarry.Office, new { code = "CLI-2", legalName = "Routes du Sud", basis = "t" });
        var anothers = await OrderAsync(quarry, new OrderFor { Quantity = 100m, Customer = other });
        var cancelled = await OrderAsync(quarry, new OrderFor { Quantity = 100m });
        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{cancelled}/cancel", quarry.Office, new { reason = "Chantier arrêté" })).StatusCode.Should().Be(HttpStatusCode.OK);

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

    private static JsonObject Naming(JsonObject record, Guid order)
    {
        record["orderId"] = order.ToString();
        return record;
    }

    /// <summary>An order of the quarry's product at its site, today, for its customer unless another is given.</summary>
    private async Task<Guid> OrderAsync(Quarry quarry, OrderFor order) =>
        await CreatedAsync("/api/v1/sales/orders", quarry.Office, new
        {
            customerId = order.Customer ?? quarry.Customer,
            siteId = quarry.Site,
            productId = quarry.Product,
            quantity = order.Quantity,
            deliverFrom = Today,
            deliverTo = Today,
            reference = "BC-1",
        });

    private sealed record OrderFor
    {
        public required decimal Quantity { get; init; }

        public Guid? Customer { get; init; }
    }
}
