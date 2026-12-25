using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.FieldOps.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.FieldOps.Application;

/// <summary>
/// FieldOps permissions (ADR-0022, ADR-0034 §7). Site-scoped: a site role reads the entries of its sites only. The
/// people who run or check a site's work read its shift entries; field roles see their own history on the tablet (P2.5).
/// </summary>
public static class FieldOpsPermissions
{
    /// <summary>Read the shift entries of the caller's sites, with every version (ADR-0034 §7).</summary>
    public const string EntriesRead = "fieldops.entries.read";

    /// <summary>Read the company's pre-start checklists and their versions (ADR-0035 §2).</summary>
    public const string ChecklistsRead = "fieldops.checklists.read";

    /// <summary>Publish a new version of an asset type's checklist (US-P2-FO-03).</summary>
    public const string ChecklistsManage = "fieldops.checklists.manage";

    /// <summary>Release a machine held as unsafe on the caller's sites, with a reason (ADR-0035 §5).</summary>
    public const string HoldsRelease = "fieldops.holds.release";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(EntriesRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner),
        // Company-wide: a checklist belongs to an asset type, used on every site.
        new(ChecklistsRead, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner),
        new(ChecklistsManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
        // Site-scoped: the people answerable for the site's machines decide when a held one may run again.
        new(HoldsRelease, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
    ];
}

/// <summary>
/// A search of the shift entries (ADR-0034 §7): by site, shift (date and code), machine, operator, status
/// (<c>open</c>, <c>closed</c>) and whether the current version is flagged. Newest first; <c>Cursor</c> is the last
/// entry ID of the previous page.
/// </summary>
public sealed record EntrySearch
{
    public Guid? SiteId { get; init; }

    public DateOnly? ShiftDate { get; init; }

    public string? ShiftCode { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? OperatorId { get; init; }

    public string? Status { get; init; }

    public bool? Flagged { get; init; }

    public Guid? Cursor { get; init; }

    public int? Limit { get; init; }

    /// <summary>Only these entries (root IDs, at most <see cref="EntryReading.MaxLimit"/>): the review queue's page at once (ADR-0038).</summary>
    public IReadOnlyList<Guid>? Ids { get; init; }

    /// <summary>Shift dates from this one (inclusive): a machine's or a person's history, an export of a period.</summary>
    public DateOnly? From { get; init; }

    /// <summary>Shift dates up to this one (inclusive).</summary>
    public DateOnly? To { get; init; }
}

/// <summary>A checked search for the reader, at most <c>Take</c> entries; <c>Sites</c> null means every site of the company.</summary>
public sealed record EntryQuery(IReadOnlySet<Guid>? Sites, int Take)
{
    public Guid? SiteId { get; init; }

    public DateOnly? ShiftDate { get; init; }

    public string? ShiftCode { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? OperatorId { get; init; }

    public ShiftEntryStatus? Status { get; init; }

    public bool? Flagged { get; init; }

    /// <summary>The last entry ID of the previous page.</summary>
    public Guid? After { get; init; }

    public IReadOnlyList<Guid>? Ids { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    /// <summary>Entries open at some moment of this period.</summary>
    public InstantRange? During { get; init; }
}

/// <summary>From one instant to another.</summary>
public sealed record InstantRange(DateTimeOffset From, DateTimeOffset To);

/// <summary>A page of entries (their current versions), newest first.</summary>
public sealed record EntryPage(IReadOnlyList<ShiftEntryVersion> Items, Guid? NextCursor);

/// <summary>Reads shift entries for the portal (RLS: the current company only).</summary>
public interface IShiftEntryReader
{
    /// <summary>Current versions (the highest of each entry) matching the query, newest entry first (UUIDv7 order).</summary>
    Task<IReadOnlyList<ShiftEntryVersion>> SearchAsync(EntryQuery query, CancellationToken cancellationToken);

    /// <summary>Every version of an entry, oldest first; empty when the entry is unknown.</summary>
    Task<IReadOnlyList<ShiftEntryVersion>> VersionsAsync(Guid rootId, CancellationToken cancellationToken);

    /// <summary>The entry that started last on the meter before <paramref name="before"/>, other than <paramref name="rootId"/>, or null.</summary>
    Task<Guid?> PreviousOnMeterAsync(Guid meterId, DateTimeOffset before, Guid rootId, CancellationToken cancellationToken);
}

/// <summary>An entry with every version, oldest first, and the segment before it on the same meter when the caller sees it.</summary>
public sealed record EntryDetail(IReadOnlyList<ShiftEntryVersion> Versions, ShiftEntryVersion? PreviousOnMeter);

/// <summary>The portal's reading of shift entries (ADR-0034 §7), limited to the caller's sites (ADR-0022).</summary>
public sealed class EntryReading(IShiftEntryReader reader, ICallerAccess caller, IEvidenceStore evidence, ITenantContext tenant)
{
    public static readonly Error PhotoNotFound = Error.NotFound("fieldops.photo_not_found", "This entry has no such photo.");

    public static readonly Error PhotosUnavailable = Error.BusinessRule("fieldops.photos_unavailable", "Photo storage is not configured on this server.");

    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static readonly Error NotFound = Error.NotFound("fieldops.entry_not_found", "No such shift entry on your sites.");

    public static readonly Error LimitInvalid = Error.Validation("fieldops.limit_invalid", $"A page holds 1 to {MaxLimit} entries.");

    /// <summary>The status as the API writes it.</summary>
    public static string StatusCode(ShiftEntryStatus status) => status == ShiftEntryStatus.Open ? "open" : "closed";

    private static readonly Dictionary<string, ShiftEntryStatus> StatusCodes = new(StringComparer.Ordinal)
    {
        ["open"] = ShiftEntryStatus.Open,
        ["closed"] = ShiftEntryStatus.Closed,
    };

    public static readonly Error StatusInvalid = Error.Validation("fieldops.status_invalid", "The status is open or closed.");

    public static readonly Error IdsInvalid = Error.Validation("fieldops.ids_invalid", $"Ask for at most {MaxLimit} entries by ID.");

    public static readonly Error PeriodInvalid = Error.Validation("fieldops.period_invalid", "The period ends before it starts.");

    public async Task<Result<EntryPage>> SearchAsync(EntrySearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        var take = search.Limit ?? DefaultLimit;
        if (Problem(search, take) is { } problem)
        {
            return problem;
        }

        var scope = caller.Current.ScopeOf(FieldOpsPermissions.EntriesRead);
        var found = await reader.SearchAsync(QueryFor(search, scope.TenantWide ? null : scope.Sites, take + 1), cancellationToken).ConfigureAwait(false);
        return found.Count > take ? new EntryPage([.. found.Take(take)], found[take - 1].RootId) : new EntryPage(found, null);
    }

    /// <summary>The first thing wrong with a search, in this order: the page size, the IDs, the period, the status.</summary>
    private static Error? Problem(EntrySearch search, int take)
    {
        if (take is < 1 or > MaxLimit)
        {
            return LimitInvalid;
        }

        if (search.Ids is { Count: > MaxLimit })
        {
            return IdsInvalid;
        }

        if ((search.From, search.To) is ({ } from, { } to) && to < from)
        {
            return PeriodInvalid;
        }

        return search.Status is { } code && !StatusCodes.ContainsKey(code) ? StatusInvalid : null;
    }

    /// <summary>The reader's query for a checked search, on <paramref name="sites"/> (null: every site).</summary>
    private static EntryQuery QueryFor(EntrySearch search, IReadOnlySet<Guid>? sites, int take) => new(sites, take)
    {
        SiteId = search.SiteId,
        ShiftDate = search.ShiftDate,
        ShiftCode = search.ShiftCode,
        AssetId = search.AssetId,
        OperatorId = search.OperatorId,
        Status = search.Status is { } code ? StatusCodes[code] : null,
        Flagged = search.Flagged,
        After = search.Cursor,
        Ids = search.Ids,
        From = search.From,
        To = search.To,
    };

    /// <summary>An entry with all its versions, oldest first; outside the caller's sites it does not exist for them (404).</summary>
    public async Task<Result<IReadOnlyList<ShiftEntryVersion>>> GetAsync(Guid rootId, CancellationToken cancellationToken)
    {
        var versions = await reader.VersionsAsync(rootId, cancellationToken).ConfigureAwait(false);
        return versions.Count > 0 && caller.Current.ScopeOf(FieldOpsPermissions.EntriesRead).CoversSite(versions[^1].SiteId)
            ? Result.Success(versions)
            : NotFound;
    }

    /// <summary>
    /// The entry and the segment before it on the same meter (the console shows the previous end photo beside this start,
    /// ADR-0038 §2); the previous one only when the caller sees its site (a machine moves between sites).
    /// </summary>
    public async Task<Result<EntryDetail>> DetailAsync(Guid rootId, CancellationToken cancellationToken)
    {
        var versions = await GetAsync(rootId, cancellationToken).ConfigureAwait(false);
        if (!versions.IsSuccess)
        {
            return versions.Error;
        }

        var current = versions.Value[^1];
        var previousRoot = await reader.PreviousOnMeterAsync(current.MeterId, current.StartedAt, rootId, cancellationToken).ConfigureAwait(false);
        if (previousRoot is not { } root)
        {
            return new EntryDetail(versions.Value, null);
        }

        var previous = await GetAsync(root, cancellationToken).ConfigureAwait(false);
        return new EntryDetail(versions.Value, previous.IsSuccess ? previous.Value[^1] : null);
    }

    /// <summary>
    /// A photo the entry names (its start or end photo, ADR-0038 §2), read from the evidence bucket under the key of the
    /// tablet that first sent it (a correction names no tablet); for a caller who sees the entry, never another.
    /// </summary>
    public async Task<Result<StoredObject>> PhotoAsync(Guid rootId, string sha256, CancellationToken cancellationToken)
    {
        var versions = await GetAsync(rootId, cancellationToken).ConfigureAwait(false);
        if (!versions.IsSuccess)
        {
            return versions.Error;
        }

        var reference = sha256.StartsWith("sha256:", StringComparison.Ordinal) ? sha256 : "sha256:" + sha256;
        var hex = reference["sha256:".Length..];
        if (!IsDigest(hex) || SentBy(versions.Value, reference) is not { } sentBy)
        {
            return PhotoNotFound;
        }

        if (!evidence.Available)
        {
            return PhotosUnavailable;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Photos belong to a tenant.");
        var photo = await evidence.GetAsync(EvidenceKeys.For(company.Value, sentBy.DeviceId, hex), cancellationToken).ConfigureAwait(false);
        return photo is null ? PhotoNotFound : photo;
    }

    /// <summary>64 lowercase hex digits.</summary>
    private static bool IsDigest(string hex) => hex.Length == 64 && hex.All(char.IsAsciiHexDigitLower);

    /// <summary>The first version a tablet sent that names the photo (as its start or end photo); a correction names no tablet.</summary>
    private static ShiftEntryVersion? SentBy(IReadOnlyList<ShiftEntryVersion> versions, string reference) =>
        versions.FirstOrDefault(v => v.DeviceId != Guid.Empty && (v.StartPhoto == reference || v.EndPhoto == reference));
}
