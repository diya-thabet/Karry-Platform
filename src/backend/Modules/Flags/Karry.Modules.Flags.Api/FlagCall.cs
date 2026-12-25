using System.Security.Claims;
using Karry.Modules.Flags.Application;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Flags.Api;

/// <summary>What a change of a flag needs besides its value: which flag, and the operator who asks.</summary>
internal sealed class FlagCall
{
    [FromRoute(Name = "key")]
    public required string Key { get; init; }

    public ClaimsPrincipal Caller { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public FlagChange Asks(SetFlag request) => new(Key, request, Caller.FindFirst("sub")?.Value);
}
