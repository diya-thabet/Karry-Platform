using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Documents.Api;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Documents.Tests;

/// <summary>Who reads a report: a role on a site, with what that role may see of the sensitive fields.</summary>
internal static class ReportReaders
{
    /// <summary>The sensitive field of the probe module.</summary>
    public const string FuelCost = "probe.fuel.cost";

    /// <summary>A reader holding <paramref name="role"/> on <paramref name="site"/> (or company-wide), with the role's default field access.</summary>
    public static ICallerAccess Reader(string role, Guid? site)
    {
        var catalog = AuthorizationCatalog.From([new DocumentsModule(), new Probe()]);
        var permissions = catalog.Permissions.Where(p => p.DefaultRoles.Contains(role)).Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        var fields = catalog.SensitiveFields.ToDictionary(f => f.Code, f => f.Defaults.GetValueOrDefault(role, f.Fallback), StringComparer.Ordinal);
        return new Holder(CallerAccess.From(catalog, [new AccessAssignment(role, permissions, fields, site)]));
    }

    private sealed class Holder(CallerAccess access) : ICallerAccess
    {
        public CallerAccess Current { get; private set; } = access;

        public string? Subject => "reader-1";

        public DateTimeOffset? SignedInAt => null;

        public void Set(CallerAccess access, string? subject, DateTimeOffset? signedInAt) => Current = access;
    }

    /// <summary>A module declaring a sensitive field (as a fuel cost would be): read by managers, hidden from field roles.</summary>
    private sealed class Probe : IModule
    {
        public string Name => "probe";

        public IReadOnlyList<PermissionDefinition> Permissions => [];

        public IReadOnlyList<SensitiveFieldDefinition> SensitiveFields =>
            [new(FuelCost, new Dictionary<string, FieldAccess> { [Roles.SiteManager] = FieldAccess.Read, [Roles.Operator] = FieldAccess.Hidden })];

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }

        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
        }
    }
}
