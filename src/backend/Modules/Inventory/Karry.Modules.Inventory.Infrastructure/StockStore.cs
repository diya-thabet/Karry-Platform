using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class StockStore(InventoryDbContext db, ITenantContext tenant) : IStockStore
{
    public async Task<Result<T>> PostingAsync<T>(Func<Task<Result<T>>> post, CancellationToken cancellationToken)
    {
        // Inside a transaction already (a sync upload, P5.4) the posting is part of it, and it is committed there.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        // One lock for the company's postings: balances and receipt numbers are read after it is held, and one lock
        // cannot deadlock with itself.
        var company = tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");
        var key = $"inventory.stock:{company.Value}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken).ConfigureAwait(false);
        var result = await post().ConfigureAwait(false);
        if (result.IsSuccess && transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<IReadOnlyList<StockLot>> LotsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Lots.Where(l => l.WarehouseId == store).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockSerial>> SerialsInAsync(WarehouseId store, IReadOnlyCollection<string> serials, CancellationToken cancellationToken) =>
        await db.Serials.Where(s => s.WarehouseId == store && serials.Contains(s.Serial)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockSerial>> SerialsAsync(StockItemId item, CancellationToken cancellationToken) =>
        await db.Serials.AsNoTracking().Where(s => s.ItemId == item).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<OpeningBalance>> OpeningsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Openings.Where(o => o.WarehouseId == store).OrderByDescending(o => o.SubmittedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<OpeningBalance?> FindOpeningAsync(OpeningBalanceId id, CancellationToken cancellationToken) =>
        db.Openings.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public void Add(OpeningBalance opening) => db.Openings.Add(opening);

    public async Task<IReadOnlyList<StockPlacement>> PlacementsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Placements.Where(p => p.WarehouseId == store).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(StockPlacement placement) => db.Placements.Add(placement);

    public void Add(StockLot lot) => db.Lots.Add(lot);

    public void Add(StockSerial serial) => db.Serials.Add(serial);

    public void Remove(StockSerial serial) => db.Serials.Remove(serial);

    public async Task<IReadOnlyList<StockBalance>> BalancesAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Balances.Where(b => b.WarehouseId == store).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<GoodsReceipt>> ReceiptsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Receipts.AsNoTracking().Where(r => r.WarehouseId == store)
            .OrderByDescending(r => r.PostedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<GoodsReceipt?> FindReceiptAsync(GoodsReceiptId id, CancellationToken cancellationToken) =>
        db.Receipts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken) =>
        (await db.Receipts.Where(r => r.Year == year).MaxAsync(r => (int?)r.Sequence, cancellationToken).ConfigureAwait(false) ?? 0) + 1;

    public async Task<IReadOnlyList<StockIssue>> IssuesAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Issues.AsNoTracking().Where(i => i.WarehouseId == store).OrderByDescending(i => i.IssuedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<StockIssue?> FindIssueAsync(StockIssueId id, CancellationToken cancellationToken) =>
        db.Issues.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockReturn>> ReturnsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Returns.AsNoTracking().Where(r => r.WarehouseId == store).OrderByDescending(r => r.ReturnedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockReturn>> ReturnsOfAsync(StockIssueId issue, CancellationToken cancellationToken) =>
        await db.Returns.AsNoTracking().Where(r => r.IssueId == issue).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(StockReturn returned) => db.Returns.Add(returned);

    public async Task<IReadOnlyList<WornParts>> WornPartsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Worn.AsNoTracking().Where(w => w.WarehouseId == store).OrderByDescending(w => w.TakenAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(WornParts worn) => db.Worn.Add(worn);

    public async Task<IReadOnlyList<StockAdjustment>> AdjustmentsAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Adjustments.AsNoTracking().Where(a => a.WarehouseId == store).OrderByDescending(a => a.SubmittedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<StockAdjustment?> FindAdjustmentAsync(StockAdjustmentId id, CancellationToken cancellationToken) =>
        db.Adjustments.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);

    public void Add(StockAdjustment adjustment) => db.Adjustments.Add(adjustment);

    public void Forget() => db.ChangeTracker.Clear();

    public void Add(StockIssue issue) => db.Issues.Add(issue);

    public void Add(GoodsReceipt receipt) => db.Receipts.Add(receipt);

    public void Add(StockEntry entry) => db.Entries.Add(entry);

    public void Add(StockBalance balance) => db.Balances.Add(balance);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => db.TrySaveAsync(cancellationToken);
}
