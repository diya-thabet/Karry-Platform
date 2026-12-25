using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A machine's meter around an instant, from the current versions of its shift entries (through the portal's reader, RLS).</summary>
public sealed class ShiftMeterReadings(IShiftEntryReader reader) : IShiftMeterReadings
{
    public async Task<MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var points = new List<MeterReadingPoint>();
        await foreach (var page in reader.PagesAsync(new EntryQuery(null, EntryReading.MaxLimit) { AssetId = assetId }, cancellationToken).ConfigureAwait(false))
        {
            points.AddRange(page.Where(e => e.MeterKind == meterKind && !e.Estimated).SelectMany(PointsOf));

            // Newest first: once a page reaches back before the instant, the older ones only say what is further away.
            if (points.Exists(p => p.At <= instant))
            {
                break;
            }
        }

        return new MeterBracket(
            points.Where(p => p.At <= instant).OrderByDescending(p => p.At).FirstOrDefault(),
            points.Where(p => p.At > instant).OrderBy(p => p.At).FirstOrDefault());
    }

    private static MeterReadingPoint[] PointsOf(ShiftEntryVersion entry)
    {
        var start = new MeterReadingPoint(entry.StartedAt, entry.StartValue);
        return entry.EndedAt is { } ended && entry.EndValue is { } end ? [start, new MeterReadingPoint(ended, end)] : [start];
    }
}
