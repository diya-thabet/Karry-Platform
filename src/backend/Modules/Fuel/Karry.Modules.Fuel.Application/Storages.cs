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

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(StoragesRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner,
            Roles.Storekeeper, Roles.FuelAttendant),
        new(StoragesManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
    ];
}

/// <summary>A storage as the API receives it; site, code, kind and product are read when it is registered only.</summary>
public sealed record StorageInput
{
    public Guid? SiteId { get; init; }

    public string? Code { get; init; }

    public string? Kind { get; init; }

    public string? Product { get; init; }

    public string? Name { get; init; }

    public decimal? CapacityLitres { get; init; }

    public string? MeterSerial { get; init; }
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
        var identity = IdentityOf(input);
        if (!identity.IsSuccess)
        {
            return identity.Error;
        }

        var details = DetailsOf(input);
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

        var details = DetailsOf(input);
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

    private static Result<StorageIdentity> IdentityOf(StorageInput input)
    {
        var code = StorageRules.Code(input.Code);
        if (!code.IsSuccess)
        {
            return code.Error;
        }

        var kind = StorageRules.Kind(input.Kind);
        if (!kind.IsSuccess)
        {
            return kind.Error;
        }

        var product = StorageRules.Product(input.Product);
        return product.IsSuccess
            ? new StorageIdentity { SiteId = input.SiteId ?? Guid.Empty, Code = code.Value, Kind = kind.Value, Product = product.Value }
            : product.Error;
    }

    private static Result<StorageDetails> DetailsOf(StorageInput input) => StorageRules.Details(input.Name, input.CapacityLitres, input.MeterSerial);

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
