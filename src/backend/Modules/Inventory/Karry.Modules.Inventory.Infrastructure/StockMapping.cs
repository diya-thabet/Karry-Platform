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
        receipt.HasIndex(r => new { r.TenantId, r.WarehouseId, r.PostedAt });
        receipt.Ignore(r => r.Number);
        receipt.Ignore(r => r.Total);
        receipt.Ignore(r => r.DomainEvents);
        receipt.Ignore(r => r.AggregateKey);
    }

    /// <summary>One JSON document, written once; decimals stay exact in <c>jsonb</c>.</summary>
    private static ValueConverter<T, string> Converter<T>() => new(value => Write(value), json => Read<T>(json));

    private static ValueComparer<T> Comparer<T>() => new(
        (a, b) => Write(a!) == Write(b!), value => Write(value).GetHashCode(StringComparison.Ordinal), value => Read<T>(Write(value)));

    private static string Write<T>(T value) => JsonSerializer.Serialize(value);

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException("An empty stock document.");
}
