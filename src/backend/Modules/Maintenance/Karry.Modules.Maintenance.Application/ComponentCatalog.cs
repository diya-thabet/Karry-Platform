using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Persistence port of the catalogue (the caller's unit of work, RLS).</summary>
public interface IComponentStore
{
    Task<ComponentType?> FindAsync(ComponentTypeId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<ComponentType>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>
    /// Saves with its events; false, with nothing saved, when the name is already used in the company (unique index) or
    /// the part changed since it was loaded (its <see cref="ComponentType.Version"/>).
    /// </summary>
    Task<bool> TrySaveAsync(ComponentType part, CancellationToken cancellationToken);

    /// <summary>The parts with these name keys (tracked, for an import), archived ones included.</summary>
    Task<IReadOnlyList<ComponentType>> FindByNamesAsync(IReadOnlyCollection<string> nameKeys, CancellationToken cancellationToken);

    /// <summary>Tracks a new part, saved with the next save of the unit of work.</summary>
    void Add(ComponentType part);

    /// <summary>Saves everything tracked in one transaction (an import); false, with nothing saved, when a name was taken meanwhile.</summary>
    Task<bool> TrySaveAllAsync(CancellationToken cancellationToken);
}

/// <summary>US-P4-MNT-01: the company's catalogue of parts, each change in the company's ledger.</summary>
public sealed class ComponentCatalog(IComponentStore store, IAssetTypeBook types, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.component_not_found", "No such part in this company's catalogue.");

    public static readonly Error NotInLibrary = Error.NotFound("maintenance.library_part_not_found", "The library has no such part.");

    public static readonly Error LibraryPartTaken = Error.Conflict("maintenance.library_part_taken", "This library part is already in the catalogue.");

    public static readonly Error NameTaken = Error.Conflict("maintenance.component_name_taken", "Another part of the catalogue already has this name.");

    public async Task<IReadOnlyList<ComponentType>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false)).OrderBy(part => part.NameKey, StringComparer.Ordinal)];

    public async Task<Result<ComponentType>> GetAsync(ComponentTypeId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } part ? part : NotFound;

    public async Task<Result<ComponentType>> CreateAsync(ComponentInput input, CancellationToken cancellationToken)
    {
        var sheet = ComponentRules.Sheet(input, types.Knows);
        if (!sheet.IsSuccess)
        {
            return sheet.Error;
        }

        return await AddAsync(sheet.Value, libraryKey: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A part of the library under the company's name for it, marked unconfirmed (US-P4-MNT-01 AC2).</summary>
    public async Task<Result<ComponentType>> AddFromLibraryAsync(string key, string? name, CancellationToken cancellationToken)
    {
        if (ComponentLibrary.Find(key) is not { } proposed)
        {
            return NotInLibrary;
        }

        // Archived ones count: they keep their history, and are restored rather than taken again.
        var parts = await store.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false);
        if (parts.Any(part => part.LibraryKey == key))
        {
            return LibraryPartTaken;
        }

        var sheet = ComponentRules.Sheet(proposed.Named(name), types.Knows);
        return sheet.IsSuccess
            ? await AddAsync(sheet.Value with { Unconfirmed = true }, key, cancellationToken).ConfigureAwait(false)
            : sheet.Error;
    }

    private async Task<Result<ComponentType>> AddAsync(ComponentSheet sheet, string? libraryKey, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var part = ComponentType.Create(clock, company, new ComponentDraft(sheet, libraryKey), caller.Subject);
        return await store.TrySaveAsync(part, cancellationToken).ConfigureAwait(false) ? part : NameTaken;
    }

    /// <summary>
    /// A new sheet. With <paramref name="expectedVersion"/> (the form's <c>If-Match</c>), only the version the person
    /// edited is changed; otherwise <see cref="RecordVersions.Conflict"/> and nothing is saved (H-C1).
    /// </summary>
    public async Task<Result<ComponentType>> ChangeAsync(ComponentTypeId id, ComponentInput input, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var part = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!part.IsSuccess)
        {
            return part;
        }

        if (!RecordVersions.Matches(part.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var sheet = ComponentRules.Sheet(input, types.Knows);
        if (!sheet.IsSuccess)
        {
            return sheet.Error;
        }

        var changed = part.Value.Change(clock, sheet.Value, caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        // A save is refused for a taken name or a change saved meanwhile; either way nothing was written.
        return !changed.Value || await store.TrySaveAsync(part.Value, cancellationToken).ConfigureAwait(false) ? part : NameTaken;
    }

    public Task<Result<ComponentType>> ArchiveAsync(ComponentTypeId id, CancellationToken cancellationToken) =>
        TransitionAsync(id, part => part.Archive(clock, caller.Subject), cancellationToken);

    public Task<Result<ComponentType>> RestoreAsync(ComponentTypeId id, CancellationToken cancellationToken) =>
        TransitionAsync(id, part => part.Restore(clock, caller.Subject), cancellationToken);

    private async Task<Result<ComponentType>> TransitionAsync(ComponentTypeId id, Func<ComponentType, bool> transition, CancellationToken cancellationToken)
    {
        var part = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!part.IsSuccess || !transition(part.Value))
        {
            return part;
        }

        return await store.TrySaveAsync(part.Value, cancellationToken).ConfigureAwait(false) ? part : RecordVersions.Conflict;
    }
}
