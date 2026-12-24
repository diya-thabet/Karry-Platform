using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Persistence port of the bins of the stores (the caller's unit of work, RLS).</summary>
public interface IBinStore
{
    Task<IReadOnlyList<Bin>> ListAsync(WarehouseId store, CancellationToken cancellationToken);

    Task<Bin?> FindAsync(BinId id, CancellationToken cancellationToken);

    /// <summary>Whether any stock or serial number is in the bin.</summary>
    Task<bool> HoldsStockAsync(BinId id, CancellationToken cancellationToken);

    void Add(Bin bin);

    /// <summary>What was moved between the store's bins, newest first.</summary>
    Task<IReadOnlyList<BinMove>> MovesAsync(WarehouseId store, CancellationToken cancellationToken);

    void Add(BinMove move);

    /// <summary>Saves with its events; false, with nothing saved, when the code is taken or the bin changed meanwhile.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>The bins of a store: who sees them, and who adds and archives them (US-P5-INV-01 AC3).</summary>
public sealed class BinRegister(IBinStore bins, WarehouseRegister stores, ICallerAccess caller, TimeProvider clock)
{
    public async Task<Result<IReadOnlyList<Bin>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await stores.GetAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? Result.Success<IReadOnlyList<Bin>>([.. (await bins.ListAsync(warehouse, cancellationToken).ConfigureAwait(false)).OrderBy(bin => bin.Code, StringComparer.Ordinal)])
            : store.Error;
    }

    public async Task<Result<Bin>> AddAsync(WarehouseId warehouse, BinSheet sheet, CancellationToken cancellationToken)
    {
        var store = await stores.ManagedAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (store.Value.Status == WarehouseStatus.Archived)
        {
            return Warehouse.IsArchived;
        }

        var bin = Bin.Add(clock, store.Value, sheet, caller.Subject);
        if (!bin.IsSuccess)
        {
            return bin;
        }

        bins.Add(bin.Value);
        return await bins.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? bin : Bin.CodeTaken;
    }

    public async Task<Result<Bin>> ArchiveAsync(WarehouseId warehouse, BinId id, CancellationToken cancellationToken)
    {
        var store = await stores.ManagedAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (await bins.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } bin || bin.WarehouseId != warehouse)
        {
            return Bin.NotFound;
        }

        if (bin.Status == BinStatus.Active && await bins.HoldsStockAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return Bin.HoldsStock;
        }

        bin.Archive(clock, caller.Subject);
        return await bins.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? bin : RecordVersions.Conflict;
    }
}
