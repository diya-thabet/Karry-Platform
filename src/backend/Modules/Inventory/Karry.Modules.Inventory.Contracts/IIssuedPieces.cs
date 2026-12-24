namespace Karry.Modules.Inventory.Contracts;

/// <summary>One piece followed by serial number that was issued and has not come back.</summary>
public sealed record IssuedPiece(string ItemCode, string Serial);

/// <summary>
/// The pieces issued to a work order, for Maintenance to offer when a part is replaced (ADR-0058 §11). The current
/// tenant's only (RLS).
/// </summary>
public interface IIssuedPieces
{
    /// <summary>A serial number is as the stock keeps it: without the blanks around it, in capitals.</summary>
    Task<IReadOnlyList<IssuedPiece>> OfWorkOrderAsync(Guid workOrderId, CancellationToken cancellationToken);
}
