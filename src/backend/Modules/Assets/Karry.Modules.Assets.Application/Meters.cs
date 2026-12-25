using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Application;

/// <summary>
/// US-P1-AST-03: the meters of an asset and their readings. The history is append-only (TC-P1-AST-002): a reading is
/// never changed or removed, each one is in the company's ledger, and a meter never goes back. Readings come from the
/// people who manage the asset in P1 and from the field app in Phase 2.
/// </summary>
public sealed class MeterOperations(IMeterStore store, AssetOperations assets, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public const int DefaultLimit = 50;

    private readonly CallersMeters found = new(store, assets);

    public static readonly Error NotFound = Error.NotFound("assets.meter_not_found", "No such meter on this asset.");

    public static readonly Error Changed = Error.Conflict("assets.meter_changed", "The meter changed meanwhile (another reading?); read it again and retry.");

    /// <summary>Validates a new meter: a known kind, a value in range and an installation date from 1950 to today.</summary>
    public static Result<(MeterKind Kind, decimal Initial, DateOnly On)> Validate(MeterInput input, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(input);
        var kind = MeterRules.Kind(input.Kind);
        if (!kind.IsSuccess)
        {
            return kind.Error;
        }

        var initial = input.InitialReading ?? 0m;
        if (MeterRules.Value(initial) is { } invalid)
        {
            return invalid;
        }

        var on = input.InstalledOn ?? today;
        if (on.Year < AssetRules.FirstYear || on > today)
        {
            return MeterRules.InstalledOnInvalid(today);
        }

        return (kind.Value, initial, on);
    }

    public async Task<Result<IReadOnlyList<Meter>>> ListAsync(AssetId assetId, CancellationToken cancellationToken)
    {
        var asset = await assets.GetAsync(assetId, cancellationToken).ConfigureAwait(false);
        return asset.IsSuccess ? Result.Success(await store.ListAsync(assetId, cancellationToken).ConfigureAwait(false)) : asset.Error;
    }

    public async Task<Result<Meter>> AddAsync(AssetId assetId, MeterInput input, CancellationToken cancellationToken)
    {
        var asset = await found.CountingAssetAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset.Error;
        }

        var valid = Validate(input, await assets.TodayAsync(cancellationToken).ConfigureAwait(false));
        if (!valid.IsSuccess)
        {
            return valid.Error;
        }

        var meter = Meter.Add(clock, Tenant, new NewMeter(assetId, valid.Value.Kind, valid.Value.Initial, valid.Value.On, caller.Subject));
        store.Add(meter);
        return await store.TrySaveAsync(meter, cancellationToken).ConfigureAwait(false) ? meter : Changed;
    }

    public async Task<Result<Meter>> SetStatusAsync(AssetId assetId, MeterId meterId, string? status, CancellationToken cancellationToken)
    {
        var meter = await found.ManagedAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        if (!meter.IsSuccess)
        {
            return meter;
        }

        var parsed = MeterRules.Status(status);
        if (!parsed.IsSuccess)
        {
            return parsed.Error;
        }

        var changed = meter.Value.SetStatus(clock, parsed.Value, caller.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        return !changed.Value || await store.TrySaveAsync(meter.Value, cancellationToken).ConfigureAwait(false) ? meter : Changed;
    }

    public async Task<Result<MeterReading>> RecordAsync(AssetId assetId, MeterId meterId, ReadingInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var meter = await found.ManagedAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        if (!meter.IsSuccess)
        {
            return meter.Error;
        }

        if (input.Value is not { } value)
        {
            return MeterRules.ValueInvalid;
        }

        var reading = meter.Value.Record(clock, value, input.ReadAt ?? clock.GetUtcNow(), caller.Subject);
        if (!reading.IsSuccess)
        {
            return reading;
        }

        return await store.TrySaveAsync(meter.Value, cancellationToken).ConfigureAwait(false) ? reading : Changed;
    }

    /// <summary>The readings of a meter of an asset the caller sees, a page after <paramref name="page"/>'s cursor.</summary>
    public async Task<Result<ReadingPage>> ReadingsAsync(AssetId assetId, MeterId meterId, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var take = page.Limit ?? DefaultLimit;
        if (take is < 1 or > AssetOperations.MaxLimit)
        {
            return AssetOperations.LimitInvalid;
        }

        var meter = await found.VisibleAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        if (!meter.IsSuccess)
        {
            return meter.Error;
        }

        var readings = await store.ReadingsAsync(meterId, page.Cursor, take + 1, cancellationToken).ConfigureAwait(false);
        return readings.Count > take ? new ReadingPage([.. readings.Take(take)], readings[take - 1].Id) : new ReadingPage(readings, null);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Assets need a tenant.");
}
