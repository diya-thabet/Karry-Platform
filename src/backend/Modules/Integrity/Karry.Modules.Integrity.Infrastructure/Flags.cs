using System.Data.Common;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Karry.Modules.Integrity.Infrastructure;

/// <summary>
/// Raises and closes flags for the other modules (ADR-0036 §3), joined to their transaction: the fact, its flags and the
/// flags' ledger entries commit together. A rule runs with the company's settings (P2.7 slice 6), else the catalogue's
/// defaults; a security rule always runs.
/// </summary>
internal sealed class FlagWriter(IntegrityDbContext db, ITenantContext tenant, TimeProvider clock) : IIntegrityFlags
{
    // Read once per unit of work and company: an upload asks the same rules for each of its facts.
    private readonly Dictionary<(TenantId?, string), RuleSettings> settings = [];

    public async Task<RuleSettings> SettingsAsync(string rule, CancellationToken cancellationToken)
    {
        var definition = RuleCatalog.Find(rule) ?? throw new ArgumentException($"Unknown rule {rule}.", nameof(rule));
        var key = (tenant.Current, rule);
        if (!settings.TryGetValue(key, out var found))
        {
            var stored = await db.RuleSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Rule == rule, cancellationToken).ConfigureAwait(false);
            found = new RuleSettings(definition.Code, RuleSettingRules.Runs(definition, stored), RuleSettingRules.Effective(definition, stored?.Thresholds));
            settings[key] = found;
        }

        return found;
    }

    public async Task SyncAsync(
        DbConnection connection, DbTransaction transaction, FlagSubject subject, string rule, Guid? siteId, IReadOnlyList<Finding> findings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(findings);
        var definition = RuleCatalog.Find(rule) ?? throw new ArgumentException($"Unknown rule {rule}.", nameof(rule));
        var company = tenant.Current ?? throw new InvalidOperationException("Flags are raised in a tenant.");
        await db.JoinAsync(new Joined(connection, transaction), cancellationToken).ConfigureAwait(false);
        if (!(await SettingsAsync(rule, cancellationToken).ConfigureAwait(false)).Enabled)
        {
            return; // switched off: nothing new is raised, open flags stay open until resolved (ADR-0036 §3)
        }

        var open = await OfSubject(subject, rule).Where(f => f.ClosedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var found = Unsettled(findings, await SettledKeysAsync(subject, rule, cancellationToken).ConfigureAwait(false));
        foreach (var flag in open.Where(f => !found.ContainsKey(f.Key)))
        {
            flag.Close(clock, IntegrityFlag.Reevaluated, actor: null);
        }

        var raising = new Raising(company, definition, subject, siteId);
        foreach (var finding in found.Values.Where(f => !open.Any(o => o.Key == f.Key)))
        {
            db.Flags.Add(raising.Open(clock, finding));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The flags of one rule on one subject.</summary>
    private IQueryable<IntegrityFlag> OfSubject(FlagSubject subject, string rule) =>
        db.Flags.Where(f => f.SubjectType == subject.Type).Where(f => f.SubjectId == subject.Id).Where(f => f.Rule == rule);

    /// <summary>A key a person settled or resolved in a case is never raised again, though it still holds (ADR-0037 §7, ADR-0048).</summary>
    private async Task<List<string>> SettledKeysAsync(FlagSubject subject, string rule, CancellationToken cancellationToken)
    {
        var resolvedStays = CaseResolutions.OneEventSubjects.Contains(subject.Type, StringComparer.Ordinal);
        return await OfSubject(subject, rule)
            .Where(f => f.CloseReason != null)
            .Where(f => f.CloseReason!.StartsWith(SettlementReasons.ClosePrefix) || (resolvedStays && f.CloseReason!.StartsWith(CaseResolutions.ClosePrefix)))
            .Select(f => f.Key).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The findings by key, the first of each, without the settled keys.</summary>
    private static Dictionary<string, Finding> Unsettled(IReadOnlyList<Finding> findings, List<string> settled) =>
        findings.Where(f => !settled.Contains(f.Key, StringComparer.Ordinal))
            .GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>What every flag raised by one sync shares: the company, the rule, the subject and its site.</summary>
    private sealed record Raising(TenantId Company, RuleDefinition Rule, FlagSubject Subject, Guid? SiteId)
    {
        public IntegrityFlag Open(TimeProvider clock, Finding finding) => IntegrityFlag.Open(
            clock, Company, Rule.Code, Rule.Severity, new SubjectRef(Subject.Type, Subject.Id), finding.Key, finding.SiteId ?? SiteId,
            [.. finding.Related.Select(r => new SubjectRef(r.Type, r.Id))], finding.Evidence, finding.Details);
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}

/// <summary>
/// A save that lost a race (a concurrent version, or the same unique key written first) clears the tracked changes and
/// answers false; the caller answers a conflict.
/// </summary>
internal static class SavedOrConflict
{
    public static async Task<bool> TrySaveAsync(DbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (IsConflict(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private static bool IsConflict(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}

internal sealed class RuleSettingStore(IntegrityDbContext db) : IRuleSettingStore
{
    public async Task<IReadOnlyList<RuleSetting>> ListAsync(CancellationToken cancellationToken) =>
        await db.RuleSettings.ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<RuleSetting?> FindAsync(string rule, CancellationToken cancellationToken) =>
        db.RuleSettings.SingleOrDefaultAsync(s => s.Rule == rule, cancellationToken);

    public async Task<bool> TrySaveAsync(RuleSetting setting, CancellationToken cancellationToken)
    {
        if (db.Entry(setting).State == EntityState.Detached)
        {
            db.RuleSettings.Add(setting);
        }

        return await SavedOrConflict.TrySaveAsync(db, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class FlagStore(IntegrityDbContext db) : IFlagStore
{
    public Task<IntegrityFlag?> FindAsync(IntegrityFlagId id, CancellationToken cancellationToken) =>
        db.Flags.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);

    public async Task<IReadOnlyList<IntegrityFlag>> UnsettledGapsAsync(DateTimeOffset openedBy, int take, CancellationToken cancellationToken) =>
        await db.Flags
            .Where(f => f.Rule == IntegrityFlag.ContinuityRule && f.ClosedAt == null && f.FraudSuspectedAt == null && f.OpenedAt <= openedBy)
            .OrderBy(f => f.OpenedAt).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(IntegrityFlag flag) => db.Flags.Add(flag);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        return await SavedOrConflict.TrySaveAsync(db, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class FlagReader(IntegrityDbContext db) : IFlagReader
{
    public async Task<IReadOnlyList<IntegrityFlag>> SearchAsync(FlagQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var flags = OfSubject(Matching(InSites(db.Flags.AsNoTracking(), query), query), query);
        if (query.After is { } after)
        {
            var cursor = new IntegrityFlagId(after);
            flags = flags.Where(f => f.Id < cursor);
        }

        return await flags.OrderByDescending(f => f.Id).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The caller's sites (null: every site), then the one site asked for.</summary>
    private static IQueryable<IntegrityFlag> InSites(IQueryable<IntegrityFlag> flags, FlagQuery query)
    {
        if (query.Sites is { } sites)
        {
            var allowed = sites.ToList();
            flags = flags.Where(f => f.SiteId != null && allowed.Contains(f.SiteId.Value));
        }

        return query.SiteId is { } site ? flags.Where(f => f.SiteId == site) : flags;
    }

    /// <summary>The rule, and open or closed.</summary>
    private static IQueryable<IntegrityFlag> Matching(IQueryable<IntegrityFlag> flags, FlagQuery query)
    {
        if (query.Rule is { } rule)
        {
            flags = flags.Where(f => f.Rule == rule);
        }

        if (query.Open is not { } open)
        {
            return flags;
        }

        return open ? flags.Where(f => f.ClosedAt == null) : flags.Where(f => f.ClosedAt != null);
    }

    /// <summary>The subject type and subject.</summary>
    private static IQueryable<IntegrityFlag> OfSubject(IQueryable<IntegrityFlag> flags, FlagQuery query)
    {
        if (query.SubjectType is { } type)
        {
            flags = flags.Where(f => f.SubjectType == type);
        }

        return query.SubjectId is { } subject ? flags.Where(f => f.SubjectId == subject) : flags;
    }
}

public static class IntegrityInfrastructure
{
    /// <summary>Flags (ADR-0036): their storage, the contract other modules raise them through, the portal's reading and the rule settings.</summary>
    public static IServiceCollection AddIntegrityInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddScoped<IReportFigures, IntegrityFigures>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<IntegrityDbContext>(connectionString);
        // Its events reach other modules (notices, ADR-0039): dispatched by the Workers.
        services.AddOutboxDispatcher<IntegrityDbContext>(eventAssemblies: typeof(Domain.IntegrityFlag).Assembly);
        services.AddScoped<IIntegrityFlags, FlagWriter>();
        services.AddScoped<IFlagReader, FlagReader>();
        services.AddScoped<FlagReading>();
        services.AddScoped<BuildingBlocks.Outbox.IDomainEventSubscriber<FlagOpened>, FlagNotices>();
        services.AddScoped<IFlagStore, FlagStore>();
        services.AddScoped<FlagSettlements>();
        services.AddScoped<FlagParticipation>();
        services.AddScoped<ICaseStore, CaseStore>();
        services.AddScoped<CaseAssignees>();
        services.AddScoped<CaseCandidates>();
        services.AddScoped<CaseDesk>();
        services.AddScoped<CaseOperations>();
        services.AddScoped<IFlagCounter, FlagCounter>();
        services.AddScoped<DashboardOperations>();
        services.AddScoped<ILeaderboards, FlagCounter>();
        services.AddScoped<RankingOperations>();
        services.AddSingleton<RaiseUnsettledGaps>();
        services.AddScoped<IRuleSettingStore, RuleSettingStore>();
        services.AddScoped<RuleSettingOperations>();
        return services;
    }
}
