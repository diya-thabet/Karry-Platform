using Karry.BuildingBlocks.Api;
using Karry.Modules.Integrity.Application;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Integrity.Api;

/// <summary>What a step of a settlement needs: the flag and the version the caller saw, the response (its <c>ETag</c>), the settlements.</summary>
internal sealed class SettlementCall
{
    [FromRoute(Name = "flagId")]
    public Guid FlagId { get; init; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public FlagSettlements Settlements { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    /// <summary>The flag at the version of <c>If-Match</c>; a malformed header is the error.</summary>
    public Result<SeenFlag> Seen()
    {
        var expected = RecordVersionHttp.Expected(IfMatch);
        return expected.IsSuccess ? new SeenFlag(FlagId, expected.Value) : expected.Error;
    }
}

/// <summary>What a change of a rule's settings needs: the rule and the version of the form, the response, the settings.</summary>
internal sealed class RuleCall
{
    [FromRoute(Name = "rule")]
    public required string Rule { get; init; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public RuleSettingOperations Rules { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

/// <summary>A search of flags as it is asked for, in the query string.</summary>
internal sealed class FlagSearchCall
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "rule")]
    public string? Rule { get; init; }

    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    [FromQuery(Name = "subjectType")]
    public string? SubjectType { get; init; }

    [FromQuery(Name = "subjectId")]
    public Guid? SubjectId { get; init; }

    [FromQuery(Name = "cursor")]
    public Guid? Cursor { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    public FlagSearch Search() => new()
    {
        SiteId = SiteId,
        Rule = Rule,
        Status = Status,
        SubjectType = SubjectType,
        SubjectId = SubjectId,
        Cursor = Cursor,
        Limit = Limit,
    };
}
