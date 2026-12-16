using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>A stop an operator recorded on a shift: a reason code and minutes, with no start.</summary>
public sealed record Stop(string Reason, int Minutes);

/// <summary>A verified shift segment of a machine and its stops.</summary>
public sealed record ShiftSegment(DateTimeOffset StartedAt, DateTimeOffset EndedAt, IReadOnlyList<Stop> Stops);

/// <summary>The machine the shifts speak of.</summary>
public sealed record MachineAt(TenantId Tenant, Guid AssetId, Guid SiteId);

/// <summary>
/// The downtime the shift stoppages stand for (decision 4 of the P4.8 plan): computed from the verified segments when asked,
/// never stored, so a corrected entry is followed. Each stop is placed at the end of its segment going back by its minutes
/// (marked as placed). A stop coded <c>breakdown</c> is left out when maintenance downtime already covers the segment.
/// </summary>
public static class StoppageDowntime
{
    private const string Breakdown = "breakdown";

    public static IReadOnlyList<DowntimeEvent> Of(MachineAt machine, IReadOnlyList<ShiftSegment> segments, IReadOnlyList<DowntimeEvent> recorded)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(recorded);
        var maintenance = recorded.Where(e => DowntimeCauses.IsMaintenance(e.Cause)).ToList();
        return [.. segments.SelectMany(segment => Placed(machine, segment, Covered(segment, maintenance)))];
    }

    private static bool Covered(ShiftSegment segment, IReadOnlyList<DowntimeEvent> maintenance) =>
        maintenance.Any(e => e.StartedAt < segment.EndedAt && (e.EndedAt is null || e.EndedAt > segment.StartedAt));

    private static IEnumerable<DowntimeEvent> Placed(MachineAt machine, ShiftSegment segment, bool covered)
    {
        var cursor = segment.EndedAt;
        foreach (var stop in segment.Stops.Reverse())
        {
            if (covered && stop.Reason == Breakdown)
            {
                continue;
            }

            var start = cursor.AddMinutes(-stop.Minutes);
            start = start < segment.StartedAt ? segment.StartedAt : start;
            if (start < cursor)
            {
                yield return DowntimeEvent.OfStop(machine, start, cursor, CauseOf(stop.Reason));
            }

            cursor = start;
        }
    }

    private static string CauseOf(string reason) => reason switch
    {
        Breakdown => DowntimeCauses.Mechanical,
        "weather" => DowntimeCauses.Weather,
        "no_material" => DowntimeCauses.NoMaterial,
        _ => DowntimeCauses.Operational,
    };
}
