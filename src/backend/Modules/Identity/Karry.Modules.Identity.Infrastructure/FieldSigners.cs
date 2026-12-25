using Karry.Modules.Identity.Contracts;
using Karry.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>The tablet's unlock rule (<see cref="IdentitySync"/>) applied to one signer; row-level security keeps it in the company.</summary>
internal sealed class FieldSigners(IdentityDbContext db) : IFieldSigners
{
    public async Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken)
    {
        var id = new UserId(userId);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, cancellationToken).ConfigureAwait(false);
        return user is null ? new FieldSignerRefusal(FieldSignerRefusals.Unknown) : AccountRefusal(user) ?? SiteRefusal(user, siteId);
    }

    /// <summary>The account itself cannot sign: not a field user, deactivated, or not active yet.</summary>
    private static FieldSignerRefusal? AccountRefusal(UserAccount user) => user switch
    {
        { Kind: not UserKind.Field } or { EmployeeId: null } => new FieldSignerRefusal(FieldSignerRefusals.NotFieldUser),
        { Status: UserStatus.Deactivated } => new FieldSignerRefusal(FieldSignerRefusals.Deactivated, user.DeactivatedAt),
        { Status: not UserStatus.Active } => new FieldSignerRefusal(FieldSignerRefusals.Inactive),
        _ => null,
    };

    private static FieldSignerRefusal? SiteRefusal(UserAccount user, Guid siteId) =>
        user.Roles.Any(r => r.SiteId is null || r.SiteId == siteId) ? null : new FieldSignerRefusal(FieldSignerRefusals.NotOnSite);
}
