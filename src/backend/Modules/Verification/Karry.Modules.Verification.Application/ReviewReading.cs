using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Verification.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Verification.Application;

/// <summary>Verification permissions (ADR-0037). Site-scoped: a controller sees and decides on the items of their sites.</summary>
public static class VerificationPermissions
{
    /// <summary>Read the review items of the caller's sites (the queue; deciding on them comes with P2.8 slice 2).</summary>
    public const string ItemsRead = "verification.items.read";

    /// <summary>Approve or reject the entries of the caller's sites (US-P2-VER-02, 03), never their own (ADR-0037 §4).</summary>
    public const string ItemsReview = "verification.items.review";

    /// <summary>
    /// Approve a correction beyond the four-eyes thresholds (US-P2-VER-04 AC3): a second person, never the corrector.
    /// </summary>
    public const string ItemsSecondApprove = "verification.items.second-approve";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(ItemsRead, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.Executive, Roles.Controller, Roles.SiteManager),
        new(ItemsReview, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.Controller, Roles.SiteManager),
        new(ItemsSecondApprove, ScopeKind.Site, privileged: true, Roles.TenantAdmin, Roles.SiteManager),
        new(ReviewPolicyPermissions.Manage, ScopeKind.Tenant, privileged: true, Roles.TenantAdmin),
    ];
}

/// <summary>A checked search of review items; <c>Sites</c> null means every site of the company.</summary>
public sealed record ReviewQuery(IReadOnlySet<Guid>? Sites, IReadOnlyList<string> Statuses, int Take)
{
    public Guid? SiteId { get; init; }

    public string? RecordType { get; init; }

    /// <summary>The last item ID of the previous page.</summary>
    public Guid? After { get; init; }

    public bool OverdueOnly { get; init; }

    /// <summary>Risk first (overdue, flagged, the rest), then oldest first; otherwise oldest first (ADR-0038 §1).</summary>
    public bool ByRisk { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? ProducedBy { get; init; }

    /// <summary>Items carrying this flag code.</summary>
    public string? Flag { get; init; }

    /// <summary>Items whose covered time starts at or after this instant.</summary>
    public DateTimeOffset? CoveredFrom { get; init; }

    /// <summary>Items whose covered time starts before this instant.</summary>
    public DateTimeOffset? CoveredBefore { get; init; }
}

/// <summary>What the queue is asked for (ADR-0038 §1): every field optional, checked by <see cref="ReviewReading"/>.</summary>
public sealed record ReviewSearch
{
    public Guid? SiteId { get; init; }

    /// <summary><c>pending</c> (default), <c>reviewed</c> or <c>all</c>.</summary>
    public string? Status { get; init; }

    public string? RecordType { get; init; }

    public Guid? Cursor { get; init; }

    public int? Limit { get; init; }

    public bool Overdue { get; init; }

    /// <summary><c>created</c> (default: oldest first) or <c>risk</c>.</summary>
    public string? Sort { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? ProducedBy { get; init; }

    public string? Flag { get; init; }

    public DateTimeOffset? CoveredFrom { get; init; }

    public DateTimeOffset? CoveredBefore { get; init; }
}

/// <summary>Reads review items for the queue (RLS: the current company only).</summary>
public interface IReviewItemReader
{
    /// <summary>Items matching the query, oldest first (UUIDv7 order), or by risk then oldest first (<see cref="ReviewQuery.ByRisk"/>).</summary>
    Task<IReadOnlyList<ReviewItem>> SearchAsync(ReviewQuery query, CancellationToken cancellationToken);
}

/// <summary>A page of review items; <c>NextCursor</c> is the last item ID of the page when more follow.</summary>
public sealed record ReviewPage(IReadOnlyList<ReviewItem> Items, Guid? NextCursor);

/// <summary>The queue of review items (ADR-0037 §2), limited to the caller's sites (ADR-0022).</summary>
public sealed class ReviewReading(IReviewItemReader reader, ICallerAccess caller)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static readonly Error LimitInvalid = Error.Validation("verification.limit_invalid", $"A page holds 1 to {MaxLimit} items.");

    public static readonly Error StatusInvalid = Error.Validation("verification.status_invalid", "The status is pending, reviewed or all.");

    public static readonly Error SortInvalid = Error.Validation("verification.sort_invalid", "The order is created or risk.");

    public static readonly Error FlagInvalid = Error.Validation("verification.flag_invalid", "A flag code is 1 to 60 letters, digits, '_' or '-'.");

    public static readonly Error RangeInvalid = Error.Validation("verification.range_invalid", "The covered time range ends after it starts.");

    /// <summary>
    /// The queue (US-P2-VER-01): the items of the caller's sites matching <paramref name="search"/>, by risk or by age;
    /// <c>Cursor</c> is the last item ID of the previous page (by risk, its current risk places the next page).
    /// </summary>
    public async Task<Result<ReviewPage>> SearchAsync(ReviewSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (Invalid(search) is { } invalid)
        {
            return invalid;
        }

        var take = search.Limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            return LimitInvalid;
        }

        if (StatusesOf(search.Status) is not { } statuses)
        {
            return StatusInvalid;
        }

        var query = QueryOf(search, statuses, take);
        var found = await reader.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        return found.Count > take ? new ReviewPage([.. found.Take(take)], found[take - 1].Id.Value) : new ReviewPage(found, null);
    }

    /// <summary>The order, the flag code and the covered range, checked in this order.</summary>
    private static Error? Invalid(ReviewSearch search)
    {
        if (search.Sort is not (null or "created" or "risk"))
        {
            return SortInvalid;
        }

        if (search.Flag is { } flag && !IsFlagCode(flag))
        {
            return FlagInvalid;
        }

        return EndsBeforeStart(search) ? RangeInvalid : null;
    }

    /// <summary>1 to 60 letters, digits, '_' or '-'.</summary>
    private static bool IsFlagCode(string flag)
    {
        if (flag.Length is 0 or > 60)
        {
            return false;
        }

        return flag.All(IsFlagCharacter);
    }

    private static bool IsFlagCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';

    /// <summary>Both ends given, and the range ends at or before it starts.</summary>
    private static bool EndsBeforeStart(ReviewSearch search)
    {
        if (search.CoveredFrom is not { } from || search.CoveredBefore is not { } before)
        {
            return false;
        }

        return before <= from;
    }

    /// <summary>
    /// <c>pending</c> (default: waiting for a decision, pending or awaiting a second approval), <c>reviewed</c> (decided)
    /// or <c>all</c>; null for anything else.
    /// </summary>
    private static IReadOnlyList<string>? StatusesOf(string? status) => status switch
    {
        null or "pending" => [ReviewStatuses.Pending, ReviewStatuses.AwaitingSecond],
        "reviewed" => [ReviewStatuses.Approved, ReviewStatuses.Rejected, ReviewStatuses.Corrected],
        "all" => ReviewStatuses.All,
        _ => null,
    };

    /// <summary>The checked search within the caller's sites, one item more than the page to know whether more follow.</summary>
    private ReviewQuery QueryOf(ReviewSearch search, IReadOnlyList<string> statuses, int take)
    {
        var scope = caller.Current.ScopeOf(VerificationPermissions.ItemsRead);
        return new ReviewQuery(scope.TenantWide ? null : scope.Sites, statuses, take + 1)
        {
            SiteId = search.SiteId,
            RecordType = search.RecordType,
            After = search.Cursor,
            OverdueOnly = search.Overdue,
            ByRisk = search.Sort == "risk",
            AssetId = search.AssetId,
            ProducedBy = search.ProducedBy,
            Flag = search.Flag,
            CoveredFrom = search.CoveredFrom,
            CoveredBefore = search.CoveredBefore,
        };
    }
}
