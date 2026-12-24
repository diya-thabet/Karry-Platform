using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when unused parts come back.</summary>
public sealed record StockReturnRequest
{
    public IReadOnlyList<ReturnLineInput>? Lines { get; init; }
}

/// <summary>A return with the site of its store.</summary>
public sealed record StoreReturn(StockReturn Return, Guid SiteId);

/// <summary>
/// US-P5-INV-06: unused parts come back to the store they left, against the issue they left on (ADR-0058 §7). Whoever
/// issues from the store takes them back, whatever became of the work order since.
/// </summary>
public sealed class StockReturning(IStockStore stock, StockPutting putting, ReceiptPoster poster, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    public static readonly Error LinesInvalid = Error.Validation("inventory.return_lines_invalid", "A return has 1 to 100 lines.");

    public static readonly Error IssueNotFound = Error.NotFound("inventory.issue_not_found", "No such issue from this store.");

    public async Task<Result<StoreReturn>> ReturnAsync(WarehouseId warehouse, StockIssueId issueId, StockReturnRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.IssuingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (request.Lines is not { Count: > 0 and <= MaxLines } lines)
        {
            return LinesInvalid;
        }

        var issue = await stock.FindIssueAsync(issueId, cancellationToken).ConfigureAwait(false);
        return issue?.WarehouseId == warehouse
            ? await stock.PostingAsync(() => PostAsync(store.Value, (issue, lines), cancellationToken), cancellationToken).ConfigureAwait(false)
            : IssueNotFound;
    }

    public async Task<Result<IReadOnlyList<StoreReturn>>> ReturnsAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var returns = await stock.ReturnsAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<StoreReturn>>([.. returns.Select(one => new StoreReturn(one, store.Value.SiteId))]);
    }

    private async Task<Result<StoreReturn>> PostAsync(Warehouse store, (StockIssue Issue, IReadOnlyList<ReturnLineInput> Lines) what, CancellationToken cancellationToken)
    {
        var placed = await putting.CheckBinsAsync(store.Id, what.Lines.Select(line => line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        // The site changed its currency since: what left in the old one has no value in the new one that is not a guess.
        if (await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false) != what.Issue.Currency)
        {
            return StockBalance.CurrencyChanged;
        }

        // Read under the posting lock: two returns of the last unit at once never both pass.
        var lines = await LinesAsync(what, cancellationToken).ConfigureAwait(false);
        if (!lines.IsSuccess)
        {
            return lines.Error;
        }

        var put = await putting.PutAsync(store, lines.Value, what.Issue.Currency, cancellationToken).ConfigureAwait(false);
        if (!put.IsSuccess)
        {
            return put.Error;
        }

        var returned = StockReturn.Post(clock, what.Issue, lines.Value, access.Subject);
        foreach (var entry in returned.Lines.SelectMany(line => StockEntry.Returned(clock, returned, line)))
        {
            stock.Add(entry);
        }

        stock.Add(returned);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreReturn(returned, store.SiteId) : RecordVersions.Conflict;
    }

    private async Task<Result<IReadOnlyList<ReturnLine>>> LinesAsync((StockIssue Issue, IReadOnlyList<ReturnLineInput> Lines) what, CancellationToken cancellationToken)
    {
        var earlier = (await stock.ReturnsOfAsync(what.Issue.Id, cancellationToken).ConfigureAwait(false)).SelectMany(one => one.Lines).ToList();
        var lines = new List<ReturnLine>(what.Lines.Count);
        foreach (var input in what.Lines)
        {
            var line = ReturnRules.Line(what.Issue, earlier.Concat(lines), input);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            lines.Add(line.Value);
        }

        return lines;
    }
}
