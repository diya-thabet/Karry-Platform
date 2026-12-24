using System.Linq.Expressions;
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
        modelBuilder.Entity<StockIssue>(MapIssue);
        modelBuilder.Entity<SignedIssue>(SignedIssueMapping.MapSigned);
        modelBuilder.Entity<UnpostedIssue>(SignedIssueMapping.MapUnposted);
        modelBuilder.Entity<SignedDelivery>(SignedDeliveryMapping.MapSigned);
        modelBuilder.Entity<WaitingDelivery>(SignedDeliveryMapping.MapWaiting);
        modelBuilder.Entity<StockReturn>(MapReturn);
        modelBuilder.Entity<WornParts>(MapWorn);
        modelBuilder.Entity<StockAdjustment>(MapAdjustment);
        modelBuilder.Entity<StockTransfer>(TransferMapping.MapTransfer);
        modelBuilder.Entity<TransitEntry>(TransferMapping.MapTransit);
        modelBuilder.Entity<Bin>(MapBin);
        modelBuilder.Entity<BinMove>(MapBinMove);
        modelBuilder.Entity<StockPlacement>(MapPlacement);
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
        entry.Property(e => e.BinId);
        entry.HasIndex(e => new { e.TenantId, e.WarehouseId, e.ItemId, e.PostedAt });
        entry.HasIndex(e => new { e.TenantId, e.WarehouseId, e.PostedAt });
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
        receipt.Property(r => r.SignedDeliveryId).HasConversion(id => id!.Value.Value, value => new SignedDeliveryId(value));
        receipt.HasIndex(r => new { r.TenantId, r.SignedDeliveryId }).IsUnique();
        receipt.HasOne<SignedDelivery>().WithMany().HasForeignKey(r => r.SignedDeliveryId).OnDelete(DeleteBehavior.Restrict);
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

    private static void MapIssue(EntityTypeBuilder<StockIssue> issue)
    {
        issue.ToTable("stock_issues");
        issue.HasKey(i => i.Id);
        issue.Property(i => i.Id).HasConversion(id => id.Value, value => new StockIssueId(value)).ValueGeneratedNever();
        issue.Property(i => i.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        issue.Property(i => i.Currency).HasMaxLength(3);
        issue.Property(i => i.Reason).HasMaxLength(IssueTarget.ReasonMaxLength);
        issue.Property(i => i.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<IssueLine>>(), Comparer<IReadOnlyList<IssueLine>>());
        issue.HasIndex(i => new { i.TenantId, i.WarehouseId, i.IssuedAt });
        issue.HasIndex(i => new { i.TenantId, i.WorkOrderId });
        issue.Property(i => i.SignedIssueId).HasConversion(id => id!.Value.Value, value => new SignedIssueId(value));
        issue.HasIndex(i => new { i.TenantId, i.SignedIssueId }).IsUnique();
        issue.HasOne<SignedIssue>().WithMany().HasForeignKey(i => i.SignedIssueId).OnDelete(DeleteBehavior.Restrict);
        issue.Ignore(i => i.Total);
        issue.Ignore(i => i.DomainEvents);
        issue.Ignore(i => i.AggregateKey);
    }

    private static void MapReturn(EntityTypeBuilder<StockReturn> returned)
    {
        returned.ToTable("stock_returns");
        returned.HasKey(r => r.Id);
        returned.Property(r => r.Id).HasConversion(id => id.Value, value => new StockReturnId(value)).ValueGeneratedNever();
        returned.Property(r => r.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        returned.Property(r => r.IssueId).HasConversion(id => id.Value, value => new StockIssueId(value));
        returned.Property(r => r.Currency).HasMaxLength(3);
        returned.Property(r => r.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<ReturnLine>>(), Comparer<IReadOnlyList<ReturnLine>>());
        returned.HasOne<StockIssue>().WithMany().HasForeignKey(r => r.IssueId).OnDelete(DeleteBehavior.Restrict);
        returned.HasIndex(r => new { r.TenantId, r.WarehouseId, r.ReturnedAt });
        returned.HasIndex(r => new { r.TenantId, r.IssueId });
        returned.Ignore(r => r.Total);
        returned.Ignore(r => r.DomainEvents);
        returned.Ignore(r => r.AggregateKey);
    }

    private static void MapWorn(EntityTypeBuilder<WornParts> worn)
    {
        worn.ToTable("worn_parts");
        worn.HasKey(w => w.Id);
        worn.Property(w => w.Id).HasConversion(id => id.Value, value => new WornPartsId(value)).ValueGeneratedNever();
        worn.Property(w => w.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        worn.Property(w => w.Currency).HasMaxLength(3);
        worn.Property(w => w.Note).HasMaxLength(WornOrigin.NoteMaxLength);
        worn.Property(w => w.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<WornLine>>(), Comparer<IReadOnlyList<WornLine>>());
        worn.HasIndex(w => new { w.TenantId, w.WarehouseId, w.TakenAt });
        worn.Ignore(w => w.DomainEvents);
        worn.Ignore(w => w.AggregateKey);
    }

    private static void MapAdjustment(EntityTypeBuilder<StockAdjustment> adjustment)
    {
        adjustment.ToTable("stock_adjustments");
        adjustment.HasKey(a => a.Id);
        adjustment.Property(a => a.Id).HasConversion(id => id.Value, value => new StockAdjustmentId(value)).ValueGeneratedNever();
        adjustment.Property(a => a.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        adjustment.Property(a => a.Currency).HasMaxLength(3);
        adjustment.Property(a => a.Status).HasConversion<int>();
        adjustment.Property(a => a.Reason).HasMaxLength(StockAdjustment.ReasonMaxLength);
        adjustment.Property(a => a.RejectedFor).HasMaxLength(StockAdjustment.ReasonMaxLength);
        adjustment.Property(a => a.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<AdjustmentLine>>(), Comparer<IReadOnlyList<AdjustmentLine>>());
        adjustment.HasIndex(a => new { a.TenantId, a.WarehouseId, a.SubmittedAt });
        adjustment.Ignore(a => a.Total);
        adjustment.Ignore(a => a.DomainEvents);
        adjustment.Ignore(a => a.AggregateKey);
    }

    private static void MapBin(EntityTypeBuilder<Bin> bin)
    {
        bin.ToTable("bins");
        bin.HasKey(b => b.Id);
        bin.Property(b => b.Id).HasConversion(id => id.Value, value => new BinId(value)).ValueGeneratedNever();
        bin.Property(b => b.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        bin.Property(b => b.Code).HasMaxLength(Bin.CodeMaxLength);
        bin.Property(b => b.Name).HasMaxLength(Bin.NameMaxLength);
        bin.Property(b => b.Status).HasConversion<int>();
        bin.HasIndex(b => new { b.TenantId, b.WarehouseId, b.Code }).IsUnique();
        bin.Ignore(b => b.DomainEvents);
        bin.Ignore(b => b.AggregateKey);
    }

    private static void MapBinMove(EntityTypeBuilder<BinMove> move)
    {
        move.ToTable("bin_moves");
        move.HasKey(m => m.Id);
        move.Property(m => m.Id).HasConversion(id => id.Value, value => new BinMoveId(value)).ValueGeneratedNever();
        move.Property(m => m.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        move.Property(m => m.Lines).HasColumnType("jsonb").HasConversion(Converter<IReadOnlyList<BinMoveLine>>(), Comparer<IReadOnlyList<BinMoveLine>>());
        move.HasIndex(m => new { m.TenantId, m.WarehouseId, m.MovedAt });
        move.Ignore(m => m.DomainEvents);
        move.Ignore(m => m.AggregateKey);
    }

    private static void MapPlacement(EntityTypeBuilder<StockPlacement> placement)
    {
        Held(placement, ("stock_placements", "ck_stock_placements_quantity"), p => p.Lot, p => p.Quantity);
        placement.HasKey(p => p.Id);
        placement.Property(p => p.Id).ValueGeneratedNever();
        placement.Property(p => p.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        placement.Property(p => p.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        placement.Property(p => p.BinId).HasConversion(id => id.Value, value => new BinId(value));
        placement.HasIndex(p => new { p.TenantId, p.WarehouseId, p.ItemId, p.BinId, p.Lot }).IsUnique();
    }

    private static void MapLot(EntityTypeBuilder<StockLot> lot)
    {
        Held(lot, ("stock_lots", "ck_stock_lots_quantity"), l => l.Lot, l => l.Quantity);
        lot.HasKey(l => l.Id);
        lot.Property(l => l.Id).ValueGeneratedNever();
        lot.Property(l => l.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        lot.Property(l => l.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        lot.HasIndex(l => new { l.TenantId, l.WarehouseId, l.ItemId, l.Lot }).IsUnique();
    }

    /// <summary>What a lot and a placement share: a table that never goes below zero, a lot number and a quantity.</summary>
    private static void Held<T>(EntityTypeBuilder<T> held, (string Table, string Check) names, Expression<Func<T, string>> lot, Expression<Func<T, decimal>> quantity)
        where T : class
    {
        held.ToTable(names.Table, table => table.HasCheckConstraint(names.Check, "quantity >= 0"));
        held.Property(lot).HasMaxLength(Batch.MaxLength);
        held.Property(quantity).HasPrecision(18, 3);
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
    internal static ValueConverter<T, string> Converter<T>() => new(value => Write(value), json => Read<T>(json));

    internal static ValueComparer<T> Comparer<T>() => new(
        (a, b) => Write(a!) == Write(b!), value => Write(value).GetHashCode(StringComparison.Ordinal), value => Read<T>(Write(value)));

    private static string Write<T>(T value) => JsonSerializer.Serialize(value);

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException("An empty stock document.");
}
