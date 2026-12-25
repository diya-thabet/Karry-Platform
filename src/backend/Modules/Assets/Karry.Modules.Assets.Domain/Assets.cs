using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Domain;

public readonly record struct AssetId(Guid Value) : IEntityId<AssetId>
{
    public static AssetId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Where an asset stands (US-P1-AST-02 AC1).</summary>
public enum AssetStatus
{
    Active = 1,
    InRepair = 2,
    Idle = 3,

    /// <summary>Sold or scrapped: kept with its history, out of the default lists and the asset-count meter.</summary>
    Disposed = 4,
}

/// <summary>What describes an asset, validated (<see cref="AssetRules.Details"/>); the code is apart because it never changes.</summary>
public sealed record AssetDetails(
    string Name, string Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn);

/// <summary>
/// One arrival of an asset at a site (bounded contexts §9.4, ADR-0026): the stay lasts until the next arrival. Rows are
/// append-only (trigger and grants).
/// </summary>
public sealed class SiteAssignment
{
    internal SiteAssignment(TenantId tenantId, Guid siteId, DateTimeOffset from)
    {
        TenantId = tenantId;
        SiteId = siteId;
        From = from;
    }

    // EF Core
    private SiteAssignment()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public DateTimeOffset From { get; private set; }
}

/// <summary>The asset as stored in the ledger.</summary>
public sealed record AssetSnapshot(
    string Code, string Name, string Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn);

[EventType("assets.asset_registered.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetRegistered(Guid AssetId, AssetSnapshot Asset, Guid SiteId, string? Actor) : DomainEvent;

[EventType("assets.asset_changed.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetChanged(Guid AssetId, AssetSnapshot Before, AssetSnapshot After, string? Actor) : DomainEvent;

[EventType("assets.asset_moved.v1")]
[AuditSubject("asset", nameof(AssetId), Site = nameof(ToSiteId))]
public sealed record AssetMoved(Guid AssetId, string Code, Guid FromSiteId, Guid ToSiteId, string? Actor) : DomainEvent;

/// <summary>A new label token: the printed label before it no longer resolves. The token itself is not in the ledger.</summary>
[EventType("assets.asset_label_reissued.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetLabelReissued(Guid AssetId, string Code, string? Actor) : DomainEvent;

/// <summary>The asset's photo changed: its SHA-256 fingerprint, or null when it was removed.</summary>
[EventType("assets.asset_photo_changed.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetPhotoChanged(Guid AssetId, string Code, string? Sha256, string? Actor) : DomainEvent;

/// <summary>The asset's fuel tank capacity in litres changed (null: it has none).</summary>
[EventType("assets.asset_fuel_tank_changed.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetFuelTankChanged(Guid AssetId, string Code, decimal? From, decimal? To, string? Actor) : DomainEvent;

[EventType("assets.asset_status_changed.v1")]
[AuditSubject("asset", nameof(AssetId))]
public sealed record AssetStatusChanged(Guid AssetId, string Code, string From, string To, string? Actor) : DomainEvent;

/// <summary>What describes an asset as it was typed (a form or an import row), before <see cref="AssetRules.Details"/> checks it.</summary>
public sealed record AssetDescription(string? Name, string? Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn);

/// <summary>An asset to register: its code, its checked details, the site it starts on, and who registers it.</summary>
public sealed record NewAsset(string Code, AssetDetails Details, Guid SiteId, string? Actor);

/// <summary>
/// A machine of the company (US-P1-AST-02): one identity for its whole life, a current site with its site history, and
/// a status. Tenant-owned (RLS). Disposed, never deleted: its operations keep pointing at it.
/// </summary>
public sealed class Asset : AggregateRoot<AssetId>, ITenantOwned
{
    private readonly List<SiteAssignment> sites = [];

    private Asset(AssetId id)
        : base(id)
    {
    }

    // EF Core
    private Asset()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Internal code, unique in the company for ever (disposed assets keep theirs), e.g. "PEL-01".</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>A code of <see cref="AssetTypes"/>.</summary>
    public string Type { get; private set; } = null!;

    public string? Make { get; private set; }

    public string? Model { get; private set; }

    /// <summary>Serial number or VIN.</summary>
    public string? SerialNumber { get; private set; }

    /// <summary>Registration plate, for machines on public roads.</summary>
    public string? Plate { get; private set; }

    public int? Year { get; private set; }

    public DateOnly? AcquiredOn { get; private set; }

    /// <summary>The site the asset is on now: the last of <see cref="Sites"/>.</summary>
    public Guid SiteId { get; private set; }

    /// <summary>Arrivals at sites, oldest first; never empty.</summary>
    public IReadOnlyList<SiteAssignment> Sites => sites;

    public AssetStatus Status { get; private set; }

    /// <summary>The current photo in object storage (<see cref="AssetPhotos.Key"/>), null when there is none.</summary>
    public AssetPhoto? Photo { get; private set; }

    /// <summary>The random token on the asset's QR label (ADR-0026): not derived from the ID, replaced on reissue.</summary>
    public string LabelToken { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public DateTimeOffset? DisposedAt { get; private set; }

    /// <summary>What the machine's own fuel tank holds, in litres; null when unknown. A refuel above it is flagged (RULE-FUEL-02).</summary>
    public decimal? FuelTankLitres { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>): changes with every save; a form sends it back as <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public static Asset Register(TimeProvider clock, TenantId tenant, NewAsset registered)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(registered.Details);
        var at = clock.GetUtcNow();
        var asset = new Asset(EntityId.New<AssetId>(clock))
        {
            TenantId = tenant,
            Code = registered.Code,
        };
        asset.Apply(registered.Details);
        asset.SiteId = registered.SiteId;
        asset.LabelToken = AssetLabels.NewToken();
        asset.sites.Add(new SiteAssignment(tenant, registered.SiteId, at));
        asset.Status = AssetStatus.Active;
        asset.CreatedAt = at;
        asset.ChangedAt = at;
        asset.Raise(new AssetRegistered(asset.Id.Value, asset.Snapshot(), registered.SiteId, registered.Actor) { OccurredAt = at });
        return asset;
    }

    /// <summary>New details; false when nothing changed (no ledger entry). A disposed asset is not changed.</summary>
    public Result<bool> Change(TimeProvider clock, AssetDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        if (Status == AssetStatus.Disposed)
        {
            return AssetRules.Disposed;
        }

        var before = Snapshot();
        Apply(details);
        if (Snapshot() == before)
        {
            return false;
        }

        ChangedAt = clock.GetUtcNow();
        Raise(new AssetChanged(Id.Value, before, Snapshot(), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Moves the asset to another site (a new arrival in its history); false when it is already there.</summary>
    public Result<bool> MoveTo(TimeProvider clock, Guid siteId, string? actor) =>
        ChangeInUse(clock, siteId == SiteId, at =>
        {
            var from = SiteId;
            SiteId = siteId;
            sites.Add(new SiteAssignment(TenantId, siteId, at));
            return new AssetMoved(Id.Value, Code, from, siteId, actor) { OccurredAt = at };
        });

    /// <summary>A new label token for a lost or damaged label; the old label stops resolving.</summary>
    public void ReissueLabel(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        LabelToken = AssetLabels.NewToken();
        ChangedAt = clock.GetUtcNow();
        Raise(new AssetLabelReissued(Id.Value, Code, actor) { OccurredAt = ChangedAt });
    }

    /// <summary>The photo becomes <paramref name="photo"/> (null removes it); false when unchanged. A disposed asset keeps its photo.</summary>
    public Result<bool> SetPhoto(TimeProvider clock, AssetPhoto? photo, string? actor) =>
        ChangeInUse(clock, photo?.Sha256 == Photo?.Sha256, at =>
        {
            Photo = photo;
            return new AssetPhotoChanged(Id.Value, Code, photo?.Sha256, actor) { OccurredAt = at };
        });

    /// <summary>The fuel tank becomes <paramref name="litres"/> (null: unknown); false when unchanged. A disposed asset keeps its tank.</summary>
    public Result<bool> SetFuelTank(TimeProvider clock, decimal? litres, string? actor) =>
        ChangeInUse(clock, litres == FuelTankLitres, at =>
        {
            var from = FuelTankLitres;
            FuelTankLitres = litres;
            return new AssetFuelTankChanged(Id.Value, Code, from, litres, actor) { OccurredAt = at };
        });

    /// <summary>New status; false when unchanged. Leaving <see cref="AssetStatus.Disposed"/> counts the asset again.</summary>
    public bool SetStatus(TimeProvider clock, AssetStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (status == Status)
        {
            return false;
        }

        var from = Status;
        Status = status;
        ChangedAt = clock.GetUtcNow();
        DisposedAt = status == AssetStatus.Disposed ? ChangedAt : null;
        Raise(new AssetStatusChanged(Id.Value, Code, AssetRules.StatusCode(from), AssetRules.StatusCode(status), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Refused on a disposed asset, false when it is already so; otherwise the change is made and its event raised.</summary>
    private Result<bool> ChangeInUse(TimeProvider clock, bool already, Func<DateTimeOffset, DomainEvent> change)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == AssetStatus.Disposed)
        {
            return AssetRules.Disposed;
        }

        if (already)
        {
            return false;
        }

        ChangedAt = clock.GetUtcNow();
        Raise(change(ChangedAt));
        return true;
    }

    private void Apply(AssetDetails details)
    {
        Name = details.Name;
        Type = details.Type;
        Make = details.Make;
        Model = details.Model;
        SerialNumber = details.SerialNumber;
        Plate = details.Plate;
        Year = details.Year;
        AcquiredOn = details.AcquiredOn;
    }

    private AssetSnapshot Snapshot() => new(Code, Name, Type, Make, Model, SerialNumber, Plate, Year, AcquiredOn);
}
