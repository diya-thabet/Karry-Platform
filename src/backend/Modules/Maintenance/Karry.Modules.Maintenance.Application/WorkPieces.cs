using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>
/// The pieces a replacement may put on (ADR-0058 §11): those issued to the work order that are still out and not already
/// on the machine. They are offered, never required: a part can come from elsewhere than a store.
/// </summary>
public sealed class WorkPieces(WorkOrderOperations orders, IIssuedPieces issued, IInstallationStore installations)
{
    public async Task<Result<IReadOnlyList<IssuedPiece>>> OfAsync(WorkOrderId id, CancellationToken cancellationToken)
    {
        var order = await orders.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!order.IsSuccess)
        {
            return order.Error;
        }

        var pieces = await issued.OfWorkOrderAsync(id.Value, cancellationToken).ConfigureAwait(false);
        var fitted = (await installations.FittedAsync(order.Value.AssetId, cancellationToken).ConfigureAwait(false))
            .Select(part => Tidy(part.Part.SerialNumber)).ToHashSet(StringComparer.Ordinal);
        return Result.Success<IReadOnlyList<IssuedPiece>>([.. pieces.Where(piece => !fitted.Contains(Tidy(piece.Serial)))]);
    }

    /// <summary>A fitted part keeps its number as it was typed; the stock keeps it in capitals: compared, they are the same.</summary>
    private static string Tidy(string? serial) => (serial ?? string.Empty).Trim().ToUpperInvariant();
}
