using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// A reversal as the weighbridge desk keeps it (<c>@karry/offline</c> <c>ReversalRow</c>): the original ticket, where it
/// stands (<c>pending</c>, <c>effective</c>, <c>declined</c>) and why it was declined.
/// </summary>
public sealed record ReversalSyncRow(Guid Id, Guid TicketId, string Status)
{
    public string? DeclineReason { get; init; }
}

/// <summary>
/// The site's reversals of the last <see cref="Days"/> days, whole at every pull, for a weighbridge desk only (P3.6,
/// ADR-0051 §3): the desk learns a controller's decision on what it signed, and offers a corrected ticket once a reversal
/// is effective. A field tablet gets nothing.
/// </summary>
internal sealed class ReversalsSync(WeighbridgeDbContext db, TimeProvider clock) : ISyncSource
{
    /// <summary>Longer than the desk keeps its recent tickets; an older decision is in the portal.</summary>
    public const int Days = 30;

    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Weighbridge)
        {
            return [];
        }

        var from = clock.GetUtcNow().AddDays(-Days);
        var reversals = await db.Reversals.AsNoTracking()
            .Where(r => r.SiteId == scope.SiteId && r.RequestedAt >= from)
            .OrderBy(r => r.RequestedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [new SyncDelta("reversals", [.. reversals.Select(Row)], [], Replace: true)];
    }

    private static ReversalSyncRow Row(TicketReversal reversal) =>
        new(reversal.Id.Value, reversal.TicketId.Value, reversal.Status.ToString().ToLowerInvariant()) { DeclineReason = reversal.DeclineReason };
}
