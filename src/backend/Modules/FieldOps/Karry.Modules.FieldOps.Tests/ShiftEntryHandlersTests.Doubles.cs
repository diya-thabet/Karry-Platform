using Karry.Modules.Assets.Contracts;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>The other modules' answers.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private sealed class Meters : IMeterDirectory
    {
        public Dictionary<Guid, MeterSummary> All { get; } = [];

        public Task<MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) => Task.FromResult(All.GetValueOrDefault(meterId));
    }

    /// <summary>Organization's geofence: metres outside the site's boundary by latitude; the site has no boundary by default.</summary>
    private sealed class Geofence : ISiteGeofence
    {
        public Func<decimal, decimal?> Outside { get; set; } = _ => null;

        public Task<decimal?> MetresOutsideAsync(Guid siteId, decimal latitude, decimal longitude, CancellationToken cancellationToken) =>
            Task.FromResult(siteId == Site ? Outside(latitude) : null);
    }

    /// <summary>Assets' directory: no machine is known here, so no checklist is required (RULE-FO-10 is tested with the checklists).</summary>
    private sealed class NoChecklistMachines : IAssetDirectory
    {
        public Task<AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult<AssetSummary?>(null);
    }

    private sealed class Shifts : IShiftCalendar
    {
        public ResolvedShift? Shift { get; set; }

        public Task<ResolvedShift?> ResolveAsync(Guid siteId, DateTimeOffset instant, CancellationToken cancellationToken) =>
            Task.FromResult(siteId == Site ? Shift : null);
    }
}
