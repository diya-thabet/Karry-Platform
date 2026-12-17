using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Persistence port of the items (the caller's unit of work, RLS).</summary>
public interface IStockItemStore
{
    Task<StockItem?> FindAsync(StockItemId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<StockItem>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the code is taken or the item changed meanwhile.</summary>
    Task<bool> TrySaveAsync(StockItem item, CancellationToken cancellationToken);

    /// <summary>The items with these codes (tracked, for an import), archived ones included.</summary>
    Task<IReadOnlyList<StockItem>> FindByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>Tracks a new item, saved with the next save of the unit of work.</summary>
    void Add(StockItem item);

    /// <summary>Saves everything tracked in one transaction (an import); false, with nothing saved, when a code was taken meanwhile.</summary>
    Task<bool> TrySaveAllAsync(CancellationToken cancellationToken);
}

/// <summary>US-P5-INV-02: the company's items, each change in the company's ledger.</summary>
public sealed class ItemCatalog(IStockItemStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("inventory.item_not_found", "No such item in this company's list.");

    public static readonly Error CodeTaken = Error.Conflict("inventory.item_code_taken", "Another item of the company already has this code.");

    public async Task<IReadOnlyList<StockItem>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false)).OrderBy(item => item.Code, StringComparer.Ordinal)];

    public async Task<Result<StockItem>> GetAsync(StockItemId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } item ? item : NotFound;

    public async Task<Result<StockItem>> CreateAsync(ItemInput input, CancellationToken cancellationToken)
    {
        var sheet = ItemSheet.Of(input);
        if (!sheet.IsSuccess)
        {
            return sheet.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");
        var item = StockItem.Create(clock, company, sheet.Value, caller.Subject);
        return await store.TrySaveAsync(item, cancellationToken).ConfigureAwait(false) ? item : CodeTaken;
    }

    /// <summary>A new sheet, on the version the person edited.</summary>
    public async Task<Result<StockItem>> ChangeAsync(StockItemId id, ItemInput input, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var item = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!item.IsSuccess)
        {
            return item;
        }

        if (!RecordVersions.Matches(item.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var changed = Apply(item.Value, input);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return !changed.Value || await store.TrySaveAsync(item.Value, cancellationToken).ConfigureAwait(false) ? item : CodeTaken;
    }

    public Task<Result<StockItem>> ArchiveAsync(StockItemId id, CancellationToken cancellationToken) =>
        TransitionAsync(id, item => item.Archive(clock, caller.Subject), cancellationToken);

    public Task<Result<StockItem>> RestoreAsync(StockItemId id, CancellationToken cancellationToken) =>
        TransitionAsync(id, item => item.Restore(clock, caller.Subject), cancellationToken);

    private Result<bool> Apply(StockItem item, ItemInput input)
    {
        var sheet = ItemSheet.Of(input);
        return sheet.IsSuccess ? item.Change(clock, sheet.Value, caller.Subject) : sheet.Error;
    }

    private async Task<Result<StockItem>> TransitionAsync(StockItemId id, Func<StockItem, bool> transition, CancellationToken cancellationToken)
    {
        var item = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!item.IsSuccess || !transition(item.Value))
        {
            return item;
        }

        return await store.TrySaveAsync(item.Value, cancellationToken).ConfigureAwait(false) ? item : RecordVersions.Conflict;
    }
}
