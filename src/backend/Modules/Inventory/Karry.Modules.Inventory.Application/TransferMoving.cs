using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when a transfer arrives.</summary>
public sealed record TransferReceiptRequest
{
    public IReadOnlyList<ArrivedLineInput>? Lines { get; init; }
}

/// <summary>The stock a transfer leaves and enters.</summary>
public sealed record TransferStock(IStockStore Stock, StockTaking Taking, StockPutting Putting, TimeProvider Clock);

/// <summary>
/// US-P5-INV-09 AC2, INV-10: goods leave the sender at what they are worth there, are on the road, and enter the receiver
/// at exactly that (ADR-0060 §1, §2). Each step is read and posted under the company's posting lock.
/// </summary>
public sealed class TransferMoving(TransferStock moved, ITransferStore transfers, TransferView view, TransferParties parties, StockAccess access)
{
    public Task<Result<StoreTransfer>> CancelAsync(StockTransferId id, CancellationToken cancellationToken) =>
        StepAsync(
            id,
            async (transfer, route) =>
            {
                var sender = await SenderAsync(route, cancellationToken).ConfigureAwait(false);
                return sender.IsSuccess ? transfer.Cancel(moved.Clock, view.Subject) : sender.Error;
            },
            cancellationToken);

    public Task<Result<StoreTransfer>> DispatchAsync(StockTransferId id, CancellationToken cancellationToken) =>
        StepAsync(id, (transfer, route) => LeaveAsync(transfer, route, cancellationToken), cancellationToken);

    public Task<Result<StoreTransfer>> ReceiveAsync(StockTransferId id, TransferReceiptRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StepAsync(id, (transfer, route) => ArriveAsync((transfer, route.To), request.Lines ?? [], cancellationToken), cancellationToken);
    }

    private Task<Result<StoreTransfer>> StepAsync(StockTransferId id, Func<StockTransfer, TransferRoute, Task<Result<bool>>> step, CancellationToken cancellationToken) =>
        moved.Stock.PostingAsync(
            async () =>
            {
                var found = await view.FindAsync(id, cancellationToken).ConfigureAwait(false);
                if (!found.IsSuccess)
                {
                    return found.Error;
                }

                var (transfer, route) = found.Value;
                var done = await step(transfer, route).ConfigureAwait(false);
                if (!done.IsSuccess)
                {
                    return done.Error;
                }

                return await moved.Stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? Result.Success(view.Of(transfer, route)) : RecordVersions.Conflict;
            },
            cancellationToken);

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

        var taken = await moved.Taking.TakeAsync(route.From, [.. transfer.Lines.Select(line => line.Entered)], (transfer.Currency, ArchivedToo: false), cancellationToken).ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return taken.Error;
        }

        var left = transfer.Dispatch(moved.Clock, taken.Value, view.Subject);
        Post(transfer, transfer.Lines);
        return left;
    }

    private async Task<Result<bool>> ArriveAsync((StockTransfer Transfer, Warehouse To) what, IReadOnlyList<ArrivedLineInput> lines, CancellationToken cancellationToken)
    {
        var (transfer, to) = what;
        var receiver = access.Reads(to) ? await access.ReceivingAsync(to.Id, cancellationToken).ConfigureAwait(false) : StockAccess.ReceiveForbidden;
        if (!receiver.IsSuccess)
        {
            return receiver.Error;
        }

        var arriving = transfer.Arriving(lines);
        if (!arriving.IsSuccess)
        {
            return arriving.Error;
        }

        var placed = await moved.Putting.CheckBinsAsync(to.Id, arriving.Value.Select(line => line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        // Off the road before it is put away: a piece is never in two places, and the store asks whether it is.
        transfer.Receive(moved.Clock, arriving.Value, view.Subject);
        Post(transfer, arriving.Value);
        return await parties.ValuedInAsync(to, transfer.Currency, cancellationToken).ConfigureAwait(false)
            ? await moved.Putting.PutAsync(to, arriving.Value, transfer.Currency, cancellationToken).ConfigureAwait(false)
            : StockBalance.CurrencyChanged;
    }

    /// <summary>The ledger of the store the goods left or entered, and the same on the road the other way round.</summary>
    private void Post(StockTransfer transfer, IReadOnlyList<TransferLine> lines)
    {
        foreach (var (line, at) in lines.Select((line, at) => (line, at)))
        {
            foreach (var entry in StockEntry.Transferred(moved.Clock, transfer, line))
            {
                moved.Stock.Add(entry);
                transfers.Add(TransitEntry.Against(moved.Clock, transfer, at, entry));
            }
        }
    }

    /// <summary>Whoever sees the transfer only from the receiver's side is told that they do not send it.</summary>
    private async Task<Result<Warehouse>> SenderAsync(TransferRoute route, CancellationToken cancellationToken) =>
        access.Reads(route.From) ? await access.SendingAsync(route.From.Id, cancellationToken).ConfigureAwait(false) : StockTransfer.Forbidden;
}
