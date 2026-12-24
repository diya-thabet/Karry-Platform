using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when a transfer arrives.</summary>
public sealed record TransferReceiptRequest
{
    public IReadOnlyList<ArrivedLineInput>? Lines { get; init; }

    /// <summary>What came and was not sent.</summary>
    public IReadOnlyList<ExtraGoods>? Extra { get; init; }
}

/// <summary>
/// US-P5-INV-09 AC2, INV-10: goods leave the sender at what they are worth there, are on the road, and enter the receiver
/// at exactly that (ADR-0060 §1, §2). What is missing or damaged stays on the road until it is settled.
/// </summary>
public sealed class TransferMoving(TransferPosting posting, TransferParties parties, StockAccess access)
{
    public Task<Result<StoreTransfer>> CancelAsync(StockTransferId id, CancellationToken cancellationToken) =>
        posting.StepAsync(
            id,
            async (transfer, route) =>
            {
                var sender = await SenderAsync(route, cancellationToken).ConfigureAwait(false);
                return sender.IsSuccess ? transfer.Cancel(posting.Clock, access.Subject) : sender.Error;
            },
            cancellationToken);

    public Task<Result<StoreTransfer>> DispatchAsync(StockTransferId id, CancellationToken cancellationToken) =>
        posting.StepAsync(id, (transfer, route) => LeaveAsync(transfer, route, cancellationToken), cancellationToken);

    public Task<Result<StoreTransfer>> ReceiveAsync(StockTransferId id, TransferReceiptRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return posting.StepAsync(id, (transfer, route) => ArriveAsync((transfer, route.To), request, cancellationToken), cancellationToken);
    }

    private async Task<Result<bool>> LeaveAsync(StockTransfer transfer, TransferRoute route, CancellationToken cancellationToken)
    {
        var sender = await SenderAsync(route, cancellationToken).ConfigureAwait(false);
        if (!sender.IsSuccess)
        {
            return sender.Error;
        }

        if (transfer.Status != TransferStatus.Prepared)
        {
            return StockTransfer.NotPrepared;
        }

        var currency = await parties.CurrencyAsync(route, cancellationToken).ConfigureAwait(false);
        if (!currency.IsSuccess)
        {
            return currency.Error;
        }

        if (currency.Value != transfer.Currency)
        {
            return StockBalance.CurrencyChanged;
        }

        var taken = await posting.TakeAsync(transfer, route.From, cancellationToken).ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return taken.Error;
        }

        var left = transfer.Dispatch(posting.Clock, taken.Value, access.Subject);
        posting.Leave(transfer);
        return left;
    }

    private async Task<Result<bool>> ArriveAsync((StockTransfer Transfer, Warehouse To) what, TransferReceiptRequest request, CancellationToken cancellationToken)
    {
        var (transfer, to) = what;
        var receiver = access.Reads(to) ? await access.ReceivingAsync(to.Id, cancellationToken).ConfigureAwait(false) : StockAccess.ReceiveForbidden;
        if (!receiver.IsSuccess)
        {
            return receiver.Error;
        }

        var extra = ExtraGoods.Tidy(request.Extra);
        if (!extra.IsSuccess)
        {
            return extra.Error;
        }

        var arriving = transfer.Arriving(request.Lines ?? [], extra.Value);
        if (!arriving.IsSuccess)
        {
            return arriving.Error;
        }

        transfer.Receive(posting.Clock, arriving.Value.Arrival, access.Subject);
        return await posting.EnterAsync(transfer, (to, transfer.ReceivedAt!.Value), arriving.Value.Good, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whoever sees the transfer only from the receiver's side is told that they do not send it.</summary>
    private async Task<Result<Warehouse>> SenderAsync(TransferRoute route, CancellationToken cancellationToken) =>
        access.Reads(route.From) ? await access.SendingAsync(route.From.Id, cancellationToken).ConfigureAwait(false) : StockTransfer.Forbidden;
}
