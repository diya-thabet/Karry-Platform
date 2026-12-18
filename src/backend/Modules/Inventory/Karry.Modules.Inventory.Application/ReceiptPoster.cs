using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// Puts counted lines into a store: the balances, the lots and serial numbers, the ledger entries and the receipt that
/// tells of them (ADR-0057). Saving, and the posting lock around it, are the caller's.
/// </summary>
public sealed class ReceiptPoster(IStockStore stock, IStockItemStore items, StockDirectory directory, StockAccess access, BinPosting binning, TimeProvider clock)
{
    public async Task<Result<GoodsReceipt>> PostAsync(
        Warehouse store, ReceiptHeader header, (IReadOnlyList<ReceiptLine> Lines, Guid? OpeningId) counted, CancellationToken cancellationToken)
    {
        var year = header.ReceivedOn.Year;
        var content = new ReceiptContent
        {
            Header = header,
            Number = new ReceiptNumber(year, await stock.NextSequenceAsync(year, cancellationToken).ConfigureAwait(false)),
            Currency = await CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false),
            Lines = counted.Lines,
            OpeningId = counted.OpeningId,
        };
        var receipt = GoodsReceipt.Post(clock, store, content, access.Subject);
        var added = await AddToBalancesAsync(store, receipt, cancellationToken).ConfigureAwait(false);
        if (!added.IsSuccess)
        {
            return added.Error;
        }

        var kept = await new BatchPosting(stock, clock).AddAsync(store, receipt, cancellationToken).ConfigureAwait(false);
        if (!kept.IsSuccess)
        {
            return kept.Error;
        }

        await binning.AddAsync(store, receipt, cancellationToken).ConfigureAwait(false);

        stock.Add(receipt);
        return receipt;
    }

    /// <summary>Each line checked against its item; a posting makes it an item that has had stock (ADR-0057 §7).</summary>
    public async Task<Result<IReadOnlyList<ReceiptLine>>> CountAsync(Warehouse store, IReadOnlyList<ReceiptLineInput> lines, bool markStocked, CancellationToken cancellationToken)
    {
        var placed = await binning.CheckAsync(store.Id, lines, cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        var counted = new List<ReceiptLine>(lines.Count);
        foreach (var input in lines)
        {
            if (await items.FindAsync(new StockItemId(input.ItemId), cancellationToken).ConfigureAwait(false) is not { } item)
            {
                return StockRules.ItemUnusable;
            }

            var line = StockRules.Line(item, input);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            if (markStocked)
            {
                item.MarkStocked(clock);
            }

            counted.Add(line.Value);
        }

        return counted;
    }

    /// <summary>The currency of the store's site, else the company's (ADR-0057 §4).</summary>
    public async Task<string> CurrencyOfAsync(Warehouse store, CancellationToken cancellationToken)
    {
        if (await directory.Sites.OfSiteAsync(store.SiteId, cancellationToken).ConfigureAwait(false) is { } own)
        {
            return own;
        }

        var company = await directory.Tenants.FindAsync(store.TenantId, cancellationToken).ConfigureAwait(false);
        return company?.Currency ?? throw new InvalidOperationException("The company of the store is not known.");
    }

    private async Task<Result<bool>> AddToBalancesAsync(Warehouse store, GoodsReceipt receipt, CancellationToken cancellationToken)
    {
        var balances = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(b => b.ItemId);
        foreach (var line in receipt.Lines)
        {
            var place = new StockPlace(store.Id, new StockItemId(line.ItemId));
            var amount = new StockAmount { Quantity = line.Quantity, Unit = line.Unit, Value = line.Value, Currency = receipt.Currency };
            if (!balances.TryGetValue(place.ItemId, out var balance))
            {
                balance = StockBalance.Empty(clock, store, place, amount);
                balances.Add(place.ItemId, balance);
                stock.Add(balance);
            }

            var received = balance.Receive(amount);
            if (!received.IsSuccess)
            {
                return received.Error;
            }

            foreach (var entry in StockEntry.Received(clock, receipt, line))
            {
                stock.Add(entry);
            }
        }

        return true;
    }
}
