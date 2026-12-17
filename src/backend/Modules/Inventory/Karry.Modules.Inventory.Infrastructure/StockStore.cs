using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class StockStore(InventoryDbContext db) : IStockStore
{
    public async Task<Result<T>> PostingAsync<T>(Func<Task<Result<T>>> post, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // One lock for the company's postings: balances and receipt numbers are read after it is held, and one lock
        // cannot deadlock with itself.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('inventory.stock:' || current_setting('app.tenant_id', true), 0))", cancellationToken).ConfigureAwait(false);
        var result = await post().ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<IReadOnlyList<StockBalance>> BalancesAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Balances.Where(b => b.WarehouseId == store).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<GoodsReceipt>> ReceiptsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Receipts.AsNoTracking().Where(r => r.WarehouseId == store)
            .OrderByDescending(r => r.PostedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<GoodsReceipt?> FindReceiptAsync(GoodsReceiptId id, CancellationToken cancellationToken) =>
        db.Receipts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken) =>
        (await db.Receipts.Where(r => r.Year == year).MaxAsync(r => (int?)r.Sequence, cancellationToken).ConfigureAwait(false) ?? 0) + 1;

    public void Add(GoodsReceipt receipt) => db.Receipts.Add(receipt);

    public void Add(StockEntry entry) => db.Entries.Add(entry);

    public void Add(StockBalance balance) => db.Balances.Add(balance);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => db.TrySaveAsync(cancellationToken);
}
