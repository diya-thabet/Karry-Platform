using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Labels;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Logging;
using NodaTime;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Assets.Application;

/// <summary>
/// Assets permissions (ADR-0022, ADR-0026). Every role sees the machines of its sites; the people who run a site or plan
/// its maintenance register them. Site-scoped: a site role reaches only the assets on its sites.
/// </summary>
public static class AssetsPermissions
{
    /// <summary>See the assets (a site role: those on its sites), the type catalogue, and resolve labels.</summary>
    public const string RegistryRead = "assets.registry.read";

    /// <summary>Register, change, move and set the status of assets on the caller's sites (US-P1-AST-02).</summary>
    public const string RegistryManage = "assets.registry.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(RegistryRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Commercial,
            Roles.Storekeeper, Roles.Weighmaster, Roles.FuelAttendant, Roles.Mechanic, Roles.Operator),
        new(RegistryManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
    ];
}

/// <summary>
/// A new asset on a site; it starts <c>active</c>. <c>Meters</c> null gives it its type's default meters from 0, installed
/// on the acquisition date (else today); an empty list gives it none.
/// </summary>
public sealed record AssetInput(
    string? Code, string? Name, string? Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn,
    Guid? SiteId, IReadOnlyList<MeterInput>? Meters = null);

/// <summary>New details of an asset (the code never changes; the site and status have their own operations).</summary>
public sealed record AssetChangeInput(
    string? Name, string? Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn);

/// <summary>
/// A search of the register (US-P1-AST-02 AC4): <c>Q</c> matches a fragment of the code, name, make, model, serial or
/// plate; filters by site, type and status (disposed assets only when that status is asked). Ordered by code; the next
/// page starts after <c>Cursor</c> (the last code of the previous one).
/// </summary>
public sealed record AssetSearch(string? Q, Guid? SiteId, string? Type, string? Status, string? Cursor, int? Limit);

/// <summary>A search as the store runs it, at most <c>Take</c> assets: <c>Sites</c> null means every site of the company.</summary>
public sealed record AssetQuery(IReadOnlyCollection<Guid>? Sites, int Take)
{
    /// <summary>A lowercase fragment of the code, name, make, model, serial or plate.</summary>
    public string? Text { get; init; }

    public Guid? SiteId { get; init; }

    public string? Type { get; init; }

    public AssetStatus? Status { get; init; }

    /// <summary>The last code of the previous page.</summary>
    public string? After { get; init; }
}

public sealed record AssetPage(IReadOnlyList<Asset> Items, string? NextCursor);

/// <summary>Labels to print in this order on A4 sheets; <c>Skip</c> leaves the first labels of a partly used sheet empty.</summary>
public sealed record LabelSheetInput(IReadOnlyList<Guid>? AssetIds, int? Skip);

/// <summary>Draws the A4 label sheets (ADR-0026: 3 × 8 labels of 70 × 37 mm) as a PDF.</summary>
public interface ILabelSheet
{
    public const int PerPage = QrLabelSheet.PerPage;

    byte[] Render(IReadOnlyList<Asset> assets, int skip);
}

/// <summary>Persistence port of assets (the caller's unit of work, RLS).</summary>
public interface IAssetStore
{
    Task<Asset?> FindAsync(AssetId id, CancellationToken cancellationToken);

    Task<Asset?> FindByLabelAsync(string token, CancellationToken cancellationToken);

    /// <summary>Up to <c>Take</c> assets matching the query, ordered by code.</summary>
    Task<IReadOnlyList<Asset>> SearchAsync(AssetQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Saves with its events; false, with nothing saved, when the code is already used in the company (unique index) or
    /// the asset changed since it was loaded (its <see cref="Asset.Version"/>).
    /// </summary>
    Task<bool> TrySaveAsync(Asset asset, CancellationToken cancellationToken);

    /// <summary>The assets with these codes (tracked, for an import), disposed ones included.</summary>
    Task<IReadOnlyList<Asset>> FindByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>Tracks a new asset, saved with the next save of the unit of work.</summary>
    void Add(Asset asset);

    /// <summary>
    /// Saves everything tracked in one transaction (an import); false, with nothing saved, when a code was taken or a
    /// meter changed meanwhile.
    /// </summary>
    Task<bool> TrySaveAllAsync(CancellationToken cancellationToken);
}

/// <summary>
/// US-P1-AST-02: the company's machines, each change in the company's ledger. Registering an asset, or bringing a
/// disposed one back, follows the asset limit (soft limit). A site role reads and manages only the assets on its sites.
/// </summary>
public sealed class AssetOperations(
    IAssetStore store, IMeterStore meters, ISiteDirectory sites, ILimitGuard limits, ICallerAccess caller, AssetCompany company)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static readonly Error NotFound = Error.NotFound("assets.asset_not_found", "No such asset on your sites.");

    public static readonly Error CodeTaken = Error.Conflict("assets.asset_code_taken", "Another asset of the company already has this code.");

    public static readonly Error SiteInvalid = Error.Validation("assets.site_invalid", "Choose an active site you manage.");

    public static readonly Error SiteForbidden = Error.Forbidden("assets.site_forbidden", "You do not manage the site this asset is on.");

    public static readonly Error LimitInvalid = Error.Validation("assets.limit_invalid", $"A page holds 1 to {MaxLimit} assets.");

    public async Task<Result<AssetPage>> SearchAsync(AssetSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        var take = search.Limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            return LimitInvalid;
        }

        if (UnknownType(search.Type))
        {
            return AssetRules.TypeInvalid;
        }

        var status = StatusOf(search.Status);
        if (!status.IsSuccess)
        {
            return status.Error;
        }

        var found = await store.SearchAsync(QueryOf(search, status.Value, take), cancellationToken).ConfigureAwait(false);
        return found.Count > take ? new AssetPage([.. found.Take(take)], found[take - 1].Code) : new AssetPage(found, null);
    }

    private static bool UnknownType(string? type) => type is not null && AssetTypes.Find(type) is null;

    /// <summary>Any status when none is asked; otherwise the one named.</summary>
    private static Result<AssetStatus?> StatusOf(string? status) =>
        status is null ? Result.Success<AssetStatus?>(null) : AssetRules.Status(status).Map(s => (AssetStatus?)s);

    /// <summary>The checked search within the caller's sites, one asset more than the page to know whether more follow.</summary>
    private AssetQuery QueryOf(AssetSearch search, AssetStatus? status, int take)
    {
        var scope = caller.Current.ScopeOf(AssetsPermissions.RegistryRead);
        return new AssetQuery(scope.TenantWide ? null : scope.Sites, take + 1)
        {
            Text = SearchText(search.Q),
            SiteId = search.SiteId,
            Type = search.Type,
            Status = status,
            After = search.Cursor,
        };
    }

    /// <summary>The words searched for, trimmed and lower case; none when blank.</summary>
    private static string? SearchText(string? q)
    {
        var text = q?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.ToLowerInvariant();
    }

    /// <summary>An asset the caller may see; outside their sites it does not exist for them (404).</summary>
    public async Task<Result<Asset>> GetAsync(AssetId id, CancellationToken cancellationToken)
    {
        var asset = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return asset is not null && Sees(asset) ? asset : NotFound;
    }

    /// <summary>Whether the caller sees the asset: it is on one of their sites (row-level security keeps it in the company).</summary>
    public bool Sees(Asset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return caller.Current.ScopeOf(AssetsPermissions.RegistryRead).CoversSite(asset.SiteId);
    }

    public async Task<Result<Asset>> RegisterAsync(AssetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var code = AssetRules.Code(input.Code);
        if (!code.IsSuccess)
        {
            return code.Error;
        }

        var today = await TodayAsync(cancellationToken).ConfigureAwait(false);
        var details = AssetRules.Details(new AssetDescription(input.Name, input.Type, input.Make, input.Model, input.SerialNumber, input.Plate, input.Year, input.AcquiredOn), today);
        if (!details.IsSuccess)
        {
            return details.Error;
        }

        if (await PlacementAsync(input.SiteId, cancellationToken).ConfigureAwait(false) is not { } siteId)
        {
            return SiteInvalid;
        }

        var newMeters = NewMeters(input.Meters, details.Value, today);
        if (!newMeters.IsSuccess)
        {
            return newMeters.Error;
        }

        if (await limits.CheckCreateAsync(Metrics.Assets, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var asset = Asset.Register(company.Clock, company.Tenant, new NewAsset(code.Value, details.Value, siteId, caller.Subject));
        AddMeters(asset, newMeters.Value);
        return await store.TrySaveAsync(asset, cancellationToken).ConfigureAwait(false) ? asset : CodeTaken;
    }

    /// <summary>The site a new asset goes on: one given, active and managed by the caller; null otherwise.</summary>
    private async Task<Guid?> PlacementAsync(Guid? siteId, CancellationToken cancellationToken)
    {
        if (siteId is not { } site)
        {
            return null;
        }

        return await ManagedActiveSiteAsync(site, cancellationToken).ConfigureAwait(false) ? site : null;
    }

    private void AddMeters(Asset asset, List<(MeterKind Kind, decimal Initial, DateOnly On)> newMeters)
    {
        foreach (var (kind, initial, on) in newMeters)
        {
            meters.Add(Meter.Add(company.Clock, company.Tenant, new NewMeter(asset.Id, kind, initial, on, caller.Subject)));
        }
    }

    /// <summary>
    /// The new asset's meters, checked: those given, else its type's defaults from 0, installed on the acquisition date
    /// (else today). The first invalid one is the error.
    /// </summary>
    private static Result<List<(MeterKind Kind, decimal Initial, DateOnly On)>> NewMeters(IReadOnlyList<MeterInput>? given, AssetDetails details, DateOnly today)
    {
        var inputs = given
            ?? [.. AssetTypes.Find(details.Type)!.DefaultMeters.Select(k => new MeterInput(AssetRules.MeterKindCode(k), 0m, details.AcquiredOn ?? today))];
        var checkedMeters = inputs.Select(m => MeterOperations.Validate(m, today)).ToList();
        return checkedMeters.FirstOrDefault(m => !m.IsSuccess) is { Error: { } error }
            ? error
            : checkedMeters.Select(m => m.Value).ToList();
    }

    /// <summary>
    /// New details. With <paramref name="expectedVersion"/> (the form's <c>If-Match</c>), only the version the person
    /// edited is changed; otherwise <see cref="RecordVersions.Conflict"/> and nothing is saved (H-C1).
    /// </summary>
    public async Task<Result<Asset>> ChangeAsync(AssetId id, AssetChangeInput input, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var asset = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        if (!RecordVersions.Matches(asset.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var details = AssetRules.Details(new AssetDescription(input.Name, input.Type, input.Make, input.Model, input.SerialNumber, input.Plate, input.Year, input.AcquiredOn), await TodayAsync(cancellationToken).ConfigureAwait(false));
        if (!details.IsSuccess)
        {
            return details.Error;
        }

        return await SaveAsync(asset.Value, asset.Value.Change(company.Clock, details.Value, caller.Subject), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves an asset to another active site; the caller manages both.</summary>
    public async Task<Result<Asset>> MoveAsync(AssetId id, Guid? siteId, CancellationToken cancellationToken)
    {
        var asset = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        if (siteId is not { } to || !await MayMoveToAsync(asset.Value, to, cancellationToken).ConfigureAwait(false))
        {
            return SiteInvalid;
        }

        return await SaveAsync(asset.Value, asset.Value.MoveTo(company.Clock, to, caller.Subject), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<Asset>> SetStatusAsync(AssetId id, string? status, CancellationToken cancellationToken)
    {
        var asset = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        var parsed = AssetRules.Status(status);
        if (!parsed.IsSuccess)
        {
            return parsed.Error;
        }

        // Bringing a disposed asset back counts against the asset limit like registering one.
        var restoring = (asset.Value.Status, parsed.Value) is (AssetStatus.Disposed, not AssetStatus.Disposed);
        if (restoring && await limits.CheckCreateAsync(Metrics.Assets, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        return await SaveAsync(asset.Value, asset.Value.SetStatus(company.Clock, parsed.Value, caller.Subject), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The machine's fuel tank capacity in litres (null clears it), for the refuel's check (P3.9).</summary>
    public async Task<Result<Asset>> SetFuelTankAsync(AssetId id, decimal? litres, CancellationToken cancellationToken)
    {
        var asset = await ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        var tank = AssetRules.FuelTank(litres);
        return tank.IsSuccess
            ? await SaveAsync(asset.Value, asset.Value.SetFuelTank(company.Clock, tank.Value, caller.Subject), cancellationToken).ConfigureAwait(false)
            : tank.Error;
    }

    /// <summary>Today on the company's clock (its settings' time zone).</summary>
    public Task<DateOnly> TodayAsync(CancellationToken cancellationToken) => company.TodayAsync(cancellationToken);

    /// <summary>An asset the caller may change: 404 when they cannot see it, 403 when they see it but do not manage its site.</summary>
    public async Task<Result<Asset>> ManagedAsync(AssetId id, CancellationToken cancellationToken)
    {
        var asset = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        return caller.Current.ScopeOf(AssetsPermissions.RegistryManage).CoversSite(asset.Value.SiteId) ? asset : SiteForbidden;
    }

    /// <summary>Staying on its site is always allowed; another site must be an active one the caller manages.</summary>
    private async Task<bool> MayMoveToAsync(Asset asset, Guid to, CancellationToken cancellationToken) =>
        to == asset.SiteId || await ManagedActiveSiteAsync(to, cancellationToken).ConfigureAwait(false);

    private async Task<bool> ManagedActiveSiteAsync(Guid siteId, CancellationToken cancellationToken) =>
        caller.Current.ScopeOf(AssetsPermissions.RegistryManage).CoversSite(siteId)
        && await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false) is { Archived: false };

    private async Task<Result<Asset>> SaveAsync(Asset asset, Result<bool> changed, CancellationToken cancellationToken)
    {
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        // The code never changes here: only a change saved meanwhile refuses the save.
        return !changed.Value || await store.TrySaveAsync(asset, cancellationToken).ConfigureAwait(false) ? asset : RecordVersions.Conflict;
    }
}

/// <summary>The current company of the asset operations: its ID, the clock, and today on its clock.</summary>
public sealed class AssetCompany(ITenantDirectory tenants, ITenantContext tenant, TimeProvider clock)
{
    public TimeProvider Clock => clock;

    public TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Assets need a tenant.");

    /// <summary>Today on the company's clock (its settings' time zone).</summary>
    public async Task<DateOnly> TodayAsync(CancellationToken cancellationToken)
    {
        var zone = (await tenants.FindAsync(Tenant, cancellationToken).ConfigureAwait(false))?.TimeZone ?? "UTC";
        var date = Instant.FromDateTimeOffset(clock.GetUtcNow()).InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone) ?? DateTimeZone.Utc).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }
}

/// <summary>Asset labels (US-P1-AST-02 AC2, ADR-0026): resolving a scanned label, reissuing one, printing sheets.</summary>
public sealed class AssetLabelOperations(AssetOperations assets, IAssetStore store, ILabelSheet labels, AssetCompany company, ICallerAccess caller)
{
    public static readonly Error LabelUnknown = Error.NotFound("assets.label_unknown", "This label belongs to no asset on your sites.");

    public static readonly Error SheetInvalid = Error.Validation(
        "assets.label_sheet_invalid", $"Print 1 to {MaxLabels} assets, skipping 0 to {ILabelSheet.PerPage - 1} labels of the first sheet.");

    /// <summary>Ten sheets per print.</summary>
    public const int MaxLabels = QrLabelSheet.MaxLabels;

    /// <summary>
    /// The asset a scanned label points at (US-P1-AST-02 AC2, TC-P1-AST-001): only inside the caller's company (RLS) and
    /// sites; any other label, including a reissued one, is unknown.
    /// </summary>
    public async Task<Result<Asset>> ResolveLabelAsync(string? label, CancellationToken cancellationToken)
    {
        var asset = AssetLabels.Token(label) is { } token ? await store.FindByLabelAsync(token, cancellationToken).ConfigureAwait(false) : null;
        return asset is not null && assets.Sees(asset) ? asset : LabelUnknown;
    }

    /// <summary>A new label for an asset (the old one stops resolving); a disposed asset keeps its label.</summary>
    public async Task<Result<Asset>> ReissueLabelAsync(AssetId id, CancellationToken cancellationToken)
    {
        var asset = await assets.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        if (asset.Value.Status == AssetStatus.Disposed)
        {
            return AssetRules.Disposed;
        }

        asset.Value.ReissueLabel(company.Clock, caller.Subject);
        return await store.TrySaveAsync(asset.Value, cancellationToken).ConfigureAwait(false) ? asset : RecordVersions.Conflict;
    }

    /// <summary>The PDF of the labels of assets the caller manages, in the order given.</summary>
    public async Task<Result<byte[]>> LabelSheetAsync(LabelSheetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var skip = input.Skip ?? 0;
        if (input.AssetIds is not { } ids || !QrLabelSheet.Fits(ids.Count, skip))
        {
            return SheetInvalid;
        }

        var managed = new List<Asset>();
        foreach (var id in ids)
        {
            var asset = await assets.ManagedAsync(new AssetId(id), cancellationToken).ConfigureAwait(false);
            if (!asset.IsSuccess)
            {
                return asset.Error;
            }

            managed.Add(asset.Value);
        }

        return labels.Render(managed, skip);
    }
}

/// <summary>An asset's photo (ADR-0026): replaced, removed and read through the object store.</summary>
public sealed partial class AssetPhotoOperations(
    AssetOperations assets, IAssetStore store, IObjectStore files, AssetCompany company, ICallerAccess caller, ILogger<AssetPhotoOperations> logger)
{
    /// <summary>
    /// Replaces the asset's photo: the new object is stored first, then the asset (ledgered); the old object is removed
    /// last, so a failure never leaves the asset pointing at nothing. When someone else changed the asset meanwhile the save
    /// is refused (H-C1) and the new object, which nothing points to, is removed again.
    /// </summary>
    public async Task<Result<Asset>> SetPhotoAsync(AssetId id, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var asset = await assets.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset;
        }

        if (!files.Available)
        {
            return AssetPhotos.Unavailable;
        }

        var photo = AssetPhotos.Create(content.Span);
        if (!photo.IsSuccess)
        {
            return photo.Error;
        }

        var old = asset.Value.Photo;
        var changed = asset.Value.SetPhoto(company.Clock, photo.Value, caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return changed.Value
            ? await StoredAsync(asset.Value, new PhotoUpload(photo.Value, content, old), cancellationToken).ConfigureAwait(false)
            : asset;
    }

    /// <summary>The new photo, its bytes, and the photo it replaces.</summary>
    private sealed record PhotoUpload(AssetPhoto Photo, ReadOnlyMemory<byte> Content, AssetPhoto? Replaced);

    /// <summary>The new object first, then the asset; the replaced object last, or the new one discarded when the save is refused.</summary>
    private async Task<Result<Asset>> StoredAsync(Asset asset, PhotoUpload upload, CancellationToken cancellationToken)
    {
        var key = PhotoKey(asset, upload.Photo);
        await files.PutAsync(key, upload.Content.ToArray(), upload.Photo.ContentType, cancellationToken).ConfigureAwait(false);
        if (!await store.TrySaveAsync(asset, cancellationToken).ConfigureAwait(false))
        {
            await DiscardUnsavedPhotoAsync(asset, key, cancellationToken).ConfigureAwait(false);
            return RecordVersions.Conflict;
        }

        if (upload.Replaced is { } old)
        {
            await RemoveReplacedAsync(PhotoKey(asset, old), cancellationToken).ConfigureAwait(false);
        }

        return asset;
    }

    public async Task<Result<Asset>> RemovePhotoAsync(AssetId id, CancellationToken cancellationToken)
    {
        var asset = await assets.ManagedAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess || asset.Value.Photo is not { } old)
        {
            return asset;
        }

        if (!files.Available)
        {
            return AssetPhotos.Unavailable;
        }

        var removed = asset.Value.SetPhoto(company.Clock, null, caller.Subject);
        if (!removed.IsSuccess)
        {
            return removed.Error;
        }

        if (!await store.TrySaveAsync(asset.Value, cancellationToken).ConfigureAwait(false))
        {
            return RecordVersions.Conflict; // the asset still points at the old object: it stays
        }

        await RemoveReplacedAsync(PhotoKey(asset.Value, old), cancellationToken).ConfigureAwait(false);
        return asset;
    }

    /// <summary>The photo of an asset the caller may see.</summary>
    public async Task<Result<(AssetPhoto Photo, byte[] Content)>> PhotoAsync(AssetId id, CancellationToken cancellationToken)
    {
        var asset = await assets.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset.Error;
        }

        if (asset.Value.Photo is not { } photo || !files.Available)
        {
            return AssetPhotos.NotFound;
        }

        var stored = await files.GetAsync(PhotoKey(asset.Value, photo), cancellationToken).ConfigureAwait(false);
        return stored is null ? AssetPhotos.NotFound : (photo, stored.Content);
    }

    /// <summary>
    /// Removes a stored photo whose asset was not saved, unless the other change saved the same picture: it has the same
    /// key, and then it is theirs now and stays.
    /// </summary>
    private async Task DiscardUnsavedPhotoAsync(Asset asset, string key, CancellationToken cancellationToken)
    {
        var current = (await store.FindAsync(asset.Id, cancellationToken).ConfigureAwait(false))?.Photo;
        if (current is null || PhotoKey(asset, current) != key)
        {
            await RemoveReplacedAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The change is saved and ledgered by now: a storage outage at this point must not turn it into an error the caller
    /// would retry (hardening plan H-R4). The orphaned object is logged; nothing points to it, so nobody can read it.
    /// </summary>
    private async Task RemoveReplacedAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await files.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectStoreUnavailableException ex)
        {
            LogOrphanedPhoto(logger, key, ex);
        }
    }

    /// <summary>The object key of a photo, under the asset's company.</summary>
    private static string PhotoKey(Asset asset, AssetPhoto photo) => ObjectKeys.ForTenant(asset.TenantId.Value, "assets", AssetPhotos.Key(asset.Id, photo));

    [LoggerMessage(EventId = 7301, Level = LogLevel.Warning, Message = "Replaced photo {Key} could not be removed (storage unavailable); the object is orphaned")]
    private static partial void LogOrphanedPhoto(ILogger logger, string key, Exception exception);
}
