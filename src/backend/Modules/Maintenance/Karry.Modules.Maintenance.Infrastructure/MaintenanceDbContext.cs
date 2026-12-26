using System.Text.Json;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>Schema <c>maintenance</c> (tenant-owned, RLS): the catalogue, each sheet as one JSON document read and written whole.</summary>
public sealed partial class MaintenanceDbContext(DbContextOptions<MaintenanceDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "maintenance";

    public override string Schema => SchemaName;

    public DbSet<ComponentType> ComponentTypes => Set<ComponentType>();

    public DbSet<Installation> Installations => Set<Installation>();

    public DbSet<ProcurementAlert> Alerts => Set<ProcurementAlert>();

    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();

    public DbSet<PartIssue> PartIssues => Set<PartIssue>();

    public DbSet<PreventivePlan> Plans => Set<PreventivePlan>();

    public DbSet<PlanBaseline> PlanBaselines => Set<PlanBaseline>();

    public DbSet<FieldReport> FieldReports => Set<FieldReport>();

    public DbSet<DowntimeEvent> DowntimeEvents => Set<DowntimeEvent>();

    public DbSet<MaintenanceSettings> Settings => Set<MaintenanceSettings>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<ComponentType>(MapComponentType);
        modelBuilder.Entity<ProcurementAlert>(MapProcurementAlert);
        modelBuilder.Entity<WorkOrder>(MapWorkOrder);
        modelBuilder.Entity<PreventivePlan>(MapPlan);
        modelBuilder.Entity<PlanBaseline>(MapBaseline);
        modelBuilder.Entity<FieldReport>(MapFieldReport);
        modelBuilder.Entity<DowntimeEvent>(MapDowntime);
        modelBuilder.Entity<MaintenanceSettings>(MapMaintenanceSettings);
        modelBuilder.Entity<Installation>(MapInstallation);
        modelBuilder.Entity<PartIssue>(MapPartIssue);
    }

    private static void MapPartIssue(EntityTypeBuilder<PartIssue> issue)
    {
        issue.ToTable("part_issues");
        issue.HasKey(i => i.Id);
        issue.Property(i => i.Id).ValueGeneratedNever();
        issue.Property(i => i.Currency).HasMaxLength(3);
        issue.Property(i => i.Amount).HasPrecision(18, 4);
        issue.HasIndex(i => new { i.TenantId, i.WorkOrderId }).HasFilter("work_order_id IS NOT NULL");
        issue.HasIndex(i => new { i.TenantId, i.AssetId });
    }

    private static void MapComponentType(EntityTypeBuilder<ComponentType> part)
    {
        part.ToTable("component_types", t => t.HasCheckConstraint("ck_component_types_archived", "(status = 'Archived') = (archived_at IS NOT NULL)"));
        part.HasKey(p => p.Id);
        part.Property(p => p.Id).HasConversion(id => id.Value, value => new ComponentTypeId(value)).ValueGeneratedNever();
        part.Property(p => p.NameKey).HasMaxLength(ComponentRules.NameMaxLength);
        part.HasIndex(p => new { p.TenantId, p.NameKey }).IsUnique();
        part.Property(p => p.LibraryKey).HasMaxLength(60);
        part.HasIndex(p => new { p.TenantId, p.LibraryKey }).IsUnique().HasFilter("library_key IS NOT NULL");
        part.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        part.Property(p => p.Version).IsRecordVersion();
        part.Property(p => p.Sheet).HasColumnType("jsonb").HasConversion(Json<ComponentSheet>.Converter, Json<ComponentSheet>.Comparer);
        part.Ignore(p => p.DomainEvents);
        part.Ignore(p => p.AggregateKey);
    }

    private static void MapProcurementAlert(EntityTypeBuilder<ProcurementAlert> alert)
    {
        alert.ToTable("procurement_alerts");
        alert.HasKey(a => a.Id);
        alert.Property(a => a.Id).HasConversion(id => id.Value, value => new ProcurementAlertId(value)).ValueGeneratedNever();
        alert.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        alert.Property(a => a.OrderReference).HasMaxLength(ProcurementAlert.NoteMaxLength);
        alert.Property(a => a.DismissReason).HasMaxLength(ProcurementAlert.NoteMaxLength);
        alert.Property(a => a.Figures).HasColumnType("jsonb").HasConversion(Json<AlertFigures>.Converter, Json<AlertFigures>.Comparer);
        alert.HasIndex(a => new { a.TenantId, a.InstallationId }).IsUnique();
        alert.Property(a => a.Version).IsRecordVersion();
        alert.Ignore(a => a.DomainEvents);
        alert.Ignore(a => a.AggregateKey);
        alert.Ignore(a => a.Finished);
    }

    private static void MapWorkOrder(EntityTypeBuilder<WorkOrder> order)
    {
        order.ToTable("work_orders");
        order.HasKey(o => o.Id);
        order.Property(o => o.Id).HasConversion(id => id.Value, value => new WorkOrderId(value)).ValueGeneratedNever();
        order.Property(o => o.Type).HasConversion<string>().HasMaxLength(20);
        order.Property(o => o.Priority).HasConversion<string>().HasMaxLength(20);
        order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        order.Property(o => o.AssetCode).HasMaxLength(60);
        order.Property(o => o.Description).HasMaxLength(WorkOrder.DescriptionMaxLength);
        order.Property(o => o.Reason).HasMaxLength(WorkOrder.DescriptionMaxLength);
        order.Property(o => o.RequestedBy).HasMaxLength(200);
        order.Property(o => o.Replacement).HasColumnType("jsonb").HasConversion(Json<PartToReplace>.Converter!, Json<PartToReplace>.Comparer!);
        order.Property(o => o.Costs).HasColumnType("jsonb").HasConversion(Json<WorkCosts>.Converter!, Json<WorkCosts>.Comparer!);
        order.Property(o => o.Plan).HasColumnType("jsonb").HasConversion(Json<WorkPlan>.Converter!, Json<WorkPlan>.Comparer!);
        order.Property(o => o.Photos).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<string>>.Converter, Json<IReadOnlyList<string>>.Comparer);
        order.Property(o => o.Tasks).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<WorkTask>>.Converter, Json<IReadOnlyList<WorkTask>>.Comparer);
        order.Property(o => o.Labour).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<LabourLine>>.Converter, Json<IReadOnlyList<LabourLine>>.Comparer);
        order.Property(o => o.Parts).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<PartLine>>.Converter, Json<IReadOnlyList<PartLine>>.Comparer);
        order.HasIndex(o => new { o.TenantId, o.Year, o.Sequence }).IsUnique();
        order.HasIndex(o => new { o.TenantId, o.AssetId });
        order.HasIndex(o => new { o.TenantId, o.SiteId, o.ChangedAt });
        order.HasIndex(o => new { o.TenantId, o.PlanTaskId, o.AssetId }).IsUnique()
            .HasFilter("plan_task_id IS NOT NULL AND status NOT IN ('Verified', 'Closed', 'Cancelled')");
        order.Property(o => o.Version).IsRecordVersion();
        order.Ignore(o => o.DomainEvents);
        order.Ignore(o => o.AggregateKey);
        order.Ignore(o => o.Number);
        order.Ignore(o => o.LabourHours);
        order.Ignore(o => o.LabourCost);
        order.Ignore(o => o.TotalCost);
    }

    private static void MapPlan(EntityTypeBuilder<PreventivePlan> plan)
    {
        plan.ToTable("preventive_plans", t => t.HasCheckConstraint("ck_preventive_plans_scope", "(asset_type IS NULL) <> (asset_id IS NULL)"));
        plan.HasKey(p => p.Id);
        plan.Property(p => p.Id).HasConversion(id => id.Value, value => new PlanId(value)).ValueGeneratedNever();
        plan.Property(p => p.Name).HasMaxLength(PreventivePlan.NameMaxLength);
        plan.Property(p => p.AssetType).HasMaxLength(PlanScope.TypeMaxLength);
        plan.Property(p => p.Tasks).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<PlanTask>>.Converter, Json<IReadOnlyList<PlanTask>>.Comparer);
        plan.HasIndex(p => new { p.TenantId, p.AssetType });
        plan.HasIndex(p => new { p.TenantId, p.AssetId });
        plan.Property(p => p.Version).IsRecordVersion();
        plan.Ignore(p => p.DomainEvents);
        plan.Ignore(p => p.AggregateKey);
    }

    private static void MapFieldReport(EntityTypeBuilder<FieldReport> report)
    {
        report.ToTable("field_reports");
        report.HasKey(r => r.Id);
        report.Property(r => r.Id).ValueGeneratedNever();
        report.Property(r => r.Record).HasColumnType("jsonb");
        report.Property(r => r.Flags).HasColumnType("jsonb").HasConversion(Json<IReadOnlyList<string>>.Converter, Json<IReadOnlyList<string>>.Comparer);
        report.HasIndex(r => new { r.TenantId, r.WorkOrderId });
    }

    private static void MapDowntime(EntityTypeBuilder<DowntimeEvent> downtime)
    {
        downtime.ToTable("downtime_events", t => t.HasCheckConstraint("ck_downtime_events_times", "ended_at IS NULL OR ended_at > started_at"));
        downtime.HasKey(d => d.Id);
        downtime.Property(d => d.Id).ValueGeneratedNever();
        downtime.Property(d => d.Cause).HasMaxLength(30);
        downtime.Property(d => d.Source).HasMaxLength(20);
        downtime.Property(d => d.Note).HasMaxLength(DowntimeEvent.NoteMaxLength);
        downtime.Ignore(d => d.DomainEvents);
        downtime.Ignore(d => d.AggregateKey);
        downtime.HasIndex(d => new { d.TenantId, d.AssetId, d.StartedAt });
        downtime.HasIndex(d => new { d.TenantId, d.WorkOrderId }).IsUnique().HasFilter("work_order_id IS NOT NULL");
    }

    private static void MapBaseline(EntityTypeBuilder<PlanBaseline> baseline)
    {
        baseline.ToTable("plan_baselines");
        baseline.HasKey(b => b.Id);
        baseline.Property(b => b.Id).ValueGeneratedNever();
        baseline.HasIndex(b => new { b.TenantId, b.PlanTaskId, b.AssetId }).IsUnique();
    }

    private static void MapMaintenanceSettings(EntityTypeBuilder<MaintenanceSettings> settings)
    {
        settings.ToTable("settings");
        settings.HasKey(x => x.Id);
        settings.Property(x => x.Id).HasConversion(id => id.Value, value => new MaintenanceSettingsId(value)).ValueGeneratedNever();
        settings.Property(x => x.Version).IsRecordVersion();
        settings.Ignore(x => x.DomainEvents);
        settings.Ignore(x => x.AggregateKey);
    }

    private static void MapInstallation(EntityTypeBuilder<Installation> fitted)
    {
        fitted.ToTable("installations", t => t.HasCheckConstraint("ck_installations_removed", "(removal IS NULL) = (removed_at IS NULL)"));
        fitted.HasKey(i => i.Id);
        fitted.Property(i => i.Id).HasConversion(id => id.Value, value => new InstallationId(value)).ValueGeneratedNever();
        fitted.Property(i => i.PositionKey).HasMaxLength(Installation.PositionMaxLength);
        fitted.HasIndex(i => new { i.TenantId, i.AssetId, i.PositionKey }).IsUnique().HasFilter("removed_at IS NULL");
        fitted.Property(i => i.Version).IsRecordVersion();
        fitted.Property(i => i.Part).HasColumnType("jsonb").HasConversion(Json<FittedPart>.Converter, Json<FittedPart>.Comparer);
        fitted.Property(i => i.Cost).HasColumnType("jsonb").HasConversion(Json<PartCost>.Converter!, Json<PartCost>.Comparer!);
        fitted.Property(i => i.Removal).HasColumnType("jsonb").HasConversion(Json<Removal>.Converter!, Json<Removal>.Comparer!);
        fitted.Ignore(i => i.DomainEvents);
        fitted.Ignore(i => i.AggregateKey);
    }

    /// <summary>A record kept as one JSON document, read and written whole; decimals stay exact in <c>jsonb</c>.</summary>
    private static class Json<T>
        where T : class
    {
        public static readonly ValueConverter<T, string> Converter = new(value => Write(value), json => Read(json));

        public static readonly ValueComparer<T> Comparer = new(
            (a, b) => Write(a!) == Write(b!), value => Write(value).GetHashCode(StringComparison.Ordinal), value => Read(Write(value)));

        private static string Write(T value) => JsonSerializer.Serialize(value);

        private static T Read(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException($"An empty {typeof(T).Name}.");
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class MaintenanceDbContextFactory : IDesignTimeDbContextFactory<MaintenanceDbContext>
{
    public MaintenanceDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MaintenanceDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
