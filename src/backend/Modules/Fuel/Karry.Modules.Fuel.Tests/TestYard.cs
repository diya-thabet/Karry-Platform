using System.Collections.Concurrent;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The machines the tests registered (no Assets module here): each with the site it stands on and its tank.</summary>
public sealed class TestAssets : IAssetDirectory
{
    private readonly ConcurrentDictionary<Guid, AssetSummary> machines = new();

    public Guid Add(Guid site, decimal? tankLitres)
    {
        var id = Guid.CreateVersion7();
        machines[id] = new AssetSummary(id, "PEL-01", "excavator") { Sites = [new AssetSiteAssignment(site, DateTimeOffset.UtcNow.AddYears(-1))], FuelTankLitres = tankLitres };
        return id;
    }

    public Task<AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult(machines.GetValueOrDefault(assetId));
}

/// <summary>What the site's shift calendar says in a fuel test: working unless a test says it is not (nothing says: the rule judges nothing).</summary>
public sealed class TestSiteHours : ISiteHours
{
    private bool? answer = true;

    public void Say(bool? open) => answer = open;

    public Task<bool?> OpenAtAsync(Guid siteId, DateTimeOffset instant, TimeSpan margin, CancellationToken cancellationToken) => Task.FromResult(answer);
}

/// <summary>What the shift entries say around a refuel in a fuel test: nothing known unless a test sets the bracket.</summary>
public sealed class TestShiftReadings : IShiftMeterReadings
{
    private MeterBracket bracket = new(null, null);

    public void Say(MeterReadingPoint? before, MeterReadingPoint? after) => bracket = new(before, after);

    public Task<MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken) => Task.FromResult(bracket);
}

/// <summary>Every meter a fuel test names is an hour meter in working order.</summary>
public sealed class TestMeters : IMeterDirectory
{
    public Task<MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) =>
        Task.FromResult<MeterSummary?>(new(meterId, Guid.Empty, "TEST", "hours", "ok", []));
}

/// <summary>No meter of the test yard ever failed.</summary>
public sealed class TestMeterEvents : IMeterEvents
{
    public Task<IReadOnlyList<MeterEventSummary>> OfMeterAsync(Guid meterId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeterEventSummary>>([]);
}
