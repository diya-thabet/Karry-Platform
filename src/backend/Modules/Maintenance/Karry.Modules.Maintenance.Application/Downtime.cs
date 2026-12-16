using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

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

/// <summary>A machine's downtime in a period, with the site it is on.</summary>
public sealed record MachineDowntime(Guid? SiteId, IReadOnlyList<DowntimeEvent> Events);

/// <summary>US-P4-MNT-11: the times a machine was down, listed, added by hand and corrected (the sources come in P4.8 slices 3 and 4).</summary>
public sealed class DowntimeOperations(IDowntimeStore store, MachineRegistry registry, ITenantContext tenant, TimeProvider clock)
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
        return machine.IsSuccess
            ? new MachineDowntime(registry.SiteOf(machine.Value), await store.OfAssetAsync(assetId, start, end, cancellationToken).ConfigureAwait(false))
            : machine.Error;
    }

    public async Task<Result<DowntimeEvent>> RecordAsync(DowntimeInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var machine = await registry.ManagedAsync(input.AssetId ?? Guid.Empty, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");
        var recorded = DowntimeEvent.Record(clock, company, Read(input, machine.Value));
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

    public async Task<Result<DowntimeEvent>> CorrectAsync(Guid id, DowntimeCorrection input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return DowntimeEvent.NotFound;
        }

        var machine = await registry.ManagedAsync(found.AssetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return machine.Error.Code == MachineRegistry.NotFound.Code ? DowntimeEvent.NotFound : machine.Error;
        }

        var corrected = found.Correct(input.Cause?.Trim().ToLowerInvariant() ?? "");
        if (!corrected.IsSuccess)
        {
            return corrected.Error;
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return found;
    }
}
