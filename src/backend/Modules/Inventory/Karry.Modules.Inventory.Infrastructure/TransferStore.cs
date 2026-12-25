using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class TransferStore(InventoryDbContext db) : ITransferStore
{
    public Task<StockTransfer?> FindAsync(StockTransferId id, CancellationToken cancellationToken) =>
        db.Transfers.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockTransfer>> OfStoreAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Transfers.AsNoTracking().Where(t => t.FromId == store || t.ToId == store)
            .OrderByDescending(t => t.PreparedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken) =>
        (await db.Transfers.Where(t => t.Year == year).MaxAsync(t => (int?)t.Sequence, cancellationToken).ConfigureAwait(false) ?? 0) + 1;

    public async Task<IReadOnlyList<PieceOnRoad>> OnRoadAsync(StockItemId item, CancellationToken cancellationToken)
    {
        // Tracked: what is saved, and what this posting added and has not saved yet.
        await db.Transit.Where(e => e.ItemId == item && e.Serial != null).LoadAsync(cancellationToken).ConfigureAwait(false);
        return [.. db.Transit.Local.Where(e => e.ItemId == item && e.Serial is not null)
            .GroupBy(e => new PieceOnRoad(e.Serial!, e.TransferId))
            .Where(piece => piece.Sum(e => e.Quantity) > 0)
            .Select(piece => piece.Key)];
    }

    public void Add(StockTransfer transfer) => db.Transfers.Add(transfer);

    public void Add(TransitEntry entry) => db.Transit.Add(entry);
}

/// <summary>The tables of the transfers (ADR-0060).</summary>
internal static class TransferMapping
{
    public static void MapTransfer(EntityTypeBuilder<StockTransfer> transfer)
    {
        transfer.ToTable("stock_transfers", table => table.HasCheckConstraint("ck_stock_transfers_stores", "from_id <> to_id"));
        transfer.HasKey(t => t.Id);
        transfer.Property(t => t.Id).HasConversion(id => id.Value, value => new StockTransferId(value)).ValueGeneratedNever();
        transfer.Property(t => t.FromId).HasConversion(id => id.Value, value => new WarehouseId(value));
        transfer.Property(t => t.ToId).HasConversion(id => id.Value, value => new WarehouseId(value));
        transfer.Property(t => t.Currency).HasMaxLength(3);
        transfer.Property(t => t.Status).HasConversion<int>();
        transfer.Property(t => t.Header).HasColumnType("jsonb").HasConversion(StockMapping.Converter<TransferHeader>(), StockMapping.Comparer<TransferHeader>());
        transfer.Property(t => t.Lines).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<TransferLine>>(), StockMapping.Comparer<IReadOnlyList<TransferLine>>());
        transfer.Property(t => t.Arrival).HasColumnType("jsonb").HasConversion(StockMapping.Converter<TransferArrival>()!, StockMapping.Comparer<TransferArrival>()!);
        transfer.Property(t => t.Settlements).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<SettledDifference>>(), StockMapping.Comparer<IReadOnlyList<SettledDifference>>());
        transfer.HasIndex(t => new { t.TenantId, t.Year, t.Sequence }).IsUnique();
        transfer.HasIndex(t => new { t.TenantId, t.FromId, t.Status });
        transfer.HasIndex(t => new { t.TenantId, t.ToId, t.Status });
        transfer.Ignore(t => t.Number);
        transfer.Ignore(t => t.Total);
        transfer.Ignore(t => t.DomainEvents);
        transfer.Ignore(t => t.AggregateKey);
    }

    public static void MapTransit(EntityTypeBuilder<TransitEntry> entry)
    {
        entry.ToTable("transit_entries");
        entry.HasKey(e => e.Id);
        entry.Property(e => e.Id).ValueGeneratedNever();
        entry.Property(e => e.TransferId).HasConversion(id => id.Value, value => new StockTransferId(value));
        entry.Property(e => e.ItemId).HasConversion(id => id.Value, value => new StockItemId(value));
        entry.Property(e => e.Quantity).HasPrecision(18, 3);
        entry.Property(e => e.Value).HasPrecision(18, 4);
        entry.Property(e => e.Lot).HasMaxLength(Batch.MaxLength);
        entry.Property(e => e.Serial).HasMaxLength(Batch.MaxLength);
        entry.HasOne<StockTransfer>().WithMany().HasForeignKey(e => e.TransferId).OnDelete(DeleteBehavior.Restrict);
        entry.HasIndex(e => new { e.TenantId, e.TransferId, e.Line });
        entry.HasIndex(e => new { e.TenantId, e.ItemId, e.Serial });
    }
}
