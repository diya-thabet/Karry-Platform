using Karry.BuildingBlocks.Modules;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Infrastructure;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Api;

/// <summary>
/// Maintenance (ADR-0055): in the plans that include it (Professional and up). Routes under <c>/api/v1/maintenance</c>.
/// </summary>
public sealed class MaintenanceModule : IModule
{
    public string Name => "maintenance";

    public IReadOnlyList<PermissionDefinition> Permissions => MaintenancePermissions.All;

    public IReadOnlyList<SensitiveFieldDefinition> SensitiveFields => MaintenancePermissions.SensitiveFields;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddMaintenanceInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ComponentEndpoints.Map(endpoints);
        LibraryEndpoints.Map(endpoints);
        InstallationEndpoints.Map(endpoints);
        AlertEndpoints.Map(endpoints);
        DowntimeEndpoints.Map(endpoints);
        KpiEndpoints.Map(endpoints);
        GroupingEndpoints.Map(endpoints);
        TrajectoryEndpoints.Map(endpoints);
        OutlookEndpoints.Map(endpoints);
        PreviewEndpoints.Map(endpoints);
        WorkOrderEndpoints.Map(endpoints);
        PlanEndpoints.Map(endpoints);
    }
}
