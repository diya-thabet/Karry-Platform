using Karry.Modules.FieldOps.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>A shift's entries for documents (ADR-0040): the current versions, through the portal's reader (RLS).</summary>
public sealed class ShiftEntriesOfShift(IShiftEntryReader reader) : IShiftEntriesOfShift
{
    public async Task<IReadOnlyList<ShiftReportEntry>> OfShiftAsync(Guid siteId, DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken)
    {
        var versions = await reader.SearchAsync(
            new EntryQuery(null, IShiftEntriesOfShift.MaxEntries + 1) { SiteId = siteId, ShiftDate = shiftDate, ShiftCode = shiftCode }, cancellationToken)
            .ConfigureAwait(false);
        return [.. versions.OrderBy(v => v.StartedAt).ThenBy(v => v.RootId).Select(v => new ShiftReportEntry
        {
            RootId = v.RootId,
            Version = v.Version,
            AssetId = v.AssetId,
            OperatorId = v.OperatorId,
            MeterKind = v.MeterKind,
            StartedAt = v.StartedAt,
            StartValue = v.StartValue,
            EndedAt = v.EndedAt,
            EndValue = v.EndValue,
            Status = v.Status.ToString().ToLowerInvariant(),
            Flags = v.Flags,
            EnvelopeId = v.EnvelopeId,
            CorrectedBy = v.CorrectedBy,
            Estimated = v.Estimated,
            DeviceId = v.DeviceId,
        })];
    }
}
