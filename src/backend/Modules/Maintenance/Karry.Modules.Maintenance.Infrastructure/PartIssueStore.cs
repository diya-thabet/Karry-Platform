using Karry.BuildingBlocks.Sync;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class PartIssueStore(MaintenanceDbContext db) : IPartIssueStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<bool> ExistsAsync(Guid issueId, CancellationToken cancellationToken) =>
        db.PartIssues.AnyAsync(i => i.Id == issueId, cancellationToken);

    public async Task AddAsync(PartIssue issue, CancellationToken cancellationToken)
    {
        db.PartIssues.Add(issue);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<Guid, PartsIssued>> OfOrdersAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken cancellationToken)
    {
        var issues = await db.PartIssues.AsNoTracking()
            .Where(i => i.WorkOrderId != null && workOrderIds.Contains(i.WorkOrderId.Value))
            .OrderBy(i => i.IssuedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return issues.GroupBy(i => i.WorkOrderId!.Value).ToDictionary(
            group => group.Key,
            group => new PartsIssued(group.First().Currency, group.Where(i => i.Currency == group.First().Currency).Sum(i => i.Amount)));
    }
}
