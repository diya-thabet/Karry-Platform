using System.Data.Common;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using NodaTime;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>Weighbridge permissions (Phase 3 sub-phases §3.4): trucks and haulers in P3.2, ticket numbering in P3.3.</summary>
public static class WeighbridgePermissions
{
    /// <summary>See trucks and haulers (the desk searches plates).</summary>
    public const string TrucksRead = "weighbridge.trucks.read";

    /// <summary>Register and change trucks and haulers; create an unknown truck at the desk (flagged).</summary>
    public const string TrucksManage = "weighbridge.trucks.manage";

    /// <summary>
    /// Verify a truck created at the desk (closes its review flag). Not the weighmaster's: the person who met an unknown
    /// plate does not clear their own flag.
    /// </summary>
    public const string TrucksVerify = "weighbridge.trucks.verify";

    /// <summary>
    /// The company's ticket numbering (ADR-0043): the policy for a desk with no number left, the blocks of the sites, and
    /// voiding what a block has left. Privileged: the policy has legal weight, and voided numbers are never issued.
    /// </summary>
    public const string NumberingManage = "weighbridge.numbering.manage";

    /// <summary>See the scale tickets of one's sites (P3.4): weights, parties, amounts, the frozen price.</summary>
    public const string TicketsRead = "weighbridge.tickets.read";

    /// <summary>
    /// Countersign or decline a ticket's reversal (ADR-0051 §2), after a recent sign-in. Never the weighmaster who signed
    /// the reversal or the original ticket (four eyes, TC-P3-WB-021).
    /// </summary>
    public const string ReversalsCountersign = "weighbridge.reversals.countersign";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(TicketsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Commercial, Roles.Controller, Roles.SiteManager, Roles.Weighmaster),
        new(ReversalsCountersign, ScopeKind.Site, privileged: true, Roles.TenantAdmin, Roles.Controller),
        new(NumberingManage, ScopeKind.Tenant, privileged: true, Roles.TenantAdmin),
        new(TrucksRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Commercial, Roles.Controller, Roles.SiteManager, Roles.Weighmaster),
        new(TrucksManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial, Roles.Weighmaster),
        new(TrucksVerify, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial, Roles.SiteManager, Roles.Controller),
    ];
}

/// <summary>The rule an unknown truck raises (detection-rules.md).</summary>
public static class WeighbridgeRules
{
    /// <summary>A truck created at the desk for an unknown plate: open until someone verifies it (US-P3-SAL-04 AC2).</summary>
    public const string UnverifiedTruck = IntegrityRules.UnverifiedTruck;

    /// <summary>The flag subject type of a truck.</summary>
    public const string TruckSubject = "truck";

    /// <summary>The flag subject type of a scale ticket.</summary>
    public const string TicketSubject = "scale_ticket";

    /// <summary>The flag subject type of a site.</summary>
    public const string SiteSubject = "site";
}

public sealed record HaulerInput(string? Name, string? Phone, string? Status);

/// <summary>A registered tare: mass in kg, the day it was established and how (<c>weighed</c> or <c>declared</c>).</summary>
public sealed record TareInput(decimal? Kg, DateOnly? On, string? Method);

/// <summary>A truck as the portal or an import sends it; the plate is given once, at registration.</summary>
public sealed record TruckInput(string? Plate, Guid? HaulerId, TareInput? Tare, decimal? MaxPayloadKg, string? Axles);

/// <summary>A plate nobody knew, at the desk: only the plate, and the hauler when the driver says.</summary>
public sealed record UnknownTruckInput(string? Plate, Guid? HaulerId);

public interface IHaulerStore
{
    Task<Hauler?> FindAsync(HaulerId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Hauler>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false when another hauler has the same name or it changed since it was loaded.</summary>
    Task<bool> TrySaveAsync(Hauler hauler, CancellationToken cancellationToken);
}

/// <summary>A search as the desk types it: any part of a plate, a status (<c>active</c>, <c>unverified</c>, <c>archived</c>), a hauler.</summary>
public sealed record TruckSearchInput(string? Plate = null, string? Status = null, Guid? HaulerId = null);

/// <summary>Which trucks a search asks for; a part left out does not narrow it.</summary>
public sealed record TruckSearch
{
    private static readonly Dictionary<string, TruckStatus> Statuses = new(StringComparer.Ordinal)
    {
        ["active"] = TruckStatus.Active,
        ["unverified"] = TruckStatus.Unverified,
        ["archived"] = TruckStatus.Archived,
    };

    /// <summary>Letters and digits of a plate, or a part of one.</summary>
    public string? PlateKey { get; init; }

    public TruckStatus? Status { get; init; }

    public Guid? HaulerId { get; init; }

    public required int Limit { get; init; }

    /// <summary>The search as it is asked (a plate or a part of it, a status, a hauler, all optional); null when the status is unknown.</summary>
    internal static TruckSearch? From(TruckSearchInput input)
    {
        var asked = new TruckSearch
        {
            PlateKey = string.IsNullOrWhiteSpace(input.Plate) ? null : TruckRules.Key(input.Plate),
            HaulerId = input.HaulerId,
            Limit = TruckOperations.MaxResults,
        };
        if (string.IsNullOrEmpty(input.Status))
        {
            return asked;
        }

        return Statuses.TryGetValue(input.Status, out var status) ? asked with { Status = status } : null;
    }
}

public interface ITruckStore
{
    Task<Truck?> FindAsync(TruckId id, CancellationToken cancellationToken);

    /// <summary>Trucks whose plate key contains the asked one (any part of the plate), best match first.</summary>
    Task<IReadOnlyList<Truck>> SearchAsync(TruckSearch search, CancellationToken cancellationToken);

    /// <summary>
    /// Saves with its events, then runs <paramref name="alsoInTransaction"/> on the same connection and transaction (the
    /// review flag), all or nothing; false when the plate is taken or the truck changed since it was loaded.
    /// </summary>
    Task<bool> TrySaveAsync(Truck truck, Func<DbConnection, DbTransaction, Task> alsoInTransaction, CancellationToken cancellationToken);

    /// <summary>The trucks with these plate keys, archived ones included, tracked for an import's changes.</summary>
    Task<IReadOnlyList<Truck>> FindByKeysAsync(IReadOnlyCollection<string> plateKeys, CancellationToken cancellationToken);

    /// <summary>Adds a new truck to the next <see cref="TrySaveAllAsync"/>.</summary>
    void Add(Truck truck);

    /// <summary>
    /// Saves every added and changed truck with their events in one transaction (an import); false when a plate was taken
    /// or a truck changed meanwhile, and then nothing is saved. Statuses never change this way, so no review flag moves.
    /// </summary>
    Task<bool> TrySaveAllAsync(CancellationToken cancellationToken);
}

/// <summary>Haulers: the companies whose trucks cross the scale.</summary>
public sealed class HaulerOperations(IHaulerStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("weighbridge.hauler_not_found", "No such hauler in this company.");

    public static readonly Error NameTaken = Error.Conflict("weighbridge.hauler_name_taken", "Another hauler of the company already has this name.");

    public static readonly Error StatusInvalid = Error.Validation("weighbridge.hauler_status_invalid", "The status is active or archived.");

    public async Task<IReadOnlyList<Hauler>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false)).OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase)];

    public async Task<Result<Hauler>> GetAsync(HaulerId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } hauler ? hauler : NotFound;

    public async Task<Result<Hauler>> CreateAsync(HaulerInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var fields = Fields(input);
        if (!fields.IsSuccess)
        {
            return fields.Error;
        }

        var hauler = Hauler.Create(clock, Tenant, fields.Value, caller.Subject);
        return await store.TrySaveAsync(hauler, cancellationToken).ConfigureAwait(false) ? hauler : NameTaken;
    }

    /// <summary>The name and phone checked; the name's error comes first.</summary>
    private static Result<HaulerContact> Fields(HaulerInput input)
    {
        var name = TruckRules.HaulerName(input.Name);
        var phone = TruckRules.Phone(input.Phone);
        if (!name.IsSuccess)
        {
            return name.Error;
        }

        return phone.IsSuccess ? new HaulerContact(name.Value, phone.Value) : phone.Error;
    }

    /// <summary>Active (when none is given) or archived; null for anything else.</summary>
    private static RecordStatus? StatusOf(string? status) => (status ?? "active") switch
    {
        "active" => RecordStatus.Active,
        "archived" => RecordStatus.Archived,
        _ => null,
    };

    public async Task<Result<Hauler>> ChangeAsync(HaulerId id, HaulerInput input, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var hauler = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!hauler.IsSuccess)
        {
            return hauler;
        }

        if (!RecordVersions.Matches(hauler.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var fields = Fields(input);
        if (!fields.IsSuccess)
        {
            return fields.Error;
        }

        if (StatusOf(input.Status) is not { } status)
        {
            return StatusInvalid;
        }

        var changed = hauler.Value.Change(clock, fields.Value, status, caller.Subject);
        return changed && !await store.TrySaveAsync(hauler.Value, cancellationToken).ConfigureAwait(false) ? NameTaken : hauler;
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Weighbridge needs a tenant.");
}

/// <summary>US-P3-SAL-04: the trucks that cross the scale, found by plate; unknown plates created at the desk are flagged.</summary>
public sealed class TruckOperations(
    ITruckStore store, IHaulerStore haulers, IIntegrityFlags integrity, ITenantDirectory tenants, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public const int MaxResults = 50;

    public static readonly Error NotFound = Error.NotFound("weighbridge.truck_not_found", "No such truck in this company.");

    public static readonly Error PlateTaken = Error.Conflict(
        "weighbridge.truck_plate_taken", "The company already has a truck with this plate (written with other spaces, dashes or case, perhaps).");

    public static readonly Error HaulerUnknown = Error.Validation("weighbridge.truck_hauler_unknown", "The hauler is not an active hauler of this company.");

    public static readonly Error StatusInvalid = Error.Validation("weighbridge.truck_status_invalid", "The status is active, unverified or archived.");

    /// <summary>Trucks by any part of the plate (spaces, dashes and case ignored), at most <see cref="MaxResults"/>.</summary>
    public async Task<Result<IReadOnlyList<Truck>>> SearchAsync(TruckSearchInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return TruckSearch.From(input) is { } search
            ? Result.Success(await store.SearchAsync(search, cancellationToken).ConfigureAwait(false))
            : StatusInvalid;
    }

    public async Task<Result<Truck>> GetAsync(TruckId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } truck ? truck : NotFound;

    /// <summary>A truck registered with its details (portal): active.</summary>
    public async Task<Result<Truck>> RegisterAsync(TruckInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AddAsync(input.Plate, async plate =>
        {
            var details = await DetailsAsync(input, cancellationToken).ConfigureAwait(false);
            return details.IsSuccess ? Truck.Register(clock, Tenant, new NewTruck(plate, details.Value), caller.Subject) : details.Error;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A plate nobody knew, at the desk (US-P3-SAL-04 AC2, TC-P3-WB-017): unverified, with a review flag in the same transaction.</summary>
    public async Task<Result<Truck>> CreateUnknownAsync(UnknownTruckInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AddAsync(input.Plate, async plate => await UsableHaulerAsync(input.HaulerId, null, cancellationToken).ConfigureAwait(false)
            ? Truck.CreateUnknown(clock, Tenant, new SeenTruck(plate, input.HaulerId), caller.Subject)
            : HaulerUnknown, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new truck: its plate checked first, then the truck <paramref name="create"/> makes, saved unless the plate is taken.</summary>
    private async Task<Result<Truck>> AddAsync(string? plateText, Func<string, Task<Result<Truck>>> create, CancellationToken cancellationToken)
    {
        var plate = TruckRules.Plate(plateText);
        if (!plate.IsSuccess)
        {
            return plate.Error;
        }

        var truck = await create(plate.Value).ConfigureAwait(false);
        if (!truck.IsSuccess)
        {
            return truck;
        }

        return await SaveAsync(truck.Value, cancellationToken).ConfigureAwait(false) ? truck : PlateTaken;
    }

    /// <summary>No hauler, the truck's current one (<paramref name="kept"/>, archived or not), or an active hauler of the company.</summary>
    private async Task<bool> UsableHaulerAsync(Guid? haulerId, Guid? kept, CancellationToken cancellationToken)
    {
        if (haulerId is not { } id || id == kept)
        {
            return true;
        }

        return await haulers.FindAsync(new HaulerId(id), cancellationToken).ConfigureAwait(false) is { Status: RecordStatus.Active };
    }

    public async Task<Result<Truck>> ChangeAsync(TruckId id, TruckInput input, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var truck = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!truck.IsSuccess)
        {
            return truck;
        }

        if (!RecordVersions.Matches(truck.Value.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var details = await DetailsAsync(input, cancellationToken, truck.Value.HaulerId).ConfigureAwait(false);
        if (!details.IsSuccess)
        {
            return details.Error;
        }

        return truck.Value.Change(clock, details.Value, caller.Subject) && !await SaveAsync(truck.Value, cancellationToken).ConfigureAwait(false)
            ? RecordVersions.Conflict
            : truck;
    }

    public Task<Result<Truck>> VerifyAsync(TruckId id, CancellationToken cancellationToken) => TransitionAsync(id, t => t.Verify(clock, caller.Subject), cancellationToken);

    public Task<Result<Truck>> ArchiveAsync(TruckId id, CancellationToken cancellationToken) => TransitionAsync(id, t => t.Archive(clock, caller.Subject), cancellationToken);

    public Task<Result<Truck>> RestoreAsync(TruckId id, CancellationToken cancellationToken) => TransitionAsync(id, t => t.Restore(clock, caller.Subject), cancellationToken);

    private async Task<Result<Truck>> TransitionAsync(TruckId id, Func<Truck, bool> transition, CancellationToken cancellationToken)
    {
        var truck = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!truck.IsSuccess || !transition(truck.Value))
        {
            return truck;
        }

        return await SaveAsync(truck.Value, cancellationToken).ConfigureAwait(false) ? truck : RecordVersions.Conflict;
    }

    /// <summary>
    /// Saves the truck and, in the same transaction, the review flag as its status says: open while unverified, closed
    /// (re-evaluated) once verified or archived. The flag API opens or closes only what changed.
    /// </summary>
    private Task<bool> SaveAsync(Truck truck, CancellationToken cancellationToken) =>
        store.TrySaveAsync(truck, async (connection, transaction) =>
        {
            IReadOnlyList<Finding> findings = truck.Status == TruckStatus.Unverified
                ? [new Finding("unverified", [], [], new Dictionary<string, string>(StringComparer.Ordinal) { ["plate"] = truck.Plate })]
                : [];
            await integrity.SyncAsync(
                connection, transaction,
                new RuleFindings(new FlagSubject(WeighbridgeRules.TruckSubject, truck.Id.Value), WeighbridgeRules.UnverifiedTruck, null, findings), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Checked details; <paramref name="keptHauler"/> (the truck's current hauler) is not checked again, archived or not.</summary>
    private async Task<Result<TruckDetails>> DetailsAsync(TruckInput input, CancellationToken cancellationToken, Guid? keptHauler = null)
    {
        if (!await UsableHaulerAsync(input.HaulerId, keptHauler, cancellationToken).ConfigureAwait(false))
        {
            return HaulerUnknown;
        }

        var tare = TruckRules.Tare(input.Tare?.Kg, input.Tare?.On, input.Tare?.Method, await TodayAsync(cancellationToken).ConfigureAwait(false));
        var payload = TruckRules.Payload(input.MaxPayloadKg);
        var axles = TruckRules.Axles(input.Axles);
        if (!tare.IsSuccess)
        {
            return tare.Error;
        }

        if (!payload.IsSuccess)
        {
            return payload.Error;
        }

        return axles.IsSuccess ? new TruckDetails(input.HaulerId, tare.Value, payload.Value, axles.Value) : axles.Error;
    }

    private Task<DateOnly> TodayAsync(CancellationToken cancellationToken) => CompanyDay.TodayAsync(tenants, Tenant, clock, cancellationToken);

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Weighbridge needs a tenant.");
}

/// <summary>Today on the company's clock, in its time zone: a tare is not established in the future.</summary>
internal static class CompanyDay
{
    public static Task<DateOnly> TodayAsync(ITenantDirectory tenants, TenantId tenant, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return DayOfAsync(tenants, tenant, clock.GetUtcNow(), cancellationToken);
    }

    /// <summary>The day <paramref name="instant"/> falls on in the company's time zone (a ticket's density version, ADR-0044).</summary>
    public static async Task<DateOnly> DayOfAsync(ITenantDirectory tenants, TenantId tenant, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        var zone = (await tenants.FindAsync(tenant, cancellationToken).ConfigureAwait(false))?.TimeZone ?? "UTC";
        var date = Instant.FromDateTimeOffset(instant).InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone) ?? DateTimeZone.Utc).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }
}
