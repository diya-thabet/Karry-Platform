using Karry.BuildingBlocks.Imports;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Karry.Modules.Inventory.Tests;

/// <summary>A file's rows as a test sends them: the cells of each, by column.</summary>
public sealed record SheetRows(IReadOnlyList<IReadOnlyDictionary<string, string>> Rows);

/// <summary>A route of the test host only: the opening-balances import run as the signed-in caller, as the import jobs do.</summary>
internal static class OpeningImportRoute
{
    public static async Task<IResult> CommitAsync([FromBody] SheetRows body, [FromServices] IEnumerable<IImportTarget> targets, bool commit, CancellationToken cancellationToken)
    {
        var import = targets.Single(target => target.Kind == "opening-balances");
        IReadOnlyList<ImportRow> rows =
        [
            .. body.Rows.Select((cells, index) => new ImportRow(
                index + 2, cells.ToDictionary(cell => cell.Key, cell => new ImportCell($"{cell.Key}{index + 2}", cell.Value), StringComparer.Ordinal))),
        ];
        var found = commit
            ? (await import.CommitAsync(rows, cancellationToken).ConfigureAwait(false)).Validation
            : await import.ValidateAsync(rows, cancellationToken).ConfigureAwait(false);
        return Results.Json(new { errors = found.Issues.Select(issue => new { issue.Row, issue.Column, issue.Code }) });
    }
}
