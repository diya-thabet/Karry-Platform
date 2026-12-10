using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

internal sealed class NumberingStore(WeighbridgeDbContext db, ITenantContext tenant) : INumberingStore
{
    public async Task<Result<NumberBlock>> ReserveAsync(Guid siteId, Func<SiteTicketCounter, Result<NumberBlock>> reserve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reserve);
        var company = tenant.Current?.Value ?? throw new InvalidOperationException("Numbering needs a tenant.");

        // Its own transaction, unless a sync upload's is joined (a provisional ticket renumbered on sync): then that one's.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        // The site's counter, created at 1 the first time, then locked: two desks never get the same range.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO weighbridge.site_ticket_counters (tenant_id, site_id, next) VALUES ({company}, {siteId}, 1) ON CONFLICT DO NOTHING",
            cancellationToken).ConfigureAwait(false);
        var counter = await db.Counters
            .FromSqlInterpolated($"SELECT * FROM weighbridge.site_ticket_counters WHERE tenant_id = {company} AND site_id = {siteId} FOR UPDATE")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var block = reserve(counter);
        if (!block.IsSuccess)
        {
            await (transaction?.RollbackAsync(cancellationToken) ?? Task.CompletedTask).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            return block;
        }

        db.Blocks.Add(block.Value);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the counter, the block, its outbox and ledger rows
        await (transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask).ConfigureAwait(false);
        return block;
    }

    public Task<NumberingSettings?> SettingsAsync(CancellationToken cancellationToken) => db.NumberingSettings.SingleOrDefaultAsync(cancellationToken);

    public Task<NumberBlock?> FindBlockAsync(NumberBlockId id, CancellationToken cancellationToken) => db.Blocks.SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<IReadOnlyList<NumberBlock>> BlocksAsync(BlockFilter filter, bool includeClosed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var blocks = db.Blocks.AsNoTracking();
        if (filter.SiteId is { } site)
        {
            blocks = blocks.Where(b => b.SiteId == site);
        }

        if (filter.DeviceId is { } device)
        {
            blocks = blocks.Where(b => b.DeviceId == device);
        }

        if (!includeClosed)
        {
            blocks = blocks.Where(b => b.Status == NumberBlockStatus.Open);
        }

        return await blocks.OrderByDescending(b => b.First).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TrySaveAsync(object changed, CancellationToken cancellationToken)
    {
        db.AddIfNew(changed);
        return db.TrySaveChangesAsync(cancellationToken);
    }
}
