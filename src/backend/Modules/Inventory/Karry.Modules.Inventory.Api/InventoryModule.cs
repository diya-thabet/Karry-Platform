using Karry.BuildingBlocks.Modules;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Infrastructure;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Api;

/// <summary>Inventory (ADR-0056): every plan keeps a store on each site. Routes under <c>/api/v1/inventory</c>.</summary>
public sealed class InventoryModule : IModule
{
    public string Name => "inventory";

    public IReadOnlyList<PermissionDefinition> Permissions => InventoryPermissions.All;

    public IReadOnlyList<SensitiveFieldDefinition> SensitiveFields => InventoryPermissions.SensitiveFields;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddInventoryInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        WarehouseEndpoints.Map(endpoints);
        ItemEndpoints.Map(endpoints);
        StockEndpoints.Map(endpoints);
        OpeningEndpoints.Map(endpoints);
        BinEndpoints.Map(endpoints);
        BinMoveEndpoints.Map(endpoints);
        IssueEndpoints.Map(endpoints);
        ReturnEndpoints.Map(endpoints);
        WornPartsEndpoints.Map(endpoints);
        AdjustmentEndpoints.Map(endpoints);
        TransferEndpoints.Map(endpoints);
        UnpostedIssueEndpoints.Map(endpoints);
        SignedDeliveryEndpoints.Map(endpoints);
    }
}
