using Karry.Modules.Inventory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>What was issued to a work order less what came back of the same issue: a piece issued again is out again.</summary>
internal sealed class IssuedPieces(InventoryDbContext db) : IIssuedPieces
{
    public async Task<IReadOnlyList<IssuedPiece>> OfWorkOrderAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var issues = await db.Issues.AsNoTracking().Where(issue => issue.WorkOrderId == workOrderId).OrderBy(issue => issue.IssuedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = issues.Select(issue => issue.Id).ToList();
        var returns = await db.Returns.AsNoTracking().Where(back => ids.Contains(back.IssueId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var returned = returns.SelectMany(back => back.Lines.SelectMany(line => line.Serials.Select(serial => (back.IssueId, line.ItemId, serial)))).ToHashSet();
        return
        [
            .. from issue in issues
               from line in issue.Lines
               from serial in line.Serials
               where !returned.Contains((issue.Id, line.ItemId, serial))
               select new IssuedPiece(line.ItemCode, serial),
        ];
    }
}
