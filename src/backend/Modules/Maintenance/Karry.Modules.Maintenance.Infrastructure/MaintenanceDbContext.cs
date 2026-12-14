using System.Text.Json;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>Schema <c>maintenance</c> (tenant-owned, RLS): the catalogue, each sheet as one JSON document read and written whole.</summary>
public sealed class MaintenanceDbContext(DbContextOptions<MaintenanceDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "maintenance";

    public override string Schema => SchemaName;

    public DbSet<ComponentType> ComponentTypes => Set<ComponentType>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<ComponentType>(part =>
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
            part.Property(p => p.Sheet).HasColumnType("jsonb").HasConversion(SheetJson.Converter, SheetJson.Comparer);
            part.Ignore(p => p.DomainEvents);
            part.Ignore(p => p.AggregateKey);
        });
    }

    private static class SheetJson
    {
        public static readonly ValueConverter<ComponentSheet, string> Converter = new(sheet => Write(sheet), json => Read(json));

        public static readonly ValueComparer<ComponentSheet> Comparer = new(
            (a, b) => Write(a!) == Write(b!), sheet => Write(sheet).GetHashCode(StringComparison.Ordinal), sheet => Read(Write(sheet)));

        private static string Write(ComponentSheet sheet) => JsonSerializer.Serialize(sheet);

        private static ComponentSheet Read(string json) =>
            JsonSerializer.Deserialize<ComponentSheet>(json) ?? throw new InvalidOperationException("A part without a sheet.");
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class MaintenanceDbContextFactory : IDesignTimeDbContextFactory<MaintenanceDbContext>
{
    public MaintenanceDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MaintenanceDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
