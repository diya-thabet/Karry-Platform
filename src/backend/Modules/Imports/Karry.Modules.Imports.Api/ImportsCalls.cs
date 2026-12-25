using Karry.Modules.Imports.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Imports.Api;

/// <summary>What an upload needs: the request (its body is the file), the kind of import and the file's name.</summary>
internal sealed class ImportUploadCall
{
    public HttpRequest Request { get; init; } = null!;

    [FromQuery(Name = "kind")]
    public string? Kind { get; init; }

    [FromQuery(Name = "fileName")]
    public string? FileName { get; init; }

    [FromServices]
    public ImportJobOperations Imports { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

/// <summary>Which issues of an import to list.</summary>
internal sealed class ImportIssuesCall
{
    [FromRoute(Name = "importId")]
    public Guid ImportId { get; init; }

    [FromQuery(Name = "severity")]
    public string? Severity { get; init; }

    [FromQuery(Name = "cursor")]
    public string? Cursor { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    [FromServices]
    public ImportJobOperations Imports { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

/// <summary>Which rows of an import's preview to list.</summary>
internal sealed class ImportRowsCall
{
    [FromRoute(Name = "importId")]
    public Guid ImportId { get; init; }

    [FromQuery(Name = "cursor")]
    public string? Cursor { get; init; }

    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }

    [FromServices]
    public ImportJobOperations Imports { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}
