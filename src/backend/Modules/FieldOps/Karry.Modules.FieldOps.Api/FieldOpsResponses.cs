using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Api;

/// <summary>A page of shift entries (current versions), newest first; <c>nextCursor</c> asks for the next page.</summary>
public sealed record ShiftEntryListResponse(IReadOnlyList<ShiftEntryResponse> Items, Guid? NextCursor);

/// <summary>
/// An entry as it stands (<c>entry</c>) and every version it went through, oldest first; <c>previousOnMeter</c> is the
/// segment before it on the same meter as it stands, when the caller sees its site.
/// </summary>
public sealed record ShiftEntryDetailResponse(ShiftEntryResponse Entry, IReadOnlyList<ShiftEntryResponse> Versions)
{
    public ShiftEntryResponse? PreviousOnMeter { get; init; }
}

/// <summary>The shift an entry was resolved to when its start arrived (ADR-0034 §2).</summary>
public sealed record EntryShiftResponse(DateOnly Date, string Code, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>Where the tablet was (WGS 84 degrees, accuracy in metres); null when location access was refused.</summary>
public sealed record EntryLocationResponse(decimal Latitude, decimal Longitude, int AccuracyM)
{
    public static EntryLocationResponse? From(Position? position) => position is null ? null : new(position.Latitude, position.Longitude, position.AccuracyM);
}

/// <summary>A stoppage during the segment.</summary>
public sealed record StoppageResponse(string Reason, int Minutes);

/// <summary>
/// One version of a shift entry. Meter values come with the meter's kind and unit (<c>h</c> or <c>km</c>), never bare
/// (ADR-0025); <c>usage</c> is end − start once the entry is closed.
/// </summary>
public sealed record ShiftEntryResponse(
    Guid Id, int Version, string Status, Guid SiteId, Guid AssetId, Guid MeterId, string MeterKind, string Unit, Guid OperatorId,
    int SegmentNo, Guid? PreviousEntryId, EntryShiftResponse? Shift, DateTimeOffset StartedAt, decimal StartValue, int FuelStartPercent,
    string StartPhoto, EntryLocationResponse? StartLocation, DateTimeOffset? EndedAt, decimal? EndValue, decimal? Usage, int? FuelEndPercent, string? EndPhoto,
    EntryLocationResponse? EndLocation,
    IReadOnlyList<StoppageResponse> Stoppages, string? Remarks, bool Estimated, IReadOnlyList<string> Flags, Guid EnvelopeId, Guid DeviceId,
    DateTimeOffset ReceivedAt)
{
    public static ShiftEntryResponse From(ShiftEntryVersion e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var shift = e is { ShiftDate: { } date, ShiftCode: { } code, ShiftStartsAt: { } starts, ShiftEndsAt: { } ends } ? new EntryShiftResponse(date, code, starts, ends) : null;
        return new ShiftEntryResponse(
            e.RootId, e.Version, EntryReading.StatusCode(e.Status), e.SiteId, e.AssetId, e.MeterId, e.MeterKind, e.MeterKind == "hours" ? "h" : "km", e.OperatorId,
            e.SegmentNo, e.PreviousRootId, shift, e.StartedAt, e.StartValue, e.FuelStartPercent,
            e.StartPhoto, EntryLocationResponse.From(e.StartPosition), e.EndedAt, e.EndValue, e.EndValue - e.StartValue, e.FuelEndPercent, e.EndPhoto,
            EntryLocationResponse.From(e.EndPosition),
            [.. e.Stoppages.Select(s => new StoppageResponse(s.Reason, s.Minutes))], e.Remarks, e.Estimated, e.Flags, e.EnvelopeId, e.DeviceId,
            e.ReceivedAt);
    }
}

/// <summary>Checklists: the newest version per asset type (list), or every version of one type, newest first.</summary>
public sealed record ChecklistListResponse(IReadOnlyList<ChecklistResponse> Items);

/// <summary>An item: its text per language (<c>fr</c>, <c>en</c>, <c>ar</c>, <c>emk</c>, <c>nqo</c>), critical, photo on Not OK.</summary>
public sealed record ChecklistItemResponse(string Code, IReadOnlyDictionary<string, string> Texts, bool Critical, bool PhotoOnNotOk);

/// <summary>A published version of an asset type's checklist (ADR-0035 §2); <c>required</c>: answered before every start.</summary>
public sealed record ChecklistResponse(
    Guid Id, string AssetType, int Version, bool Required, IReadOnlyList<ChecklistItemResponse> Items, DateTimeOffset PublishedAt)
{
    public static ChecklistResponse From(ChecklistTemplate c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new(c.Id.Value, c.AssetType, c.Version, c.Required, [.. c.Items.Select(i => new ChecklistItemResponse(i.Code, i.Texts, i.Critical, i.PhotoOnNotOk))], c.PublishedAt);
    }
}

/// <summary>A released hold (ADR-0035 §5): when, by whom and why the machine may run again.</summary>
public sealed record HoldReleaseResponse(Guid HoldId, Guid AssetId, DateTimeOffset ReleasedAt, string? ReleasedBy, string Reason);

/// <summary>Held machines, newest first.</summary>
public sealed record HoldListResponse(IReadOnlyList<HoldResponse> Items);

/// <summary>
/// A hold (ADR-0035 §4): the machine (and its code), the site where the checklist was signed, the critical items answered
/// Not OK, when and by whom; <c>release</c> once a manager released it.
/// </summary>
public sealed record HoldResponse(
    Guid Id, Guid AssetId, string? AssetCode, Guid SiteId, Guid SubmissionId, IReadOnlyList<string> Items, DateTimeOffset OpenedAt, Guid OpenedBy, HoldReleaseResponse? Release)
{
    public static HoldResponse From(HoldView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var h = view.Hold;
        return new(h.Id.Value, h.AssetId, view.AssetCode, h.SiteId, h.SubmissionId, h.Items, h.OpenedAt, h.OpenedBy, view.Release?.ToResponse());
    }
}

internal static class HoldReleaseResponses
{
    public static HoldReleaseResponse ToResponse(this SafetyHoldRelease release) =>
        new(release.Id.Value, release.AssetId, release.ReleasedAt, release.ReleasedBy, release.Reason);
}
