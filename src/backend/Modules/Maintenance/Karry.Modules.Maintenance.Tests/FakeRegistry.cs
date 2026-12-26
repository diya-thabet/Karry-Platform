using System.Collections.Concurrent;
using Karry.Modules.Assets.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The machine to stand up.</summary>
public sealed record Excavated(Guid Site, bool Disposed = false);

public sealed record MeterState(Guid Machine, string Status);

public sealed record Replacement(Guid Meter, DateTimeOffset At, decimal Before, decimal After);

/// <summary>The asset registry as far as fitting parts reads it: machines, their meters and the meters' events.</summary>
public sealed class FakeRegistry : IAssetDirectory, IMeterDirectory, IMeterEvents
{
    private readonly ConcurrentDictionary<Guid, AssetSummary> machines = new();
    private readonly ConcurrentDictionary<Guid, MeterSummary> meters = new();
    private readonly ConcurrentQueue<MeterEventSummary> events = new();

    public Task<IReadOnlyList<AssetSummary>> OfTypeAsync(string type, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AssetSummary>>([.. machines.Values.Where(m => m.Type == type && !m.Disposed)]);

    /// <summary>An excavator with an hour meter.</summary>
    public (Guid Machine, Guid Meter) Excavator(Excavated asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var machine = Guid.CreateVersion7();
        IReadOnlyList<AssetSiteAssignment> sites = [new(asked.Site, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))];
        machines[machine] = new AssetSummary(machine, "EXC-1", "excavator") { Sites = sites, Disposed = asked.Disposed };
        return (machine, Add(new MeterSummary(Guid.CreateVersion7(), machine, "EXC-1", "hours", "ok", sites)));
    }

    /// <summary>The machine is disposed of; it stays known.</summary>
    public void Retire(Guid machine) => machines[machine] = machines[machine] with { Disposed = true };

    /// <summary>One more hour meter on the machine, in the given state.</summary>
    public void SecondMeter(MeterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Add(new MeterSummary(Guid.CreateVersion7(), state.Machine, "EXC-1", "hours", state.Status, machines[state.Machine].Sites));
    }

    public void Replaced(Replacement it)
    {
        ArgumentNullException.ThrowIfNull(it);
        events.Enqueue(new MeterEventSummary(Guid.CreateVersion7(), it.Meter, "replaced", it.At, it.Before, it.After));
    }

    /// <summary>The meter stopped counting then, at this value.</summary>
    public void Failed(Guid meter, DateTimeOffset at, decimal value)
    {
        meters[meter] = meters[meter] with { Status = "failed" };
        events.Enqueue(new MeterEventSummary(Guid.CreateVersion7(), meter, "failed", at, value, null));
    }

    /// <summary>The meter counts again from then.</summary>
    public void Repaired(Guid meter, DateTimeOffset at)
    {
        meters[meter] = meters[meter] with { Status = "ok" };
        events.Enqueue(new MeterEventSummary(Guid.CreateVersion7(), meter, "repaired", at, null, null));
    }

    /// <summary>The meter is marked failed without an event that says when.</summary>
    public void MarkedFailed(Guid meter) => meters[meter] = meters[meter] with { Status = "failed" };

    private Guid Add(MeterSummary meter)
    {
        meters[meter.MeterId] = meter;
        return meter.MeterId;
    }

    Task<AssetSummary?> IAssetDirectory.FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult(machines.GetValueOrDefault(assetId));

    Task<MeterSummary?> IMeterDirectory.FindAsync(Guid meterId, CancellationToken cancellationToken) => Task.FromResult(meters.GetValueOrDefault(meterId));

    public Task<IReadOnlyList<MeterSummary>> OfAssetAsync(Guid assetId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeterSummary>>([.. meters.Values.Where(m => m.AssetId == assetId)]);

    public Task<IReadOnlyList<MeterEventSummary>> OfMeterAsync(Guid meterId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeterEventSummary>>([.. events.Where(e => e.MeterId == meterId).OrderBy(e => e.OccurredAt)]);
}
