namespace Karry.Modules.Weighbridge.Contracts;

/// <summary>
/// What the company's tickets delivered against one order (ADR-0051 §5): the count of the tickets that still count and
/// their quantities in both units a quarry sells in. A ticket whose reversal is effective counts for nothing (the pair
/// weighs zero); a pending or declined reversal changes nothing. <c>CubicMetresLoose</c> adds the tickets that carry a
/// volume (a customer invoiced in loose m³).
/// </summary>
public sealed record OrderDelivered(int Tickets, decimal Tonnes, decimal CubicMetresLoose);

/// <summary>The delivered quantities of orders, read in the caller's unit of work (RLS: the current company).</summary>
public interface IOrderProgress
{
    /// <summary>Each asked order with at least one counted ticket; an order with none is left out.</summary>
    Task<IReadOnlyDictionary<Guid, OrderDelivered>> DeliveredAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
}
