using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Inventory.Infrastructure;

public static class InventoryInfrastructure
{
    /// <summary>Storage and operations of the stores and items; needs Organization's <c>ISiteDirectory</c>, Tenancy's <c>ITenantDirectory</c>, Identity's <c>IUserNames</c> and the plan resolver.</summary>
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<InventoryDbContext>(connectionString);
        services.AddOutboxDispatcher<InventoryDbContext>(eventAssemblies: typeof(Domain.Warehouse).Assembly);
        services.AddScoped<IWarehouseStore, WarehouseStore>();
        services.AddScoped<WarehouseAccess>();
        services.AddScoped<WarehouseRegister>();
        services.AddScoped<IStoreKeeperStore, StoreKeeperStore>();
        services.AddScoped<KeeperPorts>();
        services.AddScoped<KeeperRegister>();
        services.AddScoped<IStockItemStore, StockItemStore>();
        services.AddScoped<ItemCatalog>();
        services.AddScoped<ItemLabels>();
        services.AddScoped<IStockStore, StockStore>();
        services.AddScoped<StockDirectory>();
        services.AddScoped<StockAccess>();
        services.AddScoped<IBinStore, BinStore>();
        services.AddScoped<BinPosting>();
        services.AddScoped<BinRegister>();
        services.AddScoped<BinShifting>();
        services.AddScoped<BinMoving>();
        services.AddScoped<StockPutting>();
        services.AddScoped<ReceiptPoster>();
        services.AddScoped<StockReturning>();
        services.AddScoped<WornPartsTaking>();
        services.AddScoped<StockReceiving>();
        services.AddScoped<BatchTaking>();
        services.AddScoped<StockTaking>();
        services.AddScoped<AdjustmentPosting>();
        services.AddScoped<StockAdjusting>();
        services.AddScoped<IssueTargets>();
        services.AddScoped<StockIssuing>();
        services.AddScoped<ITransferStore, TransferStore>();
        services.AddScoped<TransferPreparing>();
        services.AddScoped<TransferPosting>();
        services.AddScoped<TransferMoving>();
        services.AddScoped<TransferSettling>();
        services.AddScoped<TransferView>();
        services.AddScoped<TransferPorts>();
        services.AddScoped<TransferStock>();
        services.AddScoped<TransferParties>();
        services.AddStoreTablet();
        services.AddScoped<BuildingBlocks.Outbox.IDomainEventSubscriber<Domain.StockIssued>, StockIssueFanOut>();
        services.AddScoped<BuildingBlocks.Outbox.IDomainEventSubscriber<Domain.StockReturned>, StockIssueFanOut>();
        services.AddScoped<Contracts.IIssuedPieces, IssuedPieces>();
        services.AddScoped<IStockAudit, StockAudit>();
        services.AddScoped<ISiteCurrencyUse, StockCurrencyUse>();
        services.AddScoped<ICompanyCurrencyUse, StockCurrencyUse>();
        services.AddSingleton<StockLedgerCheck>();
        services.AddScoped<IssuedCostCheck>();
        services.AddScoped<OpeningBalances>();
        services.AddScoped<OpeningPlan>();
        services.AddScoped<OpeningSheet>();
        services.AddScoped<IImportTarget, OpeningImport>();
        services.AddScoped<SerialFinder>();
        services.AddScoped<IImportTarget, ItemImport>();
        return services;
    }

    /// <summary>What is signed on the store tablet: issues, those that could not be posted, and deliveries that wait for a price (ADR-0059).</summary>
    private static void AddStoreTablet(this IServiceCollection services)
    {
        services.AddScoped<IssuePosting>();
        services.AddScoped<ISyncSource, StoreTabletSync>();
        services.AddScoped<ISignedIssueStore, SignedIssueStore>();
        services.AddScoped<SiteDays>();
        services.AddScoped<KeeperCheck>();
        services.AddScoped<TabletEvidence>();
        services.AddScoped<SignerDirectory>();
        services.AddScoped<IssueSettling>();
        services.AddSyncCommandHandler<RecordSignedIssue>(RecordSignedIssue.Name);
        services.AddScoped<ISignedDeliveryStore, SignedDeliveryStore>();
        services.AddScoped<DeliverySettling>();
        services.AddScoped<DeliveredGoods>();
        services.AddSyncCommandHandler<RecordSignedDelivery>(RecordSignedDelivery.Name);
    }
}
