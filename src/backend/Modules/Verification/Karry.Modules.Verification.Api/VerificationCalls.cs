using Karry.BuildingBlocks.Api;
using Karry.Modules.Verification.Application;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Verification.Api;

/// <summary>What every decision on one item needs: the item and the version the reviewer saw, the response (its <c>ETag</c>), the decisions.</summary>
internal sealed class ReviewItemCall
{
    [FromRoute(Name = "itemId")]
    public Guid ItemId { get; init; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public ReviewDecisions Decisions { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    /// <summary>The item at the version of <c>If-Match</c>; a malformed header is the error.</summary>
    public Result<SeenItem> Seen()
    {
        var expected = RecordVersionHttp.Expected(IfMatch);
        return expected.IsSuccess ? new SeenItem(ItemId, expected.Value) : expected.Error;
    }
}

/// <summary>A page of the queue as it is asked for: the filters, the tag of the page the caller has, the response and the reading.</summary>
internal sealed class ReviewQueueCall
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    [FromQuery(Name = "recordType")]
    public string? RecordType { get; init; }

    [FromQuery(Name = "cursor")]
    public Guid? Cursor { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    [FromQuery(Name = "overdue")]
    public bool? Overdue { get; init; }

    [FromQuery(Name = "sort")]
    public string? Sort { get; init; }

    [FromQuery(Name = "assetId")]
    public Guid? AssetId { get; init; }

    [FromQuery(Name = "producedBy")]
    public Guid? ProducedBy { get; init; }

    [FromQuery(Name = "flag")]
    public string? Flag { get; init; }

    [FromQuery(Name = "coveredFrom")]
    public DateTimeOffset? CoveredFrom { get; init; }

    [FromQuery(Name = "coveredBefore")]
    public DateTimeOffset? CoveredBefore { get; init; }

    [FromHeader(Name = "If-None-Match")]
    public string? IfNoneMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public ReviewReading Items { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public ReviewSearch Search() => new()
    {
        SiteId = SiteId,
        Status = Status,
        RecordType = RecordType,
        Cursor = Cursor,
        Limit = Limit,
        Overdue = Overdue ?? false,
        Sort = Sort,
        AssetId = AssetId,
        ProducedBy = ProducedBy,
        Flag = Flag,
        CoveredFrom = CoveredFrom,
        CoveredBefore = CoveredBefore,
    };
}
