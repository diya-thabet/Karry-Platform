using System.Text.Json;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Integrity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Integrity.Infrastructure;

/// <summary>
/// Schema <c>integrity</c> (tenant-owned, RLS): flags (ADR-0036 §2) and the company's rule settings (§1). A flag row
/// changes once, from open to closed; it is never deleted.
/// </summary>
public sealed class IntegrityDbContext(DbContextOptions<IntegrityDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "integrity";

    /// <summary>A security rule's row is always switched on (ADR-0036 §1): the catalogue's security rules, in its order.</summary>
    public static readonly string SecurityRulesOn =
        $"enabled OR rule NOT IN ({string.Join(", ", RuleCatalog.All.Where(r => r.Security).Select(r => $"'{r.Code}'"))})";

    public override string Schema => SchemaName;

    public DbSet<IntegrityFlag> Flags => Set<IntegrityFlag>();

    public DbSet<RuleSetting> RuleSettings => Set<RuleSetting>();

    public DbSet<IntegrityCase> Cases => Set<IntegrityCase>();

    public DbSet<CaseComment> CaseComments => Set<CaseComment>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<IntegrityFlag>(flag =>
        {
            flag.ToTable("flags", t =>
            {
                t.HasCheckConstraint("ck_flags_severity", "severity IN ('low', 'medium', 'high', 'critical')");
                t.HasCheckConstraint("ck_flags_closed", "(closed_at IS NULL) = (close_reason IS NULL)");
                t.HasCheckConstraint("ck_flags_settlement",
                    "(settlement_reason IS NULL) = (settlement_proposed_at IS NULL) AND (settlement_reason IS NULL) = (settlement_comment IS NULL)");
            });
            flag.HasKey(f => f.Id);
            flag.Ignore(f => f.DomainEvents);
            flag.Ignore(f => f.IsOpen);
            flag.Property(f => f.Id).HasConversion(id => id.Value, value => new IntegrityFlagId(value)).ValueGeneratedNever();
            flag.Property(f => f.Rule).HasMaxLength(20);
            flag.Property(f => f.Severity).HasMaxLength(10);
            flag.Property(f => f.SubjectType).HasMaxLength(40);
            flag.Property(f => f.Key).HasMaxLength(100);
            flag.Property(f => f.CloseReason).HasMaxLength(100);
            flag.Property(f => f.ClosedBy).HasMaxLength(200);
            flag.Property(f => f.SettlementReason).HasMaxLength(40);
            flag.Property(f => f.SettlementComment).HasMaxLength(SettlementErrors.CommentMax);
            flag.Property(f => f.SettlementProposedBy).HasMaxLength(200);
            flag.Property(f => f.Version).IsRecordVersion();
            flag.Property(f => f.CaseId).HasConversion(id => id!.Value.Value, value => new IntegrityCaseId(value));
            flag.HasIndex(f => new { f.TenantId, f.CaseId }).HasFilter("case_id IS NOT NULL");
            flag.Property(f => f.Related).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<SubjectRef>>.Converter, Json<IReadOnlyList<SubjectRef>>.Comparer);
            flag.Property(f => f.Evidence).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<string>>.Converter, Json<IReadOnlyList<string>>.Comparer);
            flag.Property(f => f.Details).HasColumnType("jsonb").HasConversion(Json<IReadOnlyDictionary<string, string>>.Converter, Json<IReadOnlyDictionary<string, string>>.Comparer);
            // One open flag per subject, rule and key; closed ones accumulate.
            flag.HasIndex(f => new { f.TenantId, f.SubjectType, f.SubjectId, f.Rule, f.Key }).IsUnique().HasFilter("closed_at IS NULL");
            flag.HasIndex(f => new { f.TenantId, f.SiteId, f.OpenedAt });
            // The 48 h run's search: open continuity gaps with no RULE-FO-11 yet (ADR-0037 §7).
            flag.HasIndex(f => new { f.TenantId, f.Rule, f.OpenedAt }).HasFilter("closed_at IS NULL AND fraud_suspected_at IS NULL");
        });

        OnCases(modelBuilder);

        modelBuilder.Entity<RuleSetting>(setting =>
        {
            setting.ToTable("rule_settings", t =>
                t.HasCheckConstraint("ck_rule_settings_security_on", SecurityRulesOn));
            setting.HasKey(s => s.Id);
            setting.Ignore(s => s.DomainEvents);
            setting.Property(s => s.Id).HasConversion(id => id.Value, value => new RuleSettingId(value)).ValueGeneratedNever();
            setting.Property(s => s.Rule).HasMaxLength(20);
            setting.Property(s => s.ChangedBy).HasMaxLength(200);
            setting.Property(s => s.Thresholds).HasColumnType("jsonb")
                .HasConversion(Json<IReadOnlyDictionary<string, decimal>>.Converter, Json<IReadOnlyDictionary<string, decimal>>.Comparer);
            setting.Property(s => s.Version).IsRecordVersion();
            setting.HasIndex(s => new { s.TenantId, s.Rule }).IsUnique(); // one row per rule and company
        });
    }

    private static void OnCases(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IntegrityCase>(found =>
        {
            found.ToTable("cases", t => t.HasCheckConstraint("ck_cases_resolved",
                "(resolved_at IS NULL) = (resolution IS NULL) AND (resolved_at IS NULL) = (resolution_comment IS NULL)"));
            found.HasKey(c => c.Id);
            found.Ignore(c => c.DomainEvents);
            found.Ignore(c => c.IsOpen);
            found.Property(c => c.Id).HasConversion(id => id.Value, value => new IntegrityCaseId(value)).ValueGeneratedNever();
            found.Property(c => c.Title).HasMaxLength(CaseErrors.TitleMax);
            found.Property(c => c.Assignee).HasMaxLength(200);
            found.Property(c => c.OpenedBy).HasMaxLength(200);
            found.Property(c => c.ResolvedBy).HasMaxLength(200);
            found.Property(c => c.Resolution).HasMaxLength(40);
            found.Property(c => c.ResolutionComment).HasMaxLength(CaseErrors.TextMax);
            found.Property(c => c.Version).IsRecordVersion();
            found.HasIndex(c => new { c.TenantId, c.SiteId, c.OpenedAt });
        });

        modelBuilder.Entity<CaseComment>(comment =>
        {
            comment.ToTable("case_comments");
            comment.HasKey(c => c.Id);
            comment.Property(c => c.Id).ValueGeneratedNever();
            comment.Property(c => c.CaseId).HasConversion(id => id.Value, value => new IntegrityCaseId(value));
            comment.Property(c => c.By).HasMaxLength(200);
            comment.Property(c => c.Text).HasMaxLength(CaseErrors.TextMax);
            comment.HasIndex(c => new { c.TenantId, c.CaseId, c.At });
        });
    }

    private static class Json<T>
        where T : class
    {
        public static readonly ValueConverter<T, string> Converter = new(
            value => JsonSerializer.Serialize(value, JsonSerializerOptions.Web), json => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!);

        public static readonly ValueComparer<T> Comparer = new(
            (a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Web) == JsonSerializer.Serialize(b, JsonSerializerOptions.Web),
            value => JsonSerializer.Serialize(value, JsonSerializerOptions.Web).GetHashCode(StringComparison.Ordinal),
            value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!);
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class IntegrityDbContextFactory : IDesignTimeDbContextFactory<IntegrityDbContext>
{
    public IntegrityDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<IntegrityDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
