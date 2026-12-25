using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// The daily e-mail digest (ADR-0039 §4, US-P2-VER-06 AC2, TC-P2-NOT-003): at 07:00 in each site's time zone, every
/// manager of the site and every person with digest notices about it gets one e-mail for that site and day: the site's
/// review counts (managers only: waiting, overdue, corrected in the last day) and their digest notices of the day
/// before, counted by kind, with links to the portal. Counts and links only, never an entry's values; in French then
/// English (the reader's language is not known to the server). Nothing to say, nothing sent.
/// </summary>
public sealed class DailyDigests(
    INotificationStore store,
    INoticeAudiences audiences,
    ISiteDirectory sites,
    IReviewCounts reviews,
    ITenantDirectory tenants,
    IAppAddresses addresses,
    ITenantContext tenant,
    TimeProvider clock)
{
    public const string Kind = "digest";

    /// <summary>The local time the digest is due; it is still made until <see cref="LastHour"/> if the job was down at 07:00.</summary>
    public static readonly LocalTime Due = new(7, 0);

    public const int LastHour = 12;

    /// <summary>The role that receives a site's review counts (US-P2-VER-06 AC2).</summary>
    public const string ManagerRole = "site-manager";

    /// <summary>The counts follow the choices for overdue reviews: the same work, and the same switch to turn it off.</summary>
    public const string CountsType = "review.escalated";

    /// <summary>The notice types e-mailed in the digest: those whose rule uses the digest channel.</summary>
    public static IReadOnlyList<string> DigestTypes { get; } =
        [.. NoticeRules.Types.Where(type => NoticeRules.For(type)!.Channels.Contains(NoticeChannels.Digest))];

    /// <summary>Queues the digests due at <paramref name="now"/> in the current company; returns how many were queued.</summary>
    public async Task<int> QueueDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Digests are made in a tenant.");
        if (await tenants.FindAsync(company, cancellationToken).ConfigureAwait(false) is not { Demo: false } summary)
        {
            return 0;
        }

        var switchedOff = (await store.RuleSettingsAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => !s.Enabled).Select(s => s.Type).ToHashSet(StringComparer.Ordinal);
        var round = new Round(company, now, addresses.PortalFor(summary.Slug), switchedOff);
        var queued = 0;
        foreach (var site in (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).Where(s => !s.Archived))
        {
            if (Window(site.TimeZone, now) is not { } window)
            {
                continue;
            }

            queued += await QueueSiteAsync(round, await ReadAsync(round, site, window, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return queued;
    }

    /// <summary>
    /// When the site's digest of today is due at <paramref name="now"/> (07:00 to 12:00 local): its day and the period it
    /// covers, from yesterday's 07:00 to today's (local, so a clock change is handled); otherwise null.
    /// </summary>
    public static DigestWindow? Window(string timeZone, DateTimeOffset now)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc;
        var local = Instant.FromDateTimeOffset(now).InZone(zone);
        if (local.TimeOfDay < Due || local.Hour >= LastHour)
        {
            return null;
        }

        // As UTC instants: the database stores and compares UTC only (an offset is refused).
        var to = local.Date.At(Due).InZoneLeniently(zone).ToInstant().ToDateTimeOffset();
        var from = local.Date.PlusDays(-1).At(Due).InZoneLeniently(zone).ToInstant().ToDateTimeOffset();
        return new DigestWindow(local.Date.ToDateOnly(), from, to);
    }

    /// <summary>One run of the digests: the company, when, its portal, and the notice types it switched off.</summary>
    private sealed record Round(TenantId Company, DateTimeOffset Now, Uri Portal, HashSet<string> SwitchedOff);

    /// <summary>What a site's digest of the day can say: its notices, its managers, and its review counts (null: none, or nothing to count).</summary>
    private sealed record SiteDay(SiteSummary Site, DateOnly Day, IReadOnlyList<Notification> Notices, HashSet<Guid> Managers, ReviewCounts? Counts);

    private async Task<SiteDay> ReadAsync(Round round, SiteSummary site, DigestWindow window, CancellationToken cancellationToken)
    {
        var types = DigestTypes.Where(type => !round.SwitchedOff.Contains(type)).ToList();
        var notices = types.Count == 0 ? [] : await store.SiteNoticesAsync(site.Id, types, window.From, window.To, cancellationToken).ConfigureAwait(false);
        var managers = (await audiences.HoldersAsync([ManagerRole], site.Id, cancellationToken).ConfigureAwait(false)).ToHashSet();
        var counts = round.SwitchedOff.Contains(CountsType) ? null : await reviews.OfSiteAsync(site.Id, window.From, round.Now, cancellationToken).ConfigureAwait(false);
        return new SiteDay(site, window.Day, notices, managers, counts is { } c && c.Pending + c.Overdue + c.Corrected > 0 ? counts : null);
    }

    /// <summary>Queues the site's digest for each of its people who has something to read and was not sent it yet.</summary>
    private async Task<int> QueueSiteAsync(Round round, SiteDay day, CancellationToken cancellationToken)
    {
        var queued = 0;
        foreach (var person in day.Managers.Concat(day.Notices.Select(n => n.RecipientId)).Distinct())
        {
            var key = $"{Kind}:{person:N}:{day.Site.Id:N}:{day.Day:yyyy-MM-dd}";
            if (await store.EmailQueuedAsync(key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            if (await DigestOfAsync(day, person, cancellationToken).ConfigureAwait(false) is not { } digest)
            {
                continue;
            }

            var email = new EmailDraft(person, Kind, key, DigestText.Subject(digest), DigestText.Of(digest, round.Portal));
            store.Add(EmailDelivery.Queue(clock, round.Company, email));
            queued++;
        }

        return queued;
    }

    /// <summary>What the person's digest says after their own choices, or null when there is nothing to say.</summary>
    private async Task<SiteDigest?> DigestOfAsync(SiteDay day, Guid person, CancellationToken cancellationToken)
    {
        var off = (await store.PreferencesOfAsync(person, cancellationToken).ConfigureAwait(false))
            .Where(p => p.Channel == NoticeChannels.Digest && !p.Enabled).Select(p => p.Type).ToHashSet(StringComparer.Ordinal);
        var mine = day.Notices.Where(n => n.RecipientId == person && !off.Contains(n.Type))
            .GroupBy(n => n.Type).Select(g => (Type: g.Key, Count: g.Count())).OrderBy(g => g.Type, StringComparer.Ordinal).ToList();
        var counts = day.Managers.Contains(person) && !off.Contains(CountsType) ? day.Counts : null;
        return mine.Count == 0 && counts is null ? null : new SiteDigest(day.Site, day.Day, counts, mine);
    }
}

/// <summary>A site's digest day and the period it covers (yesterday 07:00 to today 07:00, local).</summary>
public sealed record DigestWindow(DateOnly Day, DateTimeOffset From, DateTimeOffset To);

/// <summary>What a run of the digests did: digests queued, and companies whose run failed.</summary>
public sealed record DigestRun(int Queued, int Failed);

/// <summary>Queues the due digests company by company (every 15 minutes); one company's failure does not stop the others.</summary>
public sealed partial class QueueDigests(IServiceScopeFactory scopes, TimeProvider clock, ILogger<QueueDigests> logger)
{
    public Task<DigestRun> RunAsync(CancellationToken cancellationToken) => RunAtAsync(clock.GetUtcNow(), cancellationToken);

    public async Task<DigestRun> RunAtAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> companies;
        await using (var scope = scopes.CreateAsyncScope())
        {
            companies = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var queued = 0;
        var failed = 0;
        foreach (var company in companies)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(company);
                queued += await scope.ServiceProvider.GetRequiredService<DailyDigests>().QueueDueAsync(now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogFailed(logger, ex, company.Value);
            }
        }

        return new DigestRun(queued, failed);
    }

    [LoggerMessage(EventId = 7602, Level = LogLevel.Error, Message = "Queueing the daily digests of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
