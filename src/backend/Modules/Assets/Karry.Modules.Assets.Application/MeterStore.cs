using Karry.Modules.Assets.Domain;

namespace Karry.Modules.Assets.Application;

/// <summary>A new meter: <c>Kind</c> hours or km, the value shown when installed (default 0) and the date (default the company's today).</summary>
public sealed record MeterInput(string? Kind, decimal? InitialReading, DateOnly? InstalledOn);

/// <summary>What a meter shows; <c>ReadAt</c> defaults to now.</summary>
public sealed record ReadingInput(decimal? Value, DateTimeOffset? ReadAt);

/// <summary>What happened to a meter, as reported: replaced, reset, failed or repaired.</summary>
public sealed record MeterEventInput(
    string? Kind, DateTimeOffset? OccurredAt, decimal? ValueBefore, decimal? ValueAfter, string? Reason, IReadOnlyList<string>? Photos);

/// <summary>A page of readings, newest first; the next page starts after <c>NextCursor</c> (a reading ID).</summary>
public sealed record ReadingPage(IReadOnlyList<MeterReading> Items, Guid? NextCursor);

/// <summary>Persistence port of meters and their readings (the caller's unit of work, RLS).</summary>
public interface IMeterStore
{
    Task<IReadOnlyList<Meter>> ListAsync(AssetId asset, CancellationToken cancellationToken);

    Task<Meter?> FindAsync(MeterId id, CancellationToken cancellationToken);

    /// <summary>Tracks a new meter and its pending readings, saved with the next save of the unit of work.</summary>
    void Add(Meter meter);

    /// <summary>Saves the meter with its pending readings and events; false when someone else changed it meanwhile.</summary>
    Task<bool> TrySaveAsync(Meter meter, CancellationToken cancellationToken);

    /// <summary>The meters of these assets (tracked, for an import).</summary>
    Task<IReadOnlyList<Meter>> ForAssetsAsync(IReadOnlyCollection<AssetId> assets, CancellationToken cancellationToken);

    /// <summary>Tracks the new readings of a meter, saved with the next save of the unit of work.</summary>
    void Stage(Meter meter);

    /// <summary>The meter's events, oldest first (by when they happened).</summary>
    Task<IReadOnlyList<MeterEvent>> EventsAsync(MeterId meter, CancellationToken cancellationToken);

    /// <summary>Up to <paramref name="take"/> readings, newest first (by reading time), after the reading <paramref name="after"/>.</summary>
    Task<IReadOnlyList<MeterReading>> ReadingsAsync(MeterId meter, Guid? after, int take, CancellationToken cancellationToken);
}

/// <summary>A page of a list: after <c>Cursor</c> (the last ID of the previous page), at most <c>Limit</c> items.</summary>
public sealed record PageRequest(Guid? Cursor, int? Limit);
