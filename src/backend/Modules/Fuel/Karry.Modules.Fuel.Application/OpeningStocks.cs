using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>An opening stock as the API receives it; <c>On</c> is the site's today when not said.</summary>
public sealed record OpeningStockInput
{
    public decimal? DipCm { get; init; }

    public DateOnly? On { get; init; }

    public string? Reason { get; init; }
}

/// <summary>Persistence port of opening stocks (append-only).</summary>
public interface IOpeningStockStore
{
    /// <summary>By number, oldest first.</summary>
    Task<IReadOnlyList<OpeningStock>> ListAsync(StorageId storage, CancellationToken cancellationToken);

    /// <summary>Saves with its event; false, with nothing saved, when another took the number.</summary>
    Task<bool> TryAddAsync(OpeningStock opening, CancellationToken cancellationToken);
}

/// <summary>
/// The stock each storage starts from (US-P3-FUEL-01 AC2): the dip taken, read with the calibration table in force that
/// day, declared by someone who just signed in.
/// </summary>
public sealed class OpeningStockOperations(IOpeningStockStore store, CalibrationOperations calibrations, StorageOperations storages, FuelCaller caller)
{
    public static readonly Error Forbidden = Error.Forbidden("fuel.stock_forbidden", "You may not declare the stock of this site's storages.");

    public static readonly Error FutureDate = Error.Validation("fuel.opening_future_date", "A stock is measured today or before.");

    public async Task<Result<IReadOnlyList<OpeningStock>>> HistoryAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return storage.IsSuccess
            ? Result.Success(await store.ListAsync(id, cancellationToken).ConfigureAwait(false))
            : storage.Error;
    }

    public async Task<Result<OpeningStock>> RecordAsync(StorageId id, OpeningStockInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var measure = await MeasureAsync(id, input, cancellationToken).ConfigureAwait(false);
        if (!measure.IsSuccess)
        {
            return measure.Error;
        }

        var earlier = await store.ListAsync(id, cancellationToken).ConfigureAwait(false);
        var draft = new OpeningDraft { StorageId = id, Number = earlier.Count + 1, Measure = measure.Value, Reason = input.Reason };
        var opening = OpeningStock.Record(caller.Clock, caller.Tenant, draft, caller.Subject);
        if (!opening.IsSuccess)
        {
            return opening;
        }

        return await store.TryAddAsync(opening.Value, cancellationToken).ConfigureAwait(false) ? opening : RecordVersions.Conflict;
    }

    /// <summary>The dip read in litres, for a storage in use that the caller may declare.</summary>
    private async Task<Result<StockMeasure>> MeasureAsync(StorageId id, OpeningStockInput input, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage.Error;
        }

        if (!caller.ScopeOf(FuelPermissions.StockOpen).CoversSite(storage.Value.SiteId))
        {
            return Forbidden;
        }

        if (storage.Value.Status == StorageStatus.Archived)
        {
            return CalibrationOperations.Archived;
        }

        var history = await calibrations.HistoryAsync(id, cancellationToken).ConfigureAwait(false);
        var on = input.On ?? history.Value.Today;
        if (on > history.Value.Today)
        {
            return FutureDate;
        }

        var reading = await calibrations.ReadDipAsync(id, input.DipCm, on, cancellationToken).ConfigureAwait(false);
        return reading.IsSuccess
            ? new StockMeasure { On = on, DipCm = reading.Value.DipCm, Litres = reading.Value.Litres, CalibrationNumber = reading.Value.CalibrationNumber }
            : reading.Error;
    }
}
