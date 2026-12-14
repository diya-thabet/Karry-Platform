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

    public DbSet<Installation> Installations => Set<Installation>();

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
            part.Property(p => p.Sheet).HasColumnType("jsonb").HasConversion(Json<ComponentSheet>.Converter, Json<ComponentSheet>.Comparer);
            part.Ignore(p => p.DomainEvents);
            part.Ignore(p => p.AggregateKey);
        });
        modelBuilder.Entity<Installation>(fitted =>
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
        });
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
