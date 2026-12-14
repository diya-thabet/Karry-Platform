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
}

/// <summary>US-P4-MNT-01: the company's catalogue of parts, each change in the company's ledger.</summary>
public sealed class ComponentCatalog(IComponentStore store, IAssetTypeBook types, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.component_not_found", "No such part in this company's catalogue.");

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

        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var part = ComponentType.Create(clock, company, sheet.Value, caller.Subject);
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
