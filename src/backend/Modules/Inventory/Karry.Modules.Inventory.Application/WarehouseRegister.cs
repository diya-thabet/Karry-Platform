using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Persistence port of the stores (the caller's unit of work, RLS).</summary>
public interface IWarehouseStore
{
    Task<Warehouse?> FindAsync(WarehouseId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Warehouse>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Whether a transfer to or from the store is prepared or on the road.</summary>
    Task<bool> HasOpenTransferAsync(WarehouseId id, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the name is taken or the store changed meanwhile.</summary>
    Task<bool> TrySaveAsync(Warehouse store, CancellationToken cancellationToken);
}

/// <summary>What is asked for a new store.</summary>
public sealed record NewWarehouse(Guid SiteId, string? Name, string? Kind);

/// <summary>A new name or kind; a store never changes site.</summary>
public sealed record WarehouseChange(string? Name, string? Kind);

/// <summary>US-P5-INV-01: the company's stores, each change in the company's ledger.</summary>
public sealed class WarehouseRegister(IWarehouseStore stores, WarehouseAccess access, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("inventory.warehouse_not_found", "No such store on your sites.");

    public static readonly Error NameTaken = Error.Conflict("inventory.warehouse_name_taken", "Another store of the company already has this name.");

    public async Task<IReadOnlyList<Warehouse>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        [.. (await stores.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false))
            .Where(access.Sees)
            .OrderBy(store => store.NameKey, StringComparer.Ordinal)];

    public async Task<Result<Warehouse>> GetAsync(WarehouseId id, CancellationToken cancellationToken) =>
        await stores.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } store && access.Sees(store) ? store : NotFound;

    public async Task<Result<Warehouse>> CreateAsync(NewWarehouse request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sheet = WarehouseSheet.Of(request.Name, request.Kind);
        if (!sheet.IsSuccess)
        {
            return sheet.Error;
        }

        var site = await access.ManagedSiteAsync(request.SiteId, cancellationToken).ConfigureAwait(false);
        if (!site.IsSuccess)
        {
            return site.Error;
        }

        var allowed = await AllowedAsync(sheet.Value.Kind, site.Value, except: null, cancellationToken).ConfigureAwait(false);
        if (!allowed.IsSuccess)
        {
            return allowed.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");
        var store = Warehouse.Create(clock, new WarehousePlace(company, site.Value), sheet.Value, caller.Subject);
        return await stores.TrySaveAsync(store, cancellationToken).ConfigureAwait(false) ? store : NameTaken;
    }

    /// <summary>A new name or kind, on the version the person edited.</summary>
    public async Task<Result<Warehouse>> ChangeAsync(WarehouseId id, WarehouseChange change, uint? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var store = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store;
        }

        if (!RecordVersions.Matches(store.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        // Looked up first: someone who does not see the store learns nothing from what is wrong with the request.
        var sheet = await SheetAsync(change, store.Value.Kind, cancellationToken).ConfigureAwait(false);
        if (!sheet.IsSuccess)
        {
            return sheet.Error;
        }

        var changed = store.Value.Change(clock, sheet.Value, caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return !changed.Value || await stores.TrySaveAsync(store.Value, cancellationToken).ConfigureAwait(false) ? store : NameTaken;
    }

    public async Task<Result<Warehouse>> ArchiveAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (store.IsSuccess && await stores.HasOpenTransferAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return Warehouse.HasOpenTransfer;
        }

        return !store.IsSuccess || !store.Value.Archive(clock, caller.Subject) ? store : await SavedAsync(store.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<Warehouse>> RestoreAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess || store.Value.Status == WarehouseStatus.Active)
        {
            return store;
        }

        var allowed = await AllowedAsync(store.Value.Kind, store.Value.SiteId, store.Value.Id, cancellationToken).ConfigureAwait(false);
        if (!allowed.IsSuccess)
        {
            return allowed.Error;
        }

        store.Value.Restore(clock, caller.Subject);
        return await SavedAsync(store.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The new details, when they are right and the plan allows a store to become of that kind.</summary>
    private async Task<Result<WarehouseSheet>> SheetAsync(WarehouseChange change, WarehouseKind current, CancellationToken cancellationToken)
    {
        var given = WarehouseSheet.Of(change.Name, change.Kind);
        var becomesCentral = given.IsSuccess && given.Value.Kind == WarehouseKind.Central && current != WarehouseKind.Central;
        if (!becomesCentral)
        {
            return given;
        }

        return await access.SeveralStoresAsync(cancellationToken).ConfigureAwait(false) ? given : StorePlan.CentralNotInPlan;
    }

    internal async Task<Result<Warehouse>> ManagedAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        return !store.IsSuccess || access.Manages(store.Value) ? store : WarehouseAccess.SiteForbidden;
    }

    private async Task<Result<Warehouse>> SavedAsync(Warehouse store, CancellationToken cancellationToken) =>
        await stores.TrySaveAsync(store, cancellationToken).ConfigureAwait(false) ? store : RecordVersions.Conflict;

    private async Task<Result<bool>> AllowedAsync(WarehouseKind kind, Guid siteId, WarehouseId? except, CancellationToken cancellationToken)
    {
        var several = await access.SeveralStoresAsync(cancellationToken).ConfigureAwait(false);
        var active = await stores.ListAsync(includeArchived: false, cancellationToken).ConfigureAwait(false);
        return StorePlan.Allows(several, kind, active.Any(other => other.SiteId == siteId && other.Id != except && other.Kind != WarehouseKind.Quarantine));
    }
}
