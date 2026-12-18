using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Whose stock the caller reads and receives into: a store they do not see is not found.</summary>
public sealed class StockAccess(IWarehouseStore stores, ICallerAccess caller)
{
    public static readonly Error ReceiveForbidden = Error.Forbidden("inventory.stock_forbidden", "You do not receive goods into this store.");

    /// <summary>Who is posting, for the ledger.</summary>
    public string? Subject => caller.Subject;

    public bool Reads(Warehouse store) => Covers(InventoryPermissions.StockRead, store);

    public async Task<Result<Warehouse>> ReadingAsync(WarehouseId id, CancellationToken cancellationToken) =>
        await stores.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } store && Covers(InventoryPermissions.StockRead, store)
            ? store
            : WarehouseRegister.NotFound;

    public async Task<Result<Warehouse>> ApprovingAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await ReadingAsync(id, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess && !Covers(InventoryPermissions.StockApproveOpening, store.Value) ? OpeningBalance.Forbidden : store;
    }

    public async Task<Result<Warehouse>> ReceivingAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await ReadingAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store;
        }

        if (!Covers(InventoryPermissions.StockReceive, store.Value))
        {
            return ReceiveForbidden;
        }

        return store.Value.Status == WarehouseStatus.Archived ? Warehouse.IsArchived : store;
    }

    private bool Covers(string permission, Warehouse store) => caller.Current.ScopeOf(permission).CoversWarehouse(store.Id.Value, store.SiteId);
}
