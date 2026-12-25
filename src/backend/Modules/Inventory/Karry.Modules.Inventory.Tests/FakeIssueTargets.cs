using System.Collections.Concurrent;
using System.Data.Common;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Maintenance.Contracts;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The work orders and machines the tests declare, for parts to be issued to.</summary>
public sealed class FakeIssueTargets : IWorkOrderDirectory, IAssetDirectory, IStockIssueSubscriber, IIssuedPartCosts
{
    /// <summary>What Maintenance would have been told of, as the outbox dispatcher hands it on.</summary>
    public ConcurrentBag<StockIssueSummary> Told { get; } = [];

    public Task HandleAsync(StockIssueSummary issue, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        Told.Add(issue);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, decimal>> OfIssuesAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Told.Where(told => issueIds.Contains(told.IssueId)).DistinctBy(told => told.IssueId).ToDictionary(told => told.IssueId, told => told.Total));

    private readonly Dictionary<Guid, WorkOrderSummary> orders = [];
    private readonly Dictionary<Guid, AssetSummary> machines = [];

    public Guid AddMachine(bool disposed = false)
    {
        var id = Guid.NewGuid();
        machines[id] = new AssetSummary(id, "PEL-01", "excavator") { Sites = [], Disposed = disposed };
        return id;
    }

    public Guid AddWorkOrder(Guid machine, bool open = true)
    {
        var id = Guid.NewGuid();
        orders[id] = new WorkOrderSummary(id, "OT-2026-0001", machine, Guid.NewGuid(), open);
        return id;
    }

    public Task<WorkOrderSummary?> FindAsync(Guid workOrderId, CancellationToken cancellationToken) => Task.FromResult(orders.GetValueOrDefault(workOrderId));

    Task<AssetSummary?> IAssetDirectory.FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult(machines.GetValueOrDefault(assetId));
}
