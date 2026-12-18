using System.Text.Json;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>The tables of the stock (ADR-0057).</summary>
internal static class StockMapping
{
    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StockBalance>(MapBalance);
        modelBuilder.Entity<StockEntry>(MapEntry);
        modelBuilder.Entity<GoodsReceipt>(MapReceipt);
        modelBuilder.Entity<OpeningBalance>(MapOpening);
        modelBuilder.Entity<StockLot>(MapLot);
        modelBuilder.Entity<StockSerial>(MapSerial);
    }

    private static void MapBalance(EntityTypeBuilder<StockBalance> balance)
    {
        balance.ToTable("stock_balances", table =>
        {
            table.HasCheckConstraint("ck_stock_balances_quantity", "quantity >= 0");
            table.HasCheckConstraint("ck_stock_balances_value", "value >= 0");
        });
        balance.HasKey(b => b.Id);
        balance.Property(b => b.Id).ValueGeneratedNever();
        balance.Property(b => b.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        balance.Property(b => b.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        balance.Property(b => b.Quantity).HasPrecision(18, 3);
        balance.Property(b => b.Value).HasPrecision(18, 4);
        balance.HasIndex(b => new { b.TenantId, b.WarehouseId, b.ItemId }).IsUnique();
        balance.Ignore(b => b.AverageCost);
    }

    private static void MapEntry(EntityTypeBuilder<StockEntry> entry)
    {
        entry.ToTable("stock_entries");
        entry.HasKey(e => e.Id);
        entry.Property(e => e.Id).ValueGeneratedNever();
        entry.Property(e => e.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        entry.Property(e => e.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        entry.Property(e => e.Quantity).HasPrecision(18, 3);
        entry.Property(e => e.Value).HasPrecision(18, 4);
        entry.Property(e => e.DocumentKind).HasMaxLength(20);
        entry.Property(e => e.Lot).HasMaxLength(Batch.MaxLength);
        entry.Property(e => e.Serial).HasMaxLength(Batch.MaxLength);
        entry.HasIndex(e => new { e.TenantId, e.WarehouseId, e.ItemId, e.PostedAt });
    }

    private static void MapReceipt(EntityTypeBuilder<GoodsReceipt> receipt)
    {
        receipt.ToTable("goods_receipts");
        receipt.HasKey(r => r.Id);
        receipt.Property(r => r.Id).HasConversion(id => id.Value, value => new GoodsReceiptId(value)).ValueGeneratedNever();
        receipt.Property(r => r.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        receipt.Property(r => r.Header).HasColumnType("jsonb").HasConversion(Converter<ReceiptHeader>(), Comparer<ReceiptHeader>());
        receipt.Property(r => r.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<ReceiptLine>>(), Comparer<IReadOnlyList<ReceiptLine>>());
        receipt.HasIndex(r => new { r.TenantId, r.Year, r.Sequence }).IsUnique();
        receipt.Property(r => r.OpeningId);
        receipt.HasIndex(r => new { r.TenantId, r.WarehouseId, r.PostedAt });
        receipt.Ignore(r => r.Number);
        receipt.Ignore(r => r.Total);
        receipt.Ignore(r => r.DomainEvents);
        receipt.Ignore(r => r.AggregateKey);
    }

    private static void MapOpening(EntityTypeBuilder<OpeningBalance> opening)
    {
        opening.ToTable("opening_balances");
        opening.HasKey(o => o.Id);
        opening.Property(o => o.Id).HasConversion(id => id.Value, value => new OpeningBalanceId(value)).ValueGeneratedNever();
        opening.Property(o => o.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        opening.Property(o => o.ReceiptId).HasConversion(id => id.HasValue ? id.Value.Value : (Guid?)null, value => value.HasValue ? new GoodsReceiptId(value.Value) : null);
        opening.Property(o => o.Currency).HasMaxLength(3);
        opening.Property(o => o.Status).HasConversion<int>();
        opening.Property(o => o.Reason).HasMaxLength(OpeningBalance.ReasonMaxLength);
        opening.Property(o => o.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<ReceiptLine>>(), Comparer<IReadOnlyList<ReceiptLine>>());
        opening.HasIndex(o => new { o.TenantId, o.WarehouseId, o.Status });
        opening.HasIndex(o => new { o.TenantId, o.WarehouseId }).IsUnique().HasFilter("status = 1");
        opening.Ignore(o => o.Total);
        opening.Ignore(o => o.DomainEvents);
        opening.Ignore(o => o.AggregateKey);
    }

    private static void MapLot(EntityTypeBuilder<StockLot> lot)
    {
        lot.ToTable("stock_lots", table => table.HasCheckConstraint("ck_stock_lots_quantity", "quantity >= 0"));
        lot.HasKey(l => l.Id);
        lot.Property(l => l.Id).ValueGeneratedNever();
        lot.Property(l => l.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        lot.Property(l => l.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        lot.Property(l => l.Lot).HasMaxLength(Batch.MaxLength);
        lot.Property(l => l.Quantity).HasPrecision(18, 3);
        lot.HasIndex(l => new { l.TenantId, l.WarehouseId, l.ItemId, l.Lot }).IsUnique();
    }

    private static void MapSerial(EntityTypeBuilder<StockSerial> serial)
    {
        serial.ToTable("stock_serials");
        serial.HasKey(s => s.Id);
        serial.Property(s => s.Id).ValueGeneratedNever();
        serial.Property(s => s.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        serial.Property(s => s.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        serial.Property(s => s.Serial).HasMaxLength(Batch.MaxLength);
        serial.HasIndex(s => new { s.TenantId, s.ItemId, s.Serial }).IsUnique();
    }

    /// <summary>One JSON document, written once; decimals stay exact in <c>jsonb</c>.</summary>
    private static ValueConverter<T, string> Converter<T>() => new(value => Write(value), json => Read<T>(json));

    private static ValueComparer<T> Comparer<T>() => new(
        (a, b) => Write(a!) == Write(b!), value => Write(value).GetHashCode(StringComparison.Ordinal), value => Read<T>(Write(value)));

    private static string Write<T>(T value) => JsonSerializer.Serialize(value);

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException("An empty stock document.");
}
