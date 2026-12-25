using System.Text.Json;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>Schema <c>inventory</c> (tenant-owned, RLS).</summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "inventory";

    public override string Schema => SchemaName;

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    public DbSet<StockItem> Items => Set<StockItem>();

    public DbSet<StoreKeeper> Keepers => Set<StoreKeeper>();

    public DbSet<StockBalance> Balances => Set<StockBalance>();

    public DbSet<StockEntry> Entries => Set<StockEntry>();

    public DbSet<GoodsReceipt> Receipts => Set<GoodsReceipt>();

    public DbSet<OpeningBalance> Openings => Set<OpeningBalance>();

    public DbSet<StockIssue> Issues => Set<StockIssue>();

    public DbSet<SignedIssue> SignedIssues => Set<SignedIssue>();

    public DbSet<UnpostedIssue> UnpostedIssues => Set<UnpostedIssue>();

    public DbSet<SignedDelivery> SignedDeliveries => Set<SignedDelivery>();

    public DbSet<WaitingDelivery> WaitingDeliveries => Set<WaitingDelivery>();

    public DbSet<StockReturn> Returns => Set<StockReturn>();

    public DbSet<WornParts> Worn => Set<WornParts>();

    public DbSet<StockAdjustment> Adjustments => Set<StockAdjustment>();

    public DbSet<StockTransfer> Transfers => Set<StockTransfer>();

    public DbSet<TransitEntry> Transit => Set<TransitEntry>();

    public DbSet<Bin> Bins => Set<Bin>();

    public DbSet<BinMove> BinMoves => Set<BinMove>();

    public DbSet<StockPlacement> Placements => Set<StockPlacement>();

    public DbSet<StockLot> Lots => Set<StockLot>();

    public DbSet<StockSerial> Serials => Set<StockSerial>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Warehouse>(MapWarehouse);
        modelBuilder.Entity<StockItem>(MapItem);
        modelBuilder.Entity<StoreKeeper>(MapKeeper);
        StockMapping.Map(modelBuilder);
    }

    private static void MapKeeper(EntityTypeBuilder<StoreKeeper> keeper)
    {
        keeper.ToTable("warehouse_keepers");
        keeper.HasKey(k => k.Id);
        keeper.Property(k => k.Id).ValueGeneratedNever();
        keeper.Property(k => k.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        keeper.HasIndex(k => new { k.TenantId, k.WarehouseId });
        keeper.HasIndex(k => new { k.TenantId, k.UserId });
        keeper.Ignore(k => k.Period);
    }

    private static void MapItem(EntityTypeBuilder<StockItem> item)
    {
        item.ToTable("items");
        item.HasKey(i => i.Id);
        item.Property(i => i.Id).HasConversion(id => id.Value, value => new StockItemId(value)).ValueGeneratedNever();
        item.Property(i => i.Code).HasMaxLength(ItemSheet.CodeMaxLength);
        item.HasIndex(i => new { i.TenantId, i.Code }).IsUnique();
        item.Property(i => i.Sheet).HasColumnType("jsonb").HasConversion(SheetConverter, SheetComparer);
        item.Property(i => i.Version).IsRecordVersion();
        item.Ignore(i => i.DomainEvents);
        item.Ignore(i => i.AggregateKey);
    }

    /// <summary>The sheet is one JSON document, read and written whole; decimals stay exact in <c>jsonb</c>.</summary>
    private static readonly ValueConverter<ItemSheet, string> SheetConverter = new(sheet => Write(sheet), json => Read(json));

    private static readonly ValueComparer<ItemSheet> SheetComparer = new(
        (a, b) => Write(a!) == Write(b!), sheet => Write(sheet).GetHashCode(StringComparison.Ordinal), sheet => Read(Write(sheet)));

    private static string Write(ItemSheet sheet) => JsonSerializer.Serialize(sheet);

    private static ItemSheet Read(string json) => JsonSerializer.Deserialize<ItemSheet>(json) ?? throw new InvalidOperationException("An empty item sheet.");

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
