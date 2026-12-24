using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Persistence port of the duties (the caller's unit of work, RLS).</summary>
public interface IStoreKeeperStore
{
    Task<IReadOnlyList<StoreKeeper>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken);

    void Add(StoreKeeper keeper);

    /// <summary>Saves the store, its duties and their events; false, with nothing saved, when the store changed meanwhile.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>What the duties are read from and written to.</summary>
public sealed record KeeperPorts(IStoreKeeperStore Store, IUserNames Names, IUserRoster Roster);

/// <summary>A person who can be named a keeper.</summary>
public sealed record KeeperCandidate(Guid UserId, string Name);

/// <summary>A duty with the person's name; the name is empty for someone no longer among the company's people.</summary>
public sealed record NamedKeeper(StoreKeeper Keeper, string Name);

/// <summary>US-P5-INV-01 AC2: who is responsible for a store, and when.</summary>
public sealed class KeeperRegister(WarehouseRegister stores, KeeperPorts ports, ICallerAccess caller, TimeProvider clock)
{
    public static readonly Error PersonUnknown = Error.Validation("inventory.keeper_unknown_user", "Choose a person of the company who is still active.");

    public static readonly Error NotFound = Error.NotFound("inventory.keeper_not_found", "No such duty on this store.");

    /// <summary>Every duty the store has had, the latest first.</summary>
    public async Task<Result<IReadOnlyList<NamedKeeper>>> ListAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await stores.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var keepers = await ports.Store.ListAsync(id, cancellationToken).ConfigureAwait(false);
        var names = await ports.Names.ByIdAsync([.. keepers.Select(k => k.UserId).Distinct()], cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<NamedKeeper>>(
            [.. keepers.OrderByDescending(k => k.FromDay).Select(k => new NamedKeeper(k, names.GetValueOrDefault(k.UserId, string.Empty)))]);
    }

    /// <summary>The people offered as keepers, by name: asked by those who may name one.</summary>
    public async Task<Result<IReadOnlyList<KeeperCandidate>>> CandidatesAsync(WarehouseId id, CancellationToken cancellationToken)
    {
        var store = await stores.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var people = await ports.Roster.ActiveByIdAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<KeeperCandidate>>(
            [.. people.OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase).Select(p => new KeeperCandidate(p.Key, p.Value))]);
    }

    public async Task<Result<NamedKeeper>> AssignAsync(WarehouseId id, KeeperRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await stores.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        // Someone who left keeps their past duties, and is given no new one.
        var active = await ports.Roster.ActiveByIdAsync(cancellationToken).ConfigureAwait(false);
        if (!active.TryGetValue(request.UserId, out var name))
        {
            return PersonUnknown;
        }

        var keepers = await ports.Store.ListAsync(id, cancellationToken).ConfigureAwait(false);
        var keeper = store.Value.Assign(clock, request, keepers, caller.Subject);
        if (!keeper.IsSuccess)
        {
            return keeper.Error;
        }

        ports.Store.Add(keeper.Value);
        return await ports.Store.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new NamedKeeper(keeper.Value, name) : RecordVersions.Conflict;
    }

    public async Task<Result<NamedKeeper>> EndAsync(WarehouseId id, Guid dutyId, DateOnly lastDay, CancellationToken cancellationToken)
    {
        var store = await stores.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var keepers = await ports.Store.ListAsync(id, cancellationToken).ConfigureAwait(false);
        if (keepers.FirstOrDefault(k => k.Id == dutyId) is not { } keeper)
        {
            return NotFound;
        }

        var ended = store.Value.EndDuty(clock, new DutyEnd(keeper, lastDay), keepers, caller.Subject);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }

        if (ended.Value && !await ports.Store.TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return RecordVersions.Conflict;
        }

        var names = await ports.Names.ByIdAsync([keeper.UserId], cancellationToken).ConfigureAwait(false);
        return new NamedKeeper(keeper, names.GetValueOrDefault(keeper.UserId, string.Empty));
    }
}
