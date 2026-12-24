using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Maintenance.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Maintenance.Infrastructure;

public static class MaintenanceInfrastructure
{
    /// <summary>Catalogue storage and operations; the outbox delivers the module's events. Needs the Assets module's <c>IAssetTypeBook</c>.</summary>
    public static IServiceCollection AddMaintenanceInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<MaintenanceDbContext>(connectionString);
        services.AddOutboxDispatcher<MaintenanceDbContext>(eventAssemblies: typeof(Domain.ComponentType).Assembly);
        services.AddScoped<IComponentStore, ComponentStore>();
        services.AddScoped<ComponentCatalog>();
        services.AddScoped<IInstallationStore, InstallationStore>();
        services.AddScoped<MachineRegistry>();
        services.AddScoped<FittingPlanner>();
        services.AddScoped<MachineWork>();
        services.AddScoped<LifeForecaster>();
        services.AddScoped<InstallationOperations>();
        services.AddScoped<IAlertStore, AlertStore>();
        services.AddScoped<IWorkOrderStore, WorkOrderStore>();
        services.AddScoped<Contracts.IWorkOrderDirectory, WorkOrderDirectory>();
        services.AddScoped<WorkOrderView>();
        services.AddScoped<IPlanStore, PlanStore>();
        services.AddScoped<PlanOperations>();
        services.AddScoped<PlanScopes>();
        services.AddScoped<PlanAccess>();
        services.AddScoped<PlanMachines>();
        services.AddScoped<PlanRounds>();
        services.AddScoped<PlanWindows>();
        services.AddScoped<PlanBaselines>();
        services.AddScoped<DueBoard>();
        services.AddScoped<PlanDue>();
        services.AddScoped<WorkOrderAccess>();
        services.AddScoped<WorkRequests>();
        services.AddScoped<WorkMechanics>();
        services.AddScoped<WorkOrderOperations>();
        services.AddScoped<AlertOperations>();
        services.AddScoped<AlertRaiser>();
        services.AddScoped<FittingAlert>();
        services.AddScoped<PurchaseRequests>();
        services.AddSingleton<IPurchaseWorkbook, PurchaseWorkbook>();
        services.AddSingleton<RaiseProcurementAlerts>();
        services.AddSingleton<RaisePreventiveWork>();
        services.AddScoped<PlanDay>();
        services.AddScoped<IBreakdownStore, BreakdownStore>();
        services.AddScoped<IFieldWorkStore, FieldWorkStore>();
        services.AddScoped<IDowntimeStore, DowntimeStore>();
        services.AddScoped<DowntimeOperations>();
        services.AddScoped<ShiftStoppages>();
        services.AddScoped<MachineFacts>();
        services.AddScoped<KpiReport>();
        services.AddScoped<TaskCandidates>();
        services.AddScoped<PartCandidates>();
        services.AddScoped<FittedMachines>();
        services.AddScoped<StopProposals>();
        services.AddScoped<StopAcceptance>();
        services.AddScoped<StopCheck>();
        services.AddScoped<MaintenancePreview>();
        services.AddScoped<ReplacementOutlook>();
        services.AddScoped<OrderDates>();
        services.AddScoped<TrajectoryFacts>();
        services.AddScoped<PartTrajectories>();
        services.AddSyncCommandHandler<ReportFieldWork>(ReportFieldWork.Name);
        services.AddScoped<ISyncSource, WorkOrdersSync>();
        services.AddScoped<FieldEvidence>();
        services.AddScoped<FieldSigners>();
        services.AddSyncCommandHandler<ReportBreakdown>(ReportBreakdown.Name);
        services.AddScoped<WorkMaker>();
        services.AddScoped<PreventiveWork>();
        services.AddScoped<IImportTarget, ComponentImport>();
        return services.AddIssuedParts().AddSubscribers();
    }

    /// <summary>What Inventory issued to the work orders: its cost, and the pieces a replacement may put on.</summary>
    private static IServiceCollection AddIssuedParts(this IServiceCollection services)
    {
        services.AddScoped<Contracts.IIssuedPartCosts, IssuedPartCosts>();
        services.AddScoped<IPartIssueStore, PartIssueStore>();
        services.AddScoped<WorkPieces>();
        return services;
    }

    /// <summary>What reacts to events: who is told when an alert is raised or a work order moves, and what issued parts cost.</summary>
    private static IServiceCollection AddSubscribers(this IServiceCollection services)
    {
        services.AddScoped<Inventory.Contracts.IStockIssueSubscriber, PartIssueRecorder>();
        services.AddScoped<IDomainEventSubscriber<Domain.ProcurementAlertRaised>, AlertNotices>();
        services.AddScoped<IDomainEventSubscriber<Domain.ProcurementAlertOverdue>, AlertNotices>();
        services.AddScoped<IDomainEventSubscriber<Domain.WorkOrderChanged>, WorkOrderNotices>();
        services.AddScoped<IDomainEventSubscriber<Domain.WorkOrderRequested>, RequestNotices>();
        return services;
    }
}
