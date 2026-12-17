using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>Schema <c>inventory</c> (tenant-owned, RLS).</summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "inventory";

    public override string Schema => SchemaName;

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Warehouse>(MapWarehouse);
    }

    private static void MapWarehouse(EntityTypeBuilder<Warehouse> store)
    {
        store.ToTable("warehouses");
        store.HasKey(w => w.Id);
        store.Property(w => w.Id).HasConversion(id => id.Value, value => new WarehouseId(value)).ValueGeneratedNever();
        store.Property(w => w.Name).HasMaxLength(WarehouseSheet.NameMaxLength);
        store.Property(w => w.NameKey).HasMaxLength(WarehouseSheet.NameMaxLength);
        store.HasIndex(w => new { w.TenantId, w.NameKey }).IsUnique();
        store.HasIndex(w => new { w.TenantId, w.SiteId });
        store.Property(w => w.Kind).HasConversion<string>().HasMaxLength(20);
        store.Property(w => w.Status).HasConversion<string>().HasMaxLength(20);
        store.Property(w => w.Version).IsRecordVersion();
        store.Ignore(w => w.Sheet);
        store.Ignore(w => w.DomainEvents);
        store.Ignore(w => w.AggregateKey);
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class InventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
