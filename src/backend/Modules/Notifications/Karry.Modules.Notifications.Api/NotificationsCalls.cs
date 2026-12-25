using Karry.Modules.Notifications.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Notifications.Api;

/// <summary>What the caller's list needs: which page, the tag of the page they have, the response (its <c>ETag</c>), the notifications.</summary>
internal sealed class MyNoticesCall
{
    [FromQuery(Name = "unread")]
    public bool? Unread { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    [FromHeader(Name = "If-None-Match")]
    public string? IfNoneMatch { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public NotificationReading Notifications { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

/// <summary>What a choice of the caller needs: the notice type and the channel, and the settings.</summary>
internal sealed class PreferenceCall
{
    [FromRoute(Name = "noticeType")]
    public required string NoticeType { get; init; }

    [FromRoute(Name = "channel")]
    public required string Channel { get; init; }

    [FromServices]
    public NoticeSettings Settings { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}
