using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// The sales order a ticket names (ADR-0051 §5): it must be the ticket's customer's, at the desk's site, for its product,
/// and not cancelled, or the ticket is refused. Its limit and what its other tickets delivered let the ticket be flagged
/// past the tolerance, which never refuses it.
/// </summary>
public sealed class TicketOrders(ISalesDirectory sales, IOrderProgress progress)
{
    public static readonly Error OrderUnknown = Error.Validation("weighbridge.order_unknown", "No such sales order in this company.");

    public static readonly Error OrderMismatch = Error.Validation(
        "weighbridge.order_mismatch", "The order is for another customer, site or product than the ticket.");

    public static readonly Error OrderCancelled = Error.Conflict("weighbridge.order_cancelled", "The order is cancelled.");

    /// <summary>The order's limit for the ticket; null when the ticket names no order.</summary>
    public async Task<Result<OrderLimit?>> LimitAsync(Guid siteId, TicketRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.OrderId is not { } id)
        {
            return (OrderLimit?)null;
        }

        var order = await sales.OrderAsync(id, cancellationToken).ConfigureAwait(false);
        if (Problem(order, siteId, record) is { } problem)
        {
            return problem;
        }

        var delivered = (await progress.DeliveredAsync([id], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(id);
        return Limit(order!, delivered);
    }

    private static Error? Problem(OrderSummary? order, Guid siteId, TicketRecord record)
    {
        if (order is null)
        {
            return OrderUnknown;
        }

        if (order.Cancelled)
        {
            return OrderCancelled;
        }

        return (order.CustomerId, order.SiteId, order.ProductId) == (record.CustomerId, siteId, record.ProductId) ? null : OrderMismatch;
    }

    private static OrderLimit Limit(OrderSummary order, OrderDelivered? delivered)
    {
        var unit = order.Unit == "m3-loose" ? TicketBasis.CubicMetresLoose : TicketBasis.Tonnes;
        var sofar = unit == TicketBasis.CubicMetresLoose ? delivered?.CubicMetresLoose : delivered?.Tonnes;
        return new OrderLimit { Unit = unit, Delivered = sofar ?? 0m, Limit = order.Limit };
    }
}

/// <summary>What a signed ticket names that must hold before it is issued: the ticket it corrects, and its order.</summary>
public sealed class TicketChecks(TicketCorrections corrections, TicketOrders orders, TicketRuleJudging rules)
{
    /// <summary>The weighbridge rules on the ticket just issued (US-P3-WB-04): they flag, they never refuse.</summary>
    public Task<IReadOnlyList<string>> JudgeAsync(ScaleTicket ticket, JsonElement payload, ISyncTransaction transaction, CancellationToken cancellationToken) =>
        rules.JudgeAsync(ticket, payload, transaction, cancellationToken);

    /// <summary>The order's limit (null for none), or why the ticket is refused for good.</summary>
    public async Task<Result<OrderLimit?>> CheckAsync(Guid siteId, TicketRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (await corrections.ProblemAsync(siteId, record.Corrects, cancellationToken).ConfigureAwait(false) is { } wrong)
        {
            return wrong;
        }

        return await orders.LimitAsync(siteId, record, cancellationToken).ConfigureAwait(false);
    }
}
