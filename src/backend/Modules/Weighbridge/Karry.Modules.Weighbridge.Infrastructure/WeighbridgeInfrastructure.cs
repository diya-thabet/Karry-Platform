using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Weighbridge.Infrastructure;

public static class WeighbridgeInfrastructure
{
    /// <summary>Hauler, truck and numbering storage and operations; the outbox delivers the module's events.</summary>
    public static IServiceCollection AddWeighbridgeInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddScoped<IReportFigures, WeighbridgeFigures>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<WeighbridgeDbContext>(connectionString);
        services.AddOutboxDispatcher<WeighbridgeDbContext>(eventAssemblies: typeof(Truck).Assembly);
        services.AddScoped<IHaulerStore, HaulerStore>();
        services.AddScoped<HaulerOperations>();
        services.AddScoped<ITruckStore, TruckStore>();
        services.AddScoped<Karry.BuildingBlocks.Sync.ISyncSource, TrucksSync>();
        services.AddScoped<TruckOperations>();
        services.AddScoped<DemoTrucksSeeder>();
        services.AddScoped<IImportTarget, TruckImport>();
        services.AddScoped<INumberingStore, NumberingStore>();
        services.AddScoped<NumberingOperations>();
        services.AddScoped<ITicketStore, TicketStore>();
        services.AddScoped<TicketStores>();
        services.AddScoped<TicketSources>();
        services.AddScoped<TicketIssuing>();
        services.AddScoped<TicketReading>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.ITicketFacts, TicketFactsReader>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.IOrderProgress, OrderProgressReader>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.IDayCloseFacts, DayCloseFactsReader>();
        services.AddScoped<TicketEvidence>();
        services.AddScoped<TicketCorrections>();
        services.AddScoped<TicketOrders>();
        services.AddScoped<TicketRuleJudging>();
        services.AddScoped<ReversalRateJudging>();
        services.AddScoped<IDashboardCounts, ReversalCount>();
        services.AddScoped<ILeaderboards, WeighmasterBoard>();
        services.AddScoped<ExportSources>();
        services.AddScoped<TicketExporting>();
        services.AddSingleton<ITicketWorkbook, TicketWorkbook>();
        services.AddScoped<TicketChecks>();
        services.AddScoped<Karry.Modules.Verification.Contracts.IReviewableRecords, TicketReviewRecords>();
        services.AddSyncCommandHandler<IssueTicket>(IssueTicket.Name);
        services.AddScoped<ITicketReversalStore, ReversalStore>();
        services.AddScoped<ReversalStores>();
        services.AddScoped<ReversalDecisions>();
        services.AddScoped<ReversalReading>();
        services.AddSyncCommandHandler<ReverseTicket>(ReverseTicket.Name);
        services.AddScoped<IDailyCloseStore, DailyCloseStore>();
        services.AddScoped<SiteDays>();
        services.AddScoped<DayTotalsReading>();
        services.AddScoped<DayCloseReading>();
        services.AddScoped<DayCloseServices>();
        services.AddSyncCommandHandler<CloseDay>(CloseDay.Name);
        services.AddScoped<Karry.BuildingBlocks.Sync.ISyncSource, ReversalsSync>();
        return services;
    }
}
