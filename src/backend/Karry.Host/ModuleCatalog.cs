using Karry.BuildingBlocks.Modules;
using Karry.Modules.Assets.Api;
using Karry.Modules.Billing.Api;
using Karry.Modules.Documents.Api;
using Karry.Modules.FieldOps.Api;
using Karry.Modules.Flags.Api;
using Karry.Modules.Fuel.Api;
using Karry.Modules.Identity.Api;
using Karry.Modules.Imports.Api;
using Karry.Modules.Integrity.Api;
using Karry.Modules.Inventory.Api;
using Karry.Modules.Maintenance.Api;
using Karry.Modules.Materials.Api;
using Karry.Modules.Notifications.Api;
using Karry.Modules.Organization.Api;
using Karry.Modules.Sales.Api;
using Karry.Modules.Sync.Api;
using Karry.Modules.Tenancy.Api;
using Karry.Modules.Trust.Api;
using Karry.Modules.Verification.Api;
using Karry.Modules.Weighbridge.Api;

namespace Karry.Host;

/// <summary>
/// The modules this host runs. Add a module here after generating it with <c>tools/new-module.sh</c>.
/// </summary>
internal static class ModuleCatalog
{
    public static IReadOnlyList<IModule> All { get; } =
    [
        new TenancyModule(),
        new IdentityModule(),
        new TrustModule(),
        new BillingModule(),
        new FlagsModule(),
        new OrganizationModule(),
        new InventoryModule(),
        new MaintenanceModule(),
        new MaterialsModule(),
        new SalesModule(),
        new WeighbridgeModule(),
        new FuelModule(),
        new AssetsModule(),
        new ImportsModule(),
        new SyncModule(),
        new FieldOpsModule(),
        new IntegrityModule(),
        new VerificationModule(),
        new NotificationsModule(),
        new DocumentsModule(),
    ];
}
