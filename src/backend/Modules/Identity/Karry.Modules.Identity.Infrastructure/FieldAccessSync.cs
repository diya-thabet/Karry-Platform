using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>
/// What a field user may read on the desk's site (<c>@karry/offline</c> <c>FieldAccessRow</c>): the sensitive fields
/// their roles there show at <see cref="FieldAccess.Read"/> or above, e.g. <c>sales.prices.unit-price</c>.
/// </summary>
public sealed record FieldAccessSyncRow
{
    public required Guid Id { get; init; }

    public IReadOnlyList<string> Reads { get; init; } = [];
}

/// <summary>
/// For a weighbridge desk only (P3.5, ADR-0045 §10): per field user who may unlock it, the sensitive fields they read
/// there, so the desk shows a unit price only to whom the server would. Sent whole at every pull: a role or a company's
/// field levels may change without the user changing, and a level withdrawn must not linger on the desk.
/// </summary>
internal sealed class FieldAccessSync(IdentityDbContext db, RoleDirectory directory) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Weighbridge)
        {
            return [];
        }

        var users = await db.Users.AsNoTracking()
            .Where(u => u.Kind == UserKind.Field && u.Status == UserStatus.Active && u.EmployeeId != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var onSite = users.Where(u => TabletUsers.OnSite(u, scope.SiteId)).OrderBy(u => u.EmployeeId, StringComparer.Ordinal);
        return [new SyncDelta("fieldAccess", [.. onSite.Select(u => Row(u, roles, scope.SiteId))], [], Replace: true)];
    }

    private FieldAccessSyncRow Row(UserAccount user, TenantRoles roles, Guid siteId)
    {
        var access = CallerAccess.From(directory.Catalog, roles.Of(user));
        var reads = directory.Catalog.SensitiveFields.Select(f => f.Code).Where(code => access.FieldAccessFor(code, siteId) >= FieldAccess.Read);
        return new() { Id = user.Id.Value, Reads = [.. reads.Order(StringComparer.Ordinal)] };
    }
}

/// <summary>Who may unlock a tablet of a site (ADR-0028 §4): an active field user with a role there or company-wide.</summary>
internal static class TabletUsers
{
    public static bool OnSite(UserAccount user, Guid siteId) =>
        user.Kind == UserKind.Field && user.Status == UserStatus.Active && user.EmployeeId is not null
        && user.Roles.Any(r => r.SiteId is null || r.SiteId == siteId);
}
