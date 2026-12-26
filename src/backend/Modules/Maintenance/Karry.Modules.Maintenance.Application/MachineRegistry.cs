using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the asset registry says about a machine, for fitting and removing parts.</summary>
public sealed class MachineRegistry(IAssetDirectory assets, IMeterDirectory meters, IMeterEvents events, ICallerAccess caller, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.machine_not_found", "No such machine on your sites.");

    public static readonly Error SiteForbidden = Error.Forbidden("maintenance.site_forbidden", "You do not manage the site this machine is on.");

    public static readonly Error ReadingUnknown = Error.Validation("maintenance.reading_unknown", "A reading is for a meter of this machine, once.");

    /// <summary>The caller, as the one who does something now.</summary>
    public Doer Me => new(clock, caller.Subject);

    /// <summary>The site the machine is on now; a move dated later does not count yet.</summary>
    public Guid? SiteOf(AssetSummary machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return machine.SiteAt(clock.GetUtcNow());
    }

    /// <summary>Whether the caller may enter what a part cost on this site.</summary>
    public bool MayPrice(Guid? site) => caller.Current.FieldAccessFor(MaintenancePermissions.CostField, site) >= FieldAccess.Write;

    /// <summary>Whether the caller may see the parts of the site the machine is on.</summary>
    public bool Sees(AssetSummary machine) => Covers(MaintenancePermissions.InstallationsRead, machine);

    /// <summary>The machine, when the caller may see the parts of the site it is on.</summary>
    public async Task<Result<AssetSummary>> SeenAsync(Guid assetId, CancellationToken cancellationToken) =>
        await assets.FindAsync(assetId, cancellationToken).ConfigureAwait(false) is { } machine && Covers(MaintenancePermissions.InstallationsRead, machine)
            ? machine
            : NotFound;

    /// <summary>The machine, when the caller may also change what is fitted on it.</summary>
    public async Task<Result<AssetSummary>> ManagedAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var machine = await SeenAsync(assetId, cancellationToken).ConfigureAwait(false);
        return !machine.IsSuccess || Covers(MaintenancePermissions.InstallationsManage, machine.Value) ? machine : SiteForbidden;
    }

    /// <summary>The readings with the kind of their meter; each a meter of this machine, once.</summary>
    public async Task<Result<IReadOnlyList<MeterReading>>> ReadingsAsync(Guid assetId, IReadOnlyList<MeterReadingInput>? given, CancellationToken cancellationToken)
    {
        var kinds = (await InServiceAsync(assetId, cancellationToken).ConfigureAwait(false)).ToDictionary(m => m.MeterId, m => m.Kind);
        var readings = new List<MeterReading>();
        foreach (var reading in given ?? [])
        {
            var meter = reading.MeterId ?? Guid.Empty;
            var readTwice = readings.Any(r => r.MeterId == meter);
            if (!kinds.TryGetValue(meter, out var kind) || readTwice)
            {
                return ReadingUnknown;
            }

            readings.Add(new MeterReading(meter, kind, reading.Value ?? -1));
        }

        return readings;
    }

    /// <summary>A part rated in hours or km needs the reading of each such meter that is counting.</summary>
    public async Task<bool> UnreadAsync(
        Guid assetId, IReadOnlyList<RatedLife> lives, IReadOnlyList<MeterReading> readings, CancellationToken cancellationToken) =>
        (await InServiceAsync(assetId, cancellationToken).ConfigureAwait(false))
            .Where(meter => meter.Status == "ok")
            .Any(meter => lives.Any(life => life.Unit == meter.Kind) && readings.All(r => r.MeterId != meter.MeterId));

    /// <summary>The events of the meters that were read, in the domain's words.</summary>
    public async Task<IReadOnlyList<MeterChange>> ChangesAsync(IReadOnlyList<MeterReading> readings, CancellationToken cancellationToken) =>
        [.. (await events.OfMetersAsync([.. readings.Select(r => r.MeterId)], cancellationToken).ConfigureAwait(false))
            .Select(e => new MeterChange(e.MeterId, e.Kind, e.OccurredAt, e.ValueBefore, e.ValueAfter))];

    /// <summary>A failed meter can still be read off; one taken out for good cannot.</summary>
    private async Task<IEnumerable<MeterSummary>> InServiceAsync(Guid assetId, CancellationToken cancellationToken) =>
        (await meters.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false)).Where(meter => meter.Status != "replaced");

    private bool Covers(string permission, AssetSummary machine) =>
        SiteOf(machine) is { } site && caller.Current.ScopeOf(permission).CoversSite(site);
}
