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

    /// <summary>Who decides on opening balances.</summary>
    public static readonly (string Permission, Error Refusal) Openings = (InventoryPermissions.StockApproveOpening, OpeningBalance.Forbidden);

    /// <summary>Who decides on adjustments.</summary>
    public static readonly (string Permission, Error Refusal) Adjustments = (InventoryPermissions.StockApproveAdjustment, StockAdjustment.Forbidden);

    /// <summary>A store whose opening balances or adjustments (<paramref name="needs"/>) the caller decides on; rejecting is allowed in an archived store too.</summary>
    public async Task<Result<Warehouse>> DecidingAsync(WarehouseId id, (string Permission, Error Refusal) needs, CancellationToken cancellationToken)
    {
        var store = await ReadingAsync(id, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess && !Covers(needs.Permission, store.Value) ? needs.Refusal : store;
    }

    public async Task<Result<Warehouse>> ApprovingAsync(WarehouseId id, (string Permission, Error Refusal) needs, CancellationToken cancellationToken)
    {
        var store = await DecidingAsync(id, needs, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess && store.Value.Status == WarehouseStatus.Archived ? Warehouse.IsArchived : store;
    }

    public static readonly Error IssueForbidden = Error.Forbidden("inventory.issue_forbidden", "You do not issue parts from this store.");

    public Task<Result<Warehouse>> IssuingAsync(WarehouseId id, CancellationToken cancellationToken) =>
        UsableAsync(id, (InventoryPermissions.StockIssue, IssueForbidden), cancellationToken);

    /// <summary>Any active store, quarantine too: what is written off leaves it here.</summary>
    public Task<Result<Warehouse>> AdjustingAsync(WarehouseId id, CancellationToken cancellationToken) =>
        ActiveAsync(id, (InventoryPermissions.StockAdjust, StockAdjustment.Forbidden), cancellationToken);

    /// <summary>A quarantine store, for those who issue: they take the worn parts back.</summary>
    public async Task<Result<Warehouse>> QuarantiningAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await ActiveAsync(id, (InventoryPermissions.StockIssue, IssueForbidden), cancellationToken).ConfigureAwait(false);
        return store.IsSuccess && store.Value.Kind != WarehouseKind.Quarantine ? Warehouse.NotQuarantine : store;
    }

    public Task<Result<Warehouse>> ReceivingAsync(WarehouseId id, CancellationToken cancellationToken) =>
        UsableAsync(id, (InventoryPermissions.StockReceive, ReceiveForbidden), cancellationToken);

    /// <summary>Whether the caller settles the differences of the transfers to and from a store.</summary>
    public bool Settles(Warehouse store) => Covers(InventoryPermissions.TransfersSettle, store);

    /// <summary>The store goods are sent from.</summary>
    public Task<Result<Warehouse>> SendingAsync(WarehouseId id, CancellationToken cancellationToken) =>
        UsableAsync(id, (InventoryPermissions.StockTransfer, StockTransfer.Forbidden), cancellationToken);

    /// <summary>An active store whose stock is for use: a quarantine store's is not.</summary>
    private async Task<Result<Warehouse>> UsableAsync(WarehouseId id, (string Permission, Error Refusal) needs, CancellationToken cancellationToken)
    {
        var store = await ActiveAsync(id, needs, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess && store.Value.Kind == WarehouseKind.Quarantine ? Warehouse.IsQuarantine : store;
    }

    /// <summary>A store the caller sees, may act on with <paramref name="needs"/>, and that is not archived.</summary>
    private async Task<Result<Warehouse>> ActiveAsync(WarehouseId id, (string Permission, Error Refusal) needs, CancellationToken cancellationToken)
    {
        var store = await ReadingAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store;
        }

        if (!Covers(needs.Permission, store.Value))
        {
            return needs.Refusal;
        }

        return store.Value.Status == WarehouseStatus.Archived ? Warehouse.IsArchived : store;
    }

    private bool Covers(string permission, Warehouse store) => caller.Current.ScopeOf(permission).CoversWarehouse(store.Id.Value, store.SiteId);
}
