using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class SignedIssueStore(InventoryDbContext db) : ISignedIssueStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<SignedIssue?> FindAsync(SignedIssueId id, CancellationToken cancellationToken) =>
        db.SignedIssues.AsNoTracking().SingleOrDefaultAsync(issue => issue.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SignedUnposted>> UnpostedAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await Pairs(db.UnpostedIssues.AsNoTracking().Where(one => one.WarehouseId == store))
            .OrderBy(pair => pair.Unposted.Status).ThenByDescending(pair => pair.Unposted.OpenedAt)
            .Select(pair => new SignedUnposted(pair.Unposted, pair.Issue))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<SignedUnposted?> FindUnpostedAsync(SignedIssueId id, CancellationToken cancellationToken) =>
        await Pairs(db.UnpostedIssues.Where(one => one.Id == id)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) is { } pair ? new SignedUnposted(pair.Unposted, pair.Issue) : null;

    public void Add(SignedIssue issue) => db.SignedIssues.Add(issue);

    public void Add(UnpostedIssue unposted) => db.UnpostedIssues.Add(unposted);

    private IQueryable<Pair> Pairs(IQueryable<UnpostedIssue> waiting) =>
        waiting.Join(db.SignedIssues, unposted => unposted.Id, issue => issue.Id, (unposted, issue) => new Pair { Unposted = unposted, Issue = issue });

    private sealed class Pair
    {
        public required UnpostedIssue Unposted { get; init; }

        public required SignedIssue Issue { get; init; }
    }
}
