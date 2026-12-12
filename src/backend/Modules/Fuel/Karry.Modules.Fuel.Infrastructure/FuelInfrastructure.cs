using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Fuel.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Fuel.Infrastructure;

public static class FuelInfrastructure
{
    /// <summary>Fuel storage and operations; the outbox delivers the module's events.</summary>
    public static IServiceCollection AddFuelInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<FuelDbContext>(connectionString);
        services.AddOutboxDispatcher<FuelDbContext>(eventAssemblies: typeof(Domain.FuelStorage).Assembly);
        services.AddScoped<IStorageStore, StorageStore>();
        services.AddScoped<FuelCaller>();
        services.AddScoped<StorageOperations>();
        services.AddScoped<ICalibrationStore, CalibrationStore>();
        services.AddScoped<CalibrationOperations>();
        services.AddScoped<DemoFuelSeeder>();
        services.AddScoped<IStockMovements, StockMovements>();
        services.AddScoped<StockReadings>();
        services.AddScoped<ReconciliationOperations>();
        services.AddScoped<IOpeningStockStore, OpeningStockStore>();
        services.AddScoped<OpeningStockOperations>();
        services.AddScoped<IFuelPriceStore, FuelPriceStore>();
        services.AddScoped<FuelPriceOperations>();
        services.AddScoped<IReportedRefuels, DispenseStore>();
        services.AddScoped<IReportFigures, FuelFigures>();
        services.AddScoped<IDipStore, DipStore>();
        services.AddScoped<IDeliveryStore, DeliveryStore>();
        services.AddScoped<IDispenseStore, DispenseStore>();
        services.AddScoped<IOtherUseStore, OtherUseStore>();
        services.AddScoped<OtherUseOperations>();
        services.AddSyncCommandHandler<RecordOtherUse>(RecordOtherUse.Name);
        services.AddScoped<DispenseListing>();
        services.AddSyncCommandHandler<RecordDispense>(RecordDispense.Name);
        services.AddScoped<DeliveryListing>();
        services.AddSyncCommandHandler<RecordDelivery>(RecordDelivery.Name);
        services.AddScoped<ISyncSource, FuelSync>();
        services.AddScoped<ISyncSource, LastRefuelsSync>();
        services.AddScoped<DipListing>();
        services.AddScoped<FuelEvidence>();
        services.AddScoped<FuelRuleJudging>();
        services.AddScoped<TankVarianceJudging>();
        services.AddScoped<ConsumptionReading>();
        services.AddScoped<ConsumptionJudging>();
        services.AddScoped<ConsumptionOperations>();
        services.AddScoped<FuelRegistry>();
        services.AddScoped<ConsumptionTotalsOperations>();
        services.AddScoped<FuelDashboardOperations>();
        services.AddScoped<RefuelPatterns>();
        services.AddScoped<RefuelMeterJudging>();
        services.AddScoped<DipLitres>();
        services.AddSyncCommandHandler<RecordDip>(RecordDip.Name);
        return services;
    }
}
