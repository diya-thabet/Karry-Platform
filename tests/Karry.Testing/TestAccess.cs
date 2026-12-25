using Karry.BuildingBlocks.Authorization;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Testing;

/// <summary>
/// For hosts under test without the Identity module: every caller holds one default role tenant-wide, with
/// the permissions the modules declare for it. Identity's own tests use real users instead.
/// </summary>
public static class TestAccess
{
    public static IServiceCollection TreatEveryoneAs(this IServiceCollection services, string role) =>
        services.TreatEveryoneAs(role, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// As above, except the token subjects in <paramref name="bySubject"/>, who hold their own default role, on the site
    /// <paramref name="siteOf"/> gives them.
    /// </summary>
    public static IServiceCollection TreatEveryoneAs(
        this IServiceCollection services, string role, IReadOnlyDictionary<string, string> bySubject, IReadOnlyDictionary<string, Guid>? siteOf = null) =>
        services.TreatEveryoneAs(new TestRoles(role) { BySubject = bySubject, SiteOf = siteOf ?? new Dictionary<string, Guid>() });

    public static IServiceCollection TreatEveryoneAs(this IServiceCollection services, TestRoles roles)
    {
        services.RemoveAll<IAccessResolver>();
        services.AddSingleton<IAccessResolver>(sp => new DefaultRoleResolver(sp.GetRequiredService<AuthorizationCatalog>(), roles));
        return services;
    }

    private sealed class DefaultRoleResolver(AuthorizationCatalog catalog, TestRoles roles) : IAccessResolver
    {
        public ValueTask<IReadOnlyList<AccessAssignment>> AssignmentsAsync(TenantId tenant, string subject, CancellationToken cancellationToken)
        {
            var held = roles.BySubject.GetValueOrDefault(subject, roles.Everyone);
            List<AccessAssignment> assignments = [Assignment(held, roles.SiteOf.TryGetValue(subject, out var site) ? site : null)];
            if (roles.AlsoTenantWide.TryGetValue(subject, out var second))
            {
                assignments.Add(Assignment(second, null));
            }

            return ValueTask.FromResult<IReadOnlyList<AccessAssignment>>(assignments);
        }

        private AccessAssignment Assignment(string held, Guid? site) =>
            new(held, catalog.DefaultPermissionsOf(held),
                catalog.SensitiveFields.ToDictionary(f => f.Code, f => f.DefaultFor(held), StringComparer.Ordinal), site);
    }
}
