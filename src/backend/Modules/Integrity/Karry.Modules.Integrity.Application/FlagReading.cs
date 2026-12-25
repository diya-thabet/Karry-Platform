using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Integrity.Application;

/// <summary>Integrity permissions (ADR-0036). Site-scoped: a site role reads the flags of its sites only.</summary>
public static class IntegrityPermissions
{
    /// <summary>Read the integrity flags of the caller's sites (P2.7).</summary>
    public const string FlagsRead = "integrity.flags.read";

    /// <summary>
    /// Settle a continuity gap of the caller's sites with a reason, or approve or decline another person's settlement
    /// (US-P2-FO-08, ADR-0037 §7). Settling closes a fraud signal, so it takes a second factor and a recent sign-in.
    /// </summary>
    public const string FlagsSettle = "integrity.flags.settle";

    /// <summary>
    /// Switch the company's non-security rules on or off and set their thresholds (ADR-0036 §1): it decides what gets
    /// flagged, so it is a company administrator's, with a second factor and a recent sign-in.
    /// </summary>
    public const string RulesManage = "integrity.rules.manage";

    /// <summary>Open a case about flags of the caller's sites, assign it and comment on it (ADR-0048). Resolving takes <see cref="FlagsSettle"/>.</summary>
    public const string CasesManage = "integrity.cases.manage";

    /// <summary>Read the rankings of sites, weighmasters and controllers (US-P3-INT-01 AC2): it names people, so it is company-wide only.</summary>
    public const string LeaderboardRead = "integrity.leaderboard.read";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(FlagsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Controller, Roles.SiteManager, Roles.MaintenancePlanner),
        new(FlagsSettle, ScopeKind.Site, privileged: true, Roles.TenantAdmin, Roles.Controller, Roles.SiteManager),
        new(RulesManage, ScopeKind.Tenant, privileged: true, Roles.TenantAdmin),
        new(CasesManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.Executive, Roles.Controller, Roles.SiteManager),
        new(LeaderboardRead, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Executive),
    ];
}

/// <summary>
/// A search of flags as it is asked for: <c>Status</c> open (when absent), closed or all; by site, rule or subject;
/// <c>Cursor</c> is the last flag ID of the previous page.
/// </summary>
public sealed record FlagSearch
{
    public Guid? SiteId { get; init; }

    public string? Rule { get; init; }

    public string? Status { get; init; }

    public string? SubjectType { get; init; }

    public Guid? SubjectId { get; init; }

    public Guid? Cursor { get; init; }

    public int? Limit { get; init; }
}

/// <summary>A checked search of flags; <c>Sites</c> null means every site of the company (and flags without a site).</summary>
public sealed record FlagQuery(IReadOnlySet<Guid>? Sites, Guid? SiteId, string? Rule, bool? Open, string? SubjectType, Guid? SubjectId, Guid? After, int Take);

/// <summary>Reads flags for the portal (RLS: the current company only).</summary>
public interface IFlagReader
{
    /// <summary>Flags matching the query, newest first (UUIDv7 order).</summary>
    Task<IReadOnlyList<IntegrityFlag>> SearchAsync(FlagQuery query, CancellationToken cancellationToken);
}

/// <summary>A page of flags, newest first; <c>NextCursor</c> is the last flag ID of the page when more follow.</summary>
public sealed record FlagPage(IReadOnlyList<IntegrityFlag> Items, Guid? NextCursor);

/// <summary>The portal's reading of integrity flags (ADR-0036 §2), limited to the caller's sites (ADR-0022).</summary>
public sealed class FlagReading(IFlagReader reader, ICallerAccess caller)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static readonly Error LimitInvalid = Error.Validation("integrity.limit_invalid", $"A page holds 1 to {MaxLimit} flags.");

    public static readonly Error StatusInvalid = Error.Validation("integrity.status_invalid", "The status is open, closed or all.");

    public static readonly Error RuleInvalid = Error.Validation("integrity.rule_invalid", "No such rule.");

    /// <summary>The statuses a search may ask for, and whether their flags are open (null: both).</summary>
    private static readonly Dictionary<string, bool?> Statuses = new(StringComparer.Ordinal) { ["open"] = true, ["closed"] = false, ["all"] = null };

    public async Task<Result<FlagPage>> SearchAsync(FlagSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        var take = search.Limit ?? DefaultLimit;
        var status = search.Status ?? "open";
        if (Problem(take, status, search.Rule) is { } problem)
        {
            return problem;
        }

        var scope = caller.Current.ScopeOf(IntegrityPermissions.FlagsRead);
        var query = new FlagQuery(
            scope.TenantWide ? null : scope.Sites, search.SiteId, search.Rule, Statuses[status], search.SubjectType, search.SubjectId, search.Cursor, take + 1);
        var found = await reader.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        return found.Count > take ? new FlagPage([.. found.Take(take)], found[take - 1].Id.Value) : new FlagPage(found, null);
    }

    private static Error? Problem(int take, string status, string? rule)
    {
        if (take is < 1 or > MaxLimit)
        {
            return LimitInvalid;
        }

        if (!Statuses.ContainsKey(status))
        {
            return StatusInvalid;
        }

        return rule is not null && RuleCatalog.Find(rule) is null ? RuleInvalid : null;
    }
}
