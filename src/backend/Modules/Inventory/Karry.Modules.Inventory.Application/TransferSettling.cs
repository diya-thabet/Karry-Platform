using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// US-P5-INV-10: what was missing or damaged arrived after all, went back, or is written off, and what came on top was
/// looked into (ADR-0060 §7). By someone who neither sent nor received the goods.
/// </summary>
public sealed class TransferSettling(TransferPosting posting, StockAccess access)
{
    public Task<Result<StoreTransfer>> SettleAsync(StockTransferId id, TransferSettlementInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return posting.StepAsync(id, (transfer, route) => SettleAsync((transfer, route), input, cancellationToken), cancellationToken);
    }

    private async Task<Result<bool>> SettleAsync((StockTransfer Transfer, TransferRoute Route) what, TransferSettlementInput input, CancellationToken cancellationToken)
    {
        var (transfer, route) = what;
        if (!access.Settles(route.From) && !access.Settles(route.To))
        {
            return DifferenceRules.Forbidden;
        }

        var settling = transfer.Settling(input, access.Subject);
        if (!settling.IsSuccess)
        {
            return settling.Error;
        }

        transfer.Settle(posting.Clock, settling.Value, access.Subject);
        if (transfer.GoodsOf(settling.Value) is not { } goods)
        {
            return true;
        }

        var at = transfer.Settlements[^1].SettledAt;
        if (settling.Value.Outcome == DifferenceOutcome.WrittenOff)
        {
            posting.Lose(transfer, goods, at);
            return true;
        }

        var store = settling.Value.Outcome == DifferenceOutcome.Arrived ? route.To : route.From;
        return await posting.EnterAsync(transfer, (store, at), [goods], cancellationToken).ConfigureAwait(false);
    }
}
