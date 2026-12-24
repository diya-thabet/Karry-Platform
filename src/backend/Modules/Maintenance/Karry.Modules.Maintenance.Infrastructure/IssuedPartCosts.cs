using Karry.Modules.Maintenance.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class IssuedPartCosts(MaintenanceDbContext db) : IIssuedPartCosts
{
    public async Task<IReadOnlyDictionary<Guid, decimal>> OfIssuesAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken cancellationToken) =>
        await db.PartIssues.AsNoTracking().Where(issue => issueIds.Contains(issue.Id))
            .ToDictionaryAsync(issue => issue.Id, issue => issue.Amount, cancellationToken).ConfigureAwait(false);
}
