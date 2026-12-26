using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Persistence port of downtime events (the caller's unit of work, RLS).</summary>
public interface IDowntimeStore
{
    Task<DowntimeEvent?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The machine's events that overlap the period, newest first; an open one runs on.</summary>
    Task<IReadOnlyList<DowntimeEvent>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task AddAsync(DowntimeEvent downtime, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>A downtime event a person records, as given.</summary>
public sealed record DowntimeInput
{
    public Guid? AssetId { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public string? Cause { get; init; }

    public string? Note { get; init; }
}

public sealed record DowntimeCorrection(string? Cause);

/// <summary>When the machine ran again.</summary>
public sealed record DowntimeEnd(DateTimeOffset? EndedAt);

/// <summary>A machine's downtime in a period, with the site it is on.</summary>
public sealed record MachineDowntime(Guid? SiteId, IReadOnlyList<DowntimeEvent> Events);

/// <summary>What the verified shifts say stopped a machine, as downtime (decision 4 of the P4.8 plan).</summary>
public sealed class ShiftStoppages(IVerifiedSegments shifts, ITenantContext tenant)
{
    public TenantId Company => tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");

    public async Task<IReadOnlyList<DowntimeEvent>> OfAsync(
        MachineAt machine, IReadOnlyList<DowntimeEvent> recorded, (DateTimeOffset From, DateTimeOffset To) period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var segments = await shifts.OfAssetAsync(machine.AssetId, period.From, period.To, cancellationToken).ConfigureAwait(false);
        return StoppageDowntime.Of(
            machine,
            [.. segments.Select(s => new ShiftSegment(s.StartedAt, s.EndedAt, [.. s.Stoppages.Select(x => new Stop(x.Reason, x.Minutes))]))],
            recorded);
    }
}

/// <summary>US-P4-MNT-11: the times a machine was down, listed, added by hand and corrected (the sources come in P4.8 slices 3 and 4).</summary>
public sealed class DowntimeOperations(IDowntimeStore store, MachineRegistry registry, ShiftStoppages stoppages, TimeProvider clock)
{
    private const int DefaultDays = 90;

    public static readonly Error PeriodInvalid = Error.Validation("maintenance.downtime_period_invalid", "The period starts before it ends and is at most a year.");

    public async Task<Result<MachineDowntime>> ListAsync(Guid assetId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        var end = to ?? clock.GetUtcNow();
        var start = from ?? end.AddDays(-DefaultDays);
        if (start >= end || end - start > TimeSpan.FromDays(366))
        {
            return PeriodInvalid;
        }

        var machine = await registry.SeenAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var site = registry.SiteOf(machine.Value);
        var recorded = await store.OfAssetAsync(assetId, start, end, cancellationToken).ConfigureAwait(false);
        var placed = await stoppages.OfAsync(new MachineAt(stoppages.Company, assetId, site ?? Guid.Empty), recorded, (start, end), cancellationToken).ConfigureAwait(false);
        return new MachineDowntime(site, [.. recorded.Concat(placed).OrderByDescending(e => e.StartedAt)]);
    }

    public async Task<Result<DowntimeEvent>> RecordAsync(DowntimeInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var machine = await registry.ManagedAsync(input.AssetId ?? Guid.Empty, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var recorded = DowntimeEvent.Record(clock, stoppages.Company, Read(input, machine.Value));
        if (recorded.IsSuccess)
        {
            await store.AddAsync(recorded.Value, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return recorded;
    }

    private NewDowntime Read(DowntimeInput input, AssetSummary machine) => new()
    {
        AssetId = machine.AssetId,
        SiteId = registry.SiteOf(machine) ?? Guid.Empty,
        StartedAt = input.StartedAt ?? default,
        EndedAt = input.EndedAt,
        Cause = input.Cause?.Trim().ToLowerInvariant() ?? "",
        Note = input.Note ?? "",
    };

    public Task<Result<DowntimeEvent>> CorrectAsync(Guid id, DowntimeCorrection input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeAsync(id, found => found.Correct(input.Cause?.Trim().ToLowerInvariant() ?? ""), cancellationToken);
    }

    public Task<Result<DowntimeEvent>> EndAsync(Guid id, DowntimeEnd input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeAsync(id, found => input.EndedAt is { } end ? found.End(registry.Me, end.ToUniversalTime()) : DowntimeEvent.EndInvalid, cancellationToken);
    }

    /// <summary>Changes an event of a machine the caller manages, and saves it.</summary>
    private async Task<Result<DowntimeEvent>> ChangeAsync(Guid id, Func<DowntimeEvent, Result<bool>> change, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return DowntimeEvent.NotFound;
        }

        var machine = await registry.ManagedAsync(found.AssetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error.Code == MachineRegistry.NotFound.Code ? DowntimeEvent.NotFound : machine.Error;
        }

        var changed = change(found);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return found;
    }
}
