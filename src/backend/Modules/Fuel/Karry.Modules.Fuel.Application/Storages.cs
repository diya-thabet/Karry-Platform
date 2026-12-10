using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Fuel.Application;

public static class FuelPermissions
{
    /// <summary>See the fuel storages of one's sites.</summary>
    public const string StoragesRead = "fuel.storages.read";

    /// <summary>Register, change, archive and restore the fuel storages of one's sites (US-P3-FUEL-01).</summary>
    public const string StoragesManage = "fuel.storages.manage";

    /// <summary>
    /// Add a storage's calibration table (US-P3-FUEL-01 AC1). Privileged: the table decides how many litres a dip
    /// means, so a wrong one hides a loss.
    /// </summary>
    public const string CalibrationsManage = "fuel.calibrations.manage";

    /// <summary>Declare the opening stock of a storage (US-P3-FUEL-01 AC2), after a recent sign-in.</summary>
    public const string StockOpen = "fuel.stock.open";

    /// <summary>Decide on the fuel given to something that is not a machine (US-P3-FUEL-05), after a recent sign-in.</summary>
    public const string OtherUseApprove = "fuel.other-use.approve";

    /// <summary>Say what the company paid for fuel (ADR-0053 §3). Privileged: it is money, and it sets a report's value.</summary>
    public const string PricesManage = "fuel.prices.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(StoragesRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner,
            Roles.Storekeeper, Roles.FuelAttendant),
        new(StoragesManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
        new(CalibrationsManage, ScopeKind.Site, privileged: true, Roles.TenantAdmin),
        new(StockOpen, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.Storekeeper),
        new(OtherUseApprove, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
        new(PricesManage, ScopeKind.Tenant, privileged: true, Roles.TenantAdmin, Roles.Finance),
    ];
}

/// <summary>Which storages: of one site or of all the caller's, archived ones on request.</summary>
public sealed record StorageFilter
{
    public Guid? SiteId { get; init; }

    public bool IncludeArchived { get; init; }

    /// <summary>The sites the caller may see; null for every site.</summary>
    public IReadOnlySet<Guid>? VisibleSites { get; init; }
}

/// <summary>Persistence port of fuel storages (the caller's unit of work, RLS).</summary>
public interface IStorageStore
{
    Task<FuelStorage?> FindAsync(StorageId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<FuelStorage>> ListAsync(StorageFilter filter, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the code is taken or the storage changed meanwhile.</summary>
    Task<bool> TrySaveAsync(FuelStorage storage, CancellationToken cancellationToken);
}

/// <summary>Who acts, in which company, and when.</summary>
public sealed class FuelCaller(ICallerAccess access, ITenantContext tenant, TimeProvider clock)
{
    public TimeProvider Clock => clock;

    public string? Subject => access.Subject;

    public TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Fuel needs a tenant.");

    public ScopeSet ScopeOf(string permission) => access.Current.ScopeOf(permission);
}

/// <summary>
/// The company's tanks and bowsers (US-P3-FUEL-01). A caller sees and changes those of their sites; a storage on
/// another site does not exist for them.
/// </summary>
public sealed class StorageOperations(IStorageStore store, ISiteDirectory sites, FuelCaller caller)
{
    public static readonly Error NotFound = Error.NotFound("fuel.storage_not_found", "No such storage on your sites.");

    public static readonly Error CodeTaken = Error.Conflict("fuel.storage_code_taken", "Another storage of the company already has this code.");

    public static readonly Error SiteInvalid = Error.Validation("fuel.site_invalid", "Choose an active site you manage.");

    public static readonly Error SiteForbidden = Error.Forbidden("fuel.site_forbidden", "You do not manage the site this storage is on.");

    public Task<IReadOnlyList<FuelStorage>> ListAsync(Guid? siteId, bool includeArchived, CancellationToken cancellationToken)
    {
        var scope = caller.ScopeOf(FuelPermissions.StoragesRead);
        var filter = new StorageFilter { SiteId = siteId, IncludeArchived = includeArchived, VisibleSites = scope.TenantWide ? null : scope.Sites };
        return store.ListAsync(filter, cancellationToken);
    }

    public async Task<Result<FuelStorage>> GetAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return storage is not null && caller.ScopeOf(FuelPermissions.StoragesRead).CoversSite(storage.SiteId) ? storage : NotFound;
    }

    public async Task<Result<FuelStorage>> RegisterAsync(StorageInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var identity = StorageRules.Identity(input);
        if (!identity.IsSuccess)
        {
            return identity.Error;
        }

        var details = StorageRules.Details(input);
        if (!details.IsSuccess)
        {
            return details.Error;
        }

        if (!await ManagesActiveSiteAsync(identity.Value.SiteId, cancellationToken).ConfigureAwait(false))
        {
            return SiteInvalid;
        }

        var snapshot = new StorageSnapshot { Identity = identity.Value, Details = details.Value };
        var storage = FuelStorage.Register(caller.Clock, caller.Tenant, snapshot, caller.Subject);
        return await store.TrySaveAsync(storage, cancellationToken).ConfigureAwait(false) ? storage : CodeTaken;
    }

    /// <summary>New name, capacity and meter, from the version the form was filled from.</summary>
    public async Task<Result<FuelStorage>> ChangeAsync(StorageId id, StorageInput input, uint? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var storage = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage;
        }

        if (!RecordVersions.Matches(storage.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var details = StorageRules.Details(input);
        if (!details.IsSuccess)
        {
            return details.Error;
        }

        var changed = storage.Value.Change(caller.Clock, details.Value, caller.Subject);
        return await SavedAsync(storage.Value, changed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<FuelStorage>> SetStatusAsync(StorageId id, StorageStatus status, CancellationToken cancellationToken)
    {
        var storage = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage;
        }

        var changed = storage.Value.SetStatus(caller.Clock, status, caller.Subject);
        return await SavedAsync(storage.Value, changed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ManagesActiveSiteAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var site = await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false);
        return site is { Archived: false } && caller.ScopeOf(FuelPermissions.StoragesManage).CoversSite(siteId);
    }

    /// <summary>A storage the caller sees (else 404) and manages (else 403).</summary>
    private async Task<Result<FuelStorage>> ManagedAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage;
        }

        return caller.ScopeOf(FuelPermissions.StoragesManage).CoversSite(storage.Value.SiteId) ? storage : SiteForbidden;
    }

    private async Task<Result<FuelStorage>> SavedAsync(FuelStorage storage, bool changed, CancellationToken cancellationToken) =>
        !changed || await store.TrySaveAsync(storage, cancellationToken).ConfigureAwait(false) ? storage : RecordVersions.Conflict;
}
