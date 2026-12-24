using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Where an issue goes once looked up, and why it would not be offered any more (a closed work order, a machine out of service); null when it would.</summary>
public sealed record FoundTarget(IssueTarget Target, Error? Unusable);

/// <summary>On whose word an issue is posted: the person, and the issue they signed on a tablet when there is one.</summary>
public sealed record IssueWord(string? Actor, SignedIssueId? SignedIssue = null);

/// <summary>
/// The posting of an issue, the same for one made in the portal and one signed on a tablet (ADR-0058 §1, ADR-0059 §1):
/// what it takes and its ledger entries. Saving, and the posting lock, are the caller's.
/// </summary>
public sealed class IssuePosting(IStockStore stock, StockTaking taking, ReceiptPoster poster, IssueTargets targets, TimeProvider clock)
{
    public async Task<Result<FoundTarget>> FindAsync(SignedTarget asked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (asked.WorkOrderId is { } orderId)
        {
            return await targets.WorkOrders.FindAsync(orderId, cancellationToken).ConfigureAwait(false) is { } order
                ? new FoundTarget(new IssueTarget(orderId, order.AssetId, asked.Reason), order.OpenForParts ? null : IssueTarget.WorkOrderUnusable)
                : IssueTarget.WorkOrderUnusable;
        }

        return asked.AssetId is { } assetId && await targets.Assets.FindAsync(assetId, cancellationToken).ConfigureAwait(false) is { } machine
            ? new FoundTarget(new IssueTarget(null, machine.AssetId, asked.Reason), machine.Disposed ? IssueTarget.AssetUnusable : null)
            : IssueTarget.AssetUnusable;
    }

    /// <summary>Takes the lines and adds the issue with its entries; when it fails, what was touched must be forgotten. Parts already handed over are taken even of an item no longer in use.</summary>
    public async Task<Result<StockIssue>> PostAsync(Warehouse store, (IssueTarget Target, IReadOnlyList<IssueLineInput> Lines) what, IssueWord word, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(word);
        var currency = await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false);
        var taken = await taking.TakeAsync(store, what.Lines, (currency, ArchivedToo: word.SignedIssue is not null), cancellationToken).ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return taken.Error;
        }

        var issue = StockIssue.Post(clock, store, new IssueContent(what.Target, currency, taken.Value), (word.Actor, word.SignedIssue));
        foreach (var entry in issue.Lines.SelectMany(line => StockEntry.Issued(clock, issue, line)))
        {
            stock.Add(entry);
        }

        stock.Add(issue);
        return issue;
    }
}
