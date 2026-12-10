using Karry.Modules.FieldOps.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A machine's meter around an instant, from the current versions of its latest shift entries (through the portal's reader, RLS).</summary>
public sealed class ShiftMeterReadings(IShiftEntryReader reader) : IShiftMeterReadings
{
    /// <summary>How many of the machine's latest entries are looked at.</summary>
    private const int Latest = 100;

    public async Task<MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var entries = await reader.SearchAsync(new EntryQuery(null, Latest) { AssetId = assetId }, cancellationToken).ConfigureAwait(false);
        var points = entries
            .Where(e => e.MeterKind == meterKind && !e.Estimated)
            .SelectMany(e => e.EndedAt is { } ended && e.EndValue is { } end
                ? new[] { new MeterReadingPoint(e.StartedAt, e.StartValue), new MeterReadingPoint(ended, end) }
                : [new MeterReadingPoint(e.StartedAt, e.StartValue)])
            .ToList();
        return new MeterBracket(
            points.Where(p => p.At <= instant).OrderByDescending(p => p.At).FirstOrDefault(),
            points.Where(p => p.At > instant).OrderBy(p => p.At).FirstOrDefault());
    }
}
