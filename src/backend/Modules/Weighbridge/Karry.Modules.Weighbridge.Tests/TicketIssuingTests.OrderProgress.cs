using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// What tickets delivered against an order (ADR-0051 §5), as Sales reads it: the tickets naming the order, an
/// effectively reversed one counting for nothing. Tickets name an order from the desk in slice 8; here copies of an
/// issued ticket name one (the table refuses every update).
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-SAL-03")]
    public async Task An_order_s_progress_adds_its_tickets_and_leaves_out_an_effectively_reversed_one()
    {
        var (quarry, original) = await TicketAsync();
        var (order, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var first = await NamingAsync(quarry, original, order, 1);
        var reversed = await NamingAsync(quarry, original, order, 2);
        var pending = await NamingAsync(quarry, original, order, 3);
        await NamingAsync(quarry, original, other, 4);
        await EffectiveAsync(quarry, reversed);
        await RequestedAsync(quarry, pending);

        var delivered = await DeliveredAsync(quarry, [order, other, Guid.CreateVersion7()]);

        delivered.Keys.Should().BeEquivalentTo([order, other], "an order without a ticket is left out");
        delivered[order].Should().Be(new OrderDelivered(2, first.Amounts.Tonnes * 2, 0m), "a pending reversal changes nothing");
        delivered[other].Tickets.Should().Be(1);
    }

    /// <summary>A copy of <paramref name="ticket"/> naming <paramref name="order"/>, as stored.</summary>
    private async Task<ScaleTicket> NamingAsync(Quarry quarry, ScaleTicket ticket, Guid order, int copy)
    {
        var id = Guid.CreateVersion7();
        await host.ExecuteAsync(Copy(ticket, $"'id', '{id}', 'order_id', '{order}', 'provisional_number', 'P-ORDER-{copy}'"));
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        return (await scope.ServiceProvider.GetRequiredService<ITicketStore>().FindAsync(new ScaleTicketId(id), Ct))!;
    }

    private async Task<IReadOnlyDictionary<Guid, OrderDelivered>> DeliveredAsync(Quarry quarry, Guid[] orders)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        return await scope.ServiceProvider.GetRequiredService<IOrderProgress>().DeliveredAsync(orders, Ct);
    }
}
