using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Persistence port of the stock: entries, balances and receipts (the caller's unit of work, RLS).</summary>
public interface IStockStore
{
    /// <summary>
    /// Runs <paramref name="post"/> in one transaction while no other posting of the company runs (ADR-0057 §8); what it
    /// saved is kept only when it succeeds.
    /// </summary>
    Task<Result<T>> PostingAsync<T>(Func<Task<Result<T>>> post, CancellationToken cancellationToken);

    /// <summary>The store's balances (tracked, so that a posting changes them).</summary>
    Task<IReadOnlyList<StockBalance>> BalancesAsync(WarehouseId store, CancellationToken cancellationToken);

    /// <summary>The store's lots (tracked, so that a posting changes them).</summary>
    Task<IReadOnlyList<StockLot>> LotsAsync(WarehouseId store, CancellationToken cancellationToken);

    /// <summary>The pieces of an item in stock, in every store of the company.</summary>
    Task<IReadOnlyList<StockSerial>> SerialsAsync(StockItemId item, CancellationToken cancellationToken);

    Task<IReadOnlyList<GoodsReceipt>> ReceiptsAsync(WarehouseId store, CancellationToken cancellationToken);

    Task<GoodsReceipt?> FindReceiptAsync(GoodsReceiptId id, CancellationToken cancellationToken);

    Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken);

    void Add(GoodsReceipt receipt);

    void Add(StockEntry entry);

    void Add(StockBalance balance);

    void Add(StockLot lot);

    void Add(StockSerial serial);

    /// <summary>Saves everything tracked; false, with nothing saved, when an item changed meanwhile.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>What is asked when goods arrive.</summary>
public sealed record ReceiptInput
{
    public string? Supplier { get; init; }

    public string? Reference { get; init; }

    public DateOnly ReceivedOn { get; init; }

    public string? Note { get; init; }

    public IReadOnlyList<ReceiptLineInput>? Lines { get; init; }
}

/// <summary>A balance with the item it is of, and the site of its store.</summary>
public sealed record StockLine(StockBalance Balance, StockItem Item, Guid SiteId)
{
    public IReadOnlyList<StockLot> Lots { get; init; } = [];
}

/// <summary>A receipt with the site of its store.</summary>
public sealed record StoreReceipt(GoodsReceipt Receipt, Guid SiteId);

/// <summary>Other modules' answers the stock needs.</summary>
public sealed record StockDirectory(ISiteCurrencies Sites, ITenantDirectory Tenants);

/// <summary>US-P5-INV-04, 08: goods received into a store, and what the store holds.</summary>
public sealed class StockReceiving(IStockStore stock, IStockItemStore items, StockDirectory directory, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    public static readonly Error LinesInvalid = Error.Validation("inventory.receipt_lines_invalid", "A receipt has 1 to 100 lines.");

    public static readonly Error ReceiptNotFound = Error.NotFound("inventory.receipt_not_found", "No such receipt in this store.");

    public async Task<Result<StoreReceipt>> ReceiveAsync(WarehouseId warehouse, ReceiptInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        // Looked up first: someone who does not see the store learns nothing from what is wrong with the request.
        var store = await access.ReceivingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (input.Lines is not { Count: > 0 and <= MaxLines } lines)
        {
            return LinesInvalid;
        }

        // Tomorrow somewhere is still today elsewhere: a day ahead of UTC is allowed.
        var header = HeaderOf(input).Checked(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(1));
        return header.IsSuccess
            ? await stock.PostingAsync(() => PostAsync(store.Value, header.Value, lines, cancellationToken), cancellationToken).ConfigureAwait(false)
            : header.Error;
    }

    public Task<Result<IReadOnlyList<StockLine>>> HeldAsync(WarehouseId warehouse, CancellationToken cancellationToken) =>
        InStoreAsync<IReadOnlyList<StockLine>>(warehouse, async store =>
        {
            var balances = await stock.BalancesAsync(warehouse, cancellationToken).ConfigureAwait(false);
            var lots = await stock.LotsAsync(warehouse, cancellationToken).ConfigureAwait(false);
            var known = (await items.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.Id);
            return Result.Success<IReadOnlyList<StockLine>>(
                [.. balances.Select(balance => new StockLine(balance, known[balance.ItemId], store.SiteId) { Lots = LotsOf(balance.ItemId, lots) })
                    .OrderBy(line => line.Item.Code, StringComparer.Ordinal)]);
        }, cancellationToken);

    public Task<Result<IReadOnlyList<StoreReceipt>>> ReceiptsAsync(WarehouseId warehouse, CancellationToken cancellationToken) =>
        InStoreAsync<IReadOnlyList<StoreReceipt>>(warehouse, async store =>
        {
            var receipts = await stock.ReceiptsAsync(warehouse, cancellationToken).ConfigureAwait(false);
            return Result.Success<IReadOnlyList<StoreReceipt>>([.. receipts.Select(receipt => new StoreReceipt(receipt, store.SiteId))]);
        }, cancellationToken);

    public Task<Result<StoreReceipt>> ReceiptAsync(WarehouseId warehouse, GoodsReceiptId id, CancellationToken cancellationToken) =>
        InStoreAsync<StoreReceipt>(warehouse, async store =>
        {
            var receipt = await stock.FindReceiptAsync(id, cancellationToken).ConfigureAwait(false);
            return receipt is not null && receipt.WarehouseId == warehouse ? new StoreReceipt(receipt, store.SiteId) : ReceiptNotFound;
        }, cancellationToken);

    private static IReadOnlyList<StockLot> LotsOf(StockItemId item, IReadOnlyList<StockLot> lots) =>
        [.. lots.Where(lot => lot.ItemId == item && lot.Quantity > 0).OrderBy(lot => lot.Lot, StringComparer.Ordinal)];

    /// <summary>Reads from a store the caller sees; any other is not found.</summary>
    private async Task<Result<T>> InStoreAsync<T>(WarehouseId warehouse, Func<Warehouse, Task<Result<T>>> read, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess ? await read(store.Value).ConfigureAwait(false) : store.Error;
    }

    private static ReceiptHeader HeaderOf(ReceiptInput input) => new()
    {
        Supplier = input.Supplier!,
        Reference = input.Reference!,
        ReceivedOn = input.ReceivedOn,
        Note = input.Note,
    };

    private async Task<Result<StoreReceipt>> PostAsync(
        Warehouse store, ReceiptHeader header, IReadOnlyList<ReceiptLineInput> lines, CancellationToken cancellationToken)
    {
        var counted = await CountAsync(lines, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        var year = header.ReceivedOn.Year;
        var content = new ReceiptContent
        {
            Header = header,
            Number = new ReceiptNumber(year, await stock.NextSequenceAsync(year, cancellationToken).ConfigureAwait(false)),
            Currency = await CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false),
            Lines = counted.Value,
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

        stock.Add(receipt);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreReceipt(receipt, store.SiteId) : RecordVersions.Conflict;
    }

    /// <summary>Each line checked against its item, which from now on has had stock (ADR-0057 §7).</summary>
    private async Task<Result<IReadOnlyList<ReceiptLine>>> CountAsync(IReadOnlyList<ReceiptLineInput> lines, CancellationToken cancellationToken)
    {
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

            item.MarkStocked(clock);
            counted.Add(line.Value);
        }

        return counted;
    }

    /// <summary>The currency of the store's site, else the company's (ADR-0057 §4).</summary>
    private async Task<string> CurrencyOfAsync(Warehouse store, CancellationToken cancellationToken)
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
