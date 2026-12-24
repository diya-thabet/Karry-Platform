using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>A transfer as someone sees it: the names of its stores, and the site they see it from (its costs are masked by that site).</summary>
public sealed record StoreTransfer(StockTransfer Transfer, Guid SiteId, string FromName, string ToName);

/// <summary>Whoever reads the stock of either store sees a transfer, and nothing else of the other store (ADR-0060 §10).</summary>
public sealed class TransferView(ITransferStore transfers, IWarehouseStore stores, StockAccess access)
{
    /// <summary>Who acts, for the record.</summary>
    public string? Subject => access.Subject;

    public async Task<Result<IReadOnlyList<StoreTransfer>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var names = (await stores.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false)).ToDictionary(one => one.Id, one => one.Name);
        var found = await transfers.OfStoreAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<StoreTransfer>>([.. found.Select(one => new StoreTransfer(one, store.Value.SiteId, names[one.FromId], names[one.ToId]))]);
    }

    public async Task<Result<StoreTransfer>> GetAsync(StockTransferId id, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? Of(found.Value.Transfer, found.Value.Route) : found.Error;
    }

    /// <summary>The pieces of an item on the road in the transfers the caller sees.</summary>
    public async Task<IReadOnlyList<SerialOnRoad>> OnRoadAsync(StockItemId item, CancellationToken cancellationToken)
    {
        var seen = new List<SerialOnRoad>();
        foreach (var transfer in (await transfers.OnRoadAsync(item, cancellationToken).ConfigureAwait(false)).GroupBy(piece => piece.TransferId))
        {
            var found = await FindAsync(transfer.Key, cancellationToken).ConfigureAwait(false);
            if (found.IsSuccess)
            {
                seen.AddRange(transfer.Select(piece => new SerialOnRoad(piece.Serial, transfer.Key.Value, found.Value.Transfer.Number.ToString())));
            }
        }

        return [.. seen.OrderBy(piece => piece.Serial, StringComparer.Ordinal)];
    }

    /// <summary>A transfer the caller sees, with its two stores.</summary>
    public async Task<Result<(StockTransfer Transfer, TransferRoute Route)>> FindAsync(StockTransferId id, CancellationToken cancellationToken)
    {
        if (await transfers.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } transfer)
        {
            return StockTransfer.NotFound;
        }

        var route = new TransferRoute(await StoreAsync(transfer.FromId, cancellationToken).ConfigureAwait(false), await StoreAsync(transfer.ToId, cancellationToken).ConfigureAwait(false));
        return access.Reads(route.From) || access.Reads(route.To) ? (transfer, route) : StockTransfer.NotFound;
    }

    public StoreTransfer Of(StockTransfer transfer, TransferRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return new(transfer, (access.Reads(route.From) ? route.From : route.To).SiteId, route.From.Name, route.To.Name);
    }

    private async Task<Warehouse> StoreAsync(WarehouseId id, CancellationToken cancellationToken) =>
        await stores.FindAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("A store of the transfer is not known.");
}
