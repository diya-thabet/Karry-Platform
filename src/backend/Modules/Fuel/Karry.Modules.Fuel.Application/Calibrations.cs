using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Fuel.Application;

/// <summary>A new table as the API receives it: the CSV text and the day it starts (the site's today when not said).</summary>
public sealed record CalibrationInput
{
    public DateOnly? EffectiveFrom { get; init; }

    public string? Csv { get; init; }
}

/// <summary>A storage's versions and the day it is at its site.</summary>
public sealed record CalibrationHistory
{
    /// <summary>By number, oldest first.</summary>
    public required IReadOnlyList<CalibrationVersion> Versions { get; init; }

    public required DateOnly Today { get; init; }
}

/// <summary>What a dip reads, from which version of the table.</summary>
public sealed record DipReading
{
    public required decimal DipCm { get; init; }

    public required decimal Litres { get; init; }

    public required int CalibrationNumber { get; init; }
}

/// <summary>Persistence port of calibration versions (append-only).</summary>
public interface ICalibrationStore
{
    Task<IReadOnlyList<CalibrationVersion>> ListAsync(StorageId storage, CancellationToken cancellationToken);

    /// <summary>Saves with its event; false, with nothing saved, when another version took the number.</summary>
    Task<bool> TryAddAsync(CalibrationVersion version, CancellationToken cancellationToken);
}

/// <summary>
/// The calibration tables of the storages (US-P3-FUEL-01 AC1, ADR-0046). A storage's first table may start on any day;
/// a later one starts today or after, so that no past day's dips are read differently.
/// </summary>
public sealed class CalibrationOperations(ICalibrationStore store, StorageOperations storages, ISiteDirectory sites, FuelCaller caller)
{
    public static readonly Error Forbidden = Error.Forbidden("fuel.calibration_forbidden", "You may not change the tables of this site's storages.");

    public static readonly Error Archived = Error.Conflict("fuel.storage_archived", "This storage is archived.");

    public static readonly Error PastDate = Error.Validation(
        "fuel.calibration_past_date", "A new table of a storage that has one starts today or later.");

    public static readonly Error None = Error.NotFound("fuel.calibration_none", "No calibration table is in force on this day.");

    public static readonly Error DipMissing = Error.Validation("fuel.dip_missing", "Give the dip in cm.");

    public async Task<Result<CalibrationHistory>> HistoryAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return storage.IsSuccess ? await HistoryOfAsync(storage.Value, cancellationToken).ConfigureAwait(false) : storage.Error;
    }

    /// <summary>The version in force on <paramref name="day"/>, or today.</summary>
    public async Task<Result<CalibrationVersion>> InForceAsync(StorageId id, DateOnly? day, CancellationToken cancellationToken)
    {
        var history = await HistoryAsync(id, cancellationToken).ConfigureAwait(false);
        if (!history.IsSuccess)
        {
            return history.Error;
        }

        return CalibrationVersion.InForce(history.Value.Versions, day ?? history.Value.Today) is { } version ? version : None;
    }

    /// <summary>The litres a dip reads with the table in force; the storage is looked for before the dip is checked.</summary>
    public async Task<Result<DipReading>> ReadDipAsync(StorageId id, decimal? dipCm, DateOnly? day, CancellationToken cancellationToken)
    {
        var version = await InForceAsync(id, day, cancellationToken).ConfigureAwait(false);
        if (!version.IsSuccess)
        {
            return version.Error;
        }

        if (dipCm is not { } dip)
        {
            return DipMissing;
        }

        var litres = CalibrationTable.From(version.Value.Points).Value.LitresAt(dip);
        return litres.IsSuccess
            ? new DipReading { DipCm = dip, Litres = litres.Value, CalibrationNumber = version.Value.Number }
            : litres.Error;
    }

    public async Task<Result<CalibrationVersion>> AddAsync(StorageId id, CalibrationInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var storage = await ChangeableAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage.Error;
        }

        var table = CalibrationCsv.Read(input.Csv);
        if (!table.IsSuccess)
        {
            return table.Error;
        }

        var history = await HistoryOfAsync(storage.Value, cancellationToken).ConfigureAwait(false);
        var from = input.EffectiveFrom ?? history.Today;
        if (history.Versions.Count > 0 && from < history.Today)
        {
            return PastDate;
        }

        var draft = new CalibrationDraft { StorageId = id, Number = history.Versions.Count + 1, EffectiveFrom = from, Table = table.Value };
        var version = CalibrationVersion.Add(caller.Clock, caller.Tenant, draft, caller.Subject);
        return await store.TryAddAsync(version, cancellationToken).ConfigureAwait(false) ? version : RecordVersions.Conflict;
    }

    /// <summary>A storage in use, on a site whose tables the caller may change.</summary>
    private async Task<Result<FuelStorage>> ChangeableAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage;
        }

        if (!caller.ScopeOf(FuelPermissions.CalibrationsManage).CoversSite(storage.Value.SiteId))
        {
            return Forbidden;
        }

        return storage.Value.Status == StorageStatus.Archived ? Archived : storage;
    }

    private async Task<CalibrationHistory> HistoryOfAsync(FuelStorage storage, CancellationToken cancellationToken)
    {
        var versions = await store.ListAsync(storage.Id, cancellationToken).ConfigureAwait(false);
        var site = await sites.FindAsync(storage.SiteId, cancellationToken).ConfigureAwait(false);
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(site?.TimeZone ?? "UTC") ?? DateTimeZone.Utc;
        var today = Instant.FromDateTimeOffset(caller.Clock.GetUtcNow()).InZone(zone).Date;
        return new CalibrationHistory { Versions = versions, Today = new DateOnly(today.Year, today.Month, today.Day) };
    }
}
