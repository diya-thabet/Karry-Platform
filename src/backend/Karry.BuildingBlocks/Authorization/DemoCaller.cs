using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.BuildingBlocks.Authorization;

/// <summary>
/// The caller of the demo seeders (<c>seed-demo</c>, local and demo environments only): a scope acting in a tenant as a
/// Tenant Admin with the role's default permissions and field access, so demo data goes through the same operations as
/// the API and lands in the company's ledger as the seed's.
/// </summary>
public static class DemoCaller
{
    public const string Actor = "seed-demo";

    public static void ActAsTenantAdmin(IServiceProvider scope, TenantId tenant)
    {
        scope.GetRequiredService<ITenantContext>().Set(tenant);
        var catalog = scope.GetRequiredService<AuthorizationCatalog>();
        var admin = new AccessAssignment(DefaultRoles.TenantAdmin, catalog.DefaultPermissionsOf(DefaultRoles.TenantAdmin), new Dictionary<string, FieldAccess>());
        scope.GetRequiredService<ICallerAccess>().Set(CallerAccess.From(catalog, [admin]), Actor, signedInAt: null);
    }
}
