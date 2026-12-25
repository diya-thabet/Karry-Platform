using Karry.Modules.FieldOps.Application;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.FieldOps.Api;

/// <summary>A search of the shift entries as it is asked for, in the query string (<see cref="EntrySearch"/>).</summary>
internal sealed class EntrySearchCall
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "shiftDate")]
    public DateOnly? ShiftDate { get; init; }

    [FromQuery(Name = "shiftCode")]
    public string? ShiftCode { get; init; }

    [FromQuery(Name = "assetId")]
    public Guid? AssetId { get; init; }

    [FromQuery(Name = "operatorId")]
    public Guid? OperatorId { get; init; }

    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    [FromQuery(Name = "flagged")]
    public bool? Flagged { get; init; }

    [FromQuery(Name = "cursor")]
    public Guid? Cursor { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    [FromQuery(Name = "ids")]
    public Guid[]? Ids { get; init; }

    [FromQuery(Name = "from")]
    public DateOnly? From { get; init; }

    [FromQuery(Name = "to")]
    public DateOnly? To { get; init; }

    public EntrySearch Search() => new()
    {
        SiteId = SiteId,
        ShiftDate = ShiftDate,
        ShiftCode = ShiftCode,
        AssetId = AssetId,
        OperatorId = OperatorId,
        Status = Status,
        Flagged = Flagged,
        Cursor = Cursor,
        Limit = Limit,
        Ids = Ids is { Length: > 0 } ? Ids : null,
        From = From,
        To = To,
    };
}

/// <summary>A photo of an entry: the entry and the photo's hash, with or without its <c>sha256:</c> prefix.</summary>
internal sealed class EntryPhotoCall
{
    [FromRoute(Name = "entryId")]
    public required Guid EntryId { get; init; }

    [FromRoute(Name = "sha256")]
    public required string Sha256 { get; init; }
}
