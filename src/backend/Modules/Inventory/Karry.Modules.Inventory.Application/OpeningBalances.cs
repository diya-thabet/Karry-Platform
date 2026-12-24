using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>An opening balance with the site of its store.</summary>
public sealed record StoreOpening(OpeningBalance Opening, Guid SiteId);

/// <summary>US-P5-INV-03: what a store held at the start, submitted by one person and posted when another approves.</summary>
public sealed class OpeningBalances(IStockStore stock, ReceiptPoster poster, StockAccess access, TimeProvider clock)
{
    public async Task<Result<StoreOpening>> SubmitAsync(WarehouseId warehouse, IReadOnlyList<ReceiptLineInput>? lines, CancellationToken cancellationToken)
    {
        var store = await access.ReceivingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (lines is not { Count: > 0 and <= StockReceiving.MaxLines })
        {
            return StockReceiving.LinesInvalid;
        }

        return await stock.PostingAsync(() => KeepAsync(store.Value, lines, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public Task<Result<IReadOnlyList<StoreOpening>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken) =>
        InStoreAsync<IReadOnlyList<StoreOpening>>(warehouse, async store =>
            Result.Success<IReadOnlyList<StoreOpening>>(
                [.. (await stock.OpeningsAsync(warehouse, cancellationToken).ConfigureAwait(false)).Select(opening => new StoreOpening(opening, store.SiteId))]),
            cancellationToken);

    public Task<Result<StoreOpening>> GetAsync(WarehouseId warehouse, OpeningBalanceId id, CancellationToken cancellationToken) =>
        InStoreAsync<StoreOpening>(warehouse, async store =>
            await stock.FindOpeningAsync(id, cancellationToken).ConfigureAwait(false) is { } opening && opening.WarehouseId == warehouse
                ? new StoreOpening(opening, store.SiteId)
                : OpeningBalance.NotFound,
            cancellationToken);

    /// <summary>Approves it and posts it, checking everything again: the stock and the items may have changed since it was submitted.</summary>
    public async Task<Result<StoreOpening>> ApproveAsync(WarehouseId warehouse, OpeningBalanceId id, CancellationToken cancellationToken)
    {
        var store = await access.ApprovingAsync(warehouse, StockAccess.Openings, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => PostOpeningAsync(store.Value, id, cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    public async Task<Result<StoreOpening>> RejectAsync(WarehouseId warehouse, OpeningBalanceId id, string? reason, CancellationToken cancellationToken)
    {
        var store = await access.DecidingAsync(warehouse, StockAccess.Openings, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => DeclineAsync(store.Value, (id, reason), cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    private async Task<Result<StoreOpening>> KeepAsync(Warehouse store, IReadOnlyList<ReceiptLineInput> lines, CancellationToken cancellationToken)
    {
        var drafted = await DraftAsync(store, lines, cancellationToken).ConfigureAwait(false);
        if (!drafted.IsSuccess)
        {
            return drafted.Error;
        }

        stock.Add(drafted.Value);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreOpening(drafted.Value, store.SiteId) : RecordVersions.Conflict;
    }

    /// <summary>The opening balance these lines make, checked and not yet kept: the caller adds it and saves.</summary>
    public async Task<Result<OpeningBalance>> DraftAsync(Warehouse store, IReadOnlyList<ReceiptLineInput> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (access.Subject is null)
        {
            return OpeningBalance.Forbidden;
        }

        if ((await stock.OpeningsAsync(store.Id, cancellationToken).ConfigureAwait(false)).Any(o => o.Status == OpeningStatus.Submitted))
        {
            return OpeningBalance.Pending;
        }

        var counted = await poster.CountAsync(store, lines, markStocked: false, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        if (await HasStockAsync(store, counted.Value, cancellationToken).ConfigureAwait(false))
        {
            return OpeningBalance.StoreHasStock;
        }

        var currency = await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false);
        return OpeningBalance.Submit(clock, store, (currency, counted.Value), access.Subject);
    }

    private async Task<Result<StoreOpening>> PostOpeningAsync(Warehouse store, OpeningBalanceId id, CancellationToken cancellationToken)
    {
        if (await stock.FindOpeningAsync(id, cancellationToken).ConfigureAwait(false) is not { } opening || opening.WarehouseId != store.Id)
        {
            return OpeningBalance.NotFound;
        }

        var ready = opening.DecidableBy(access.Subject);
        if (!ready.IsSuccess)
        {
            return ready.Error;
        }

        var checkedAgain = await StillValidAsync(store, opening, cancellationToken).ConfigureAwait(false);
        if (!checkedAgain.IsSuccess)
        {
            return checkedAgain.Error;
        }

        var header = new ReceiptHeader
        {
            Supplier = "Opening balance",
            Reference = $"OB-{opening.Id.Value.ToString("N")[^12..]}",
            ReceivedOn = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime),
        };
        var receipt = await poster.PostAsync(store, header, (opening.Lines, new ReceiptOrigin(opening.Id.Value)), cancellationToken).ConfigureAwait(false);
        if (!receipt.IsSuccess)
        {
            return receipt.Error;
        }

        opening.Approve(clock, receipt.Value.Id, access.Subject);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreOpening(opening, store.SiteId) : RecordVersions.Conflict;
    }

    private async Task<Result<bool>> StillValidAsync(Warehouse store, OpeningBalance opening, CancellationToken cancellationToken)
    {
        if (await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false) != opening.Currency)
        {
            return StockBalance.CurrencyChanged;
        }

        foreach (var line in opening.Lines)
        {
            var counted = await poster.CountAsync(store, [line.Entered], markStocked: true, cancellationToken).ConfigureAwait(false);
            if (!counted.IsSuccess || !SameCount(counted.Value[0], line))
            {
                return OpeningBalance.Changed;
            }
        }

        return await HasStockAsync(store, opening.Lines, cancellationToken).ConfigureAwait(false) ? OpeningBalance.StoreHasStock : true;
    }

    /// <summary>What the item says today still makes the line it made when it was submitted.</summary>
    private static bool SameCount(ReceiptLine now, ReceiptLine submitted) =>
        (now.Quantity, now.Unit, now.Value, now.Lot) == (submitted.Quantity, submitted.Unit, submitted.Value, submitted.Lot)
        && now.Serials.SequenceEqual(submitted.Serials);

    private async Task<bool> HasStockAsync(Warehouse store, IReadOnlyList<ReceiptLine> lines, CancellationToken cancellationToken)
    {
        var held = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).Select(balance => balance.ItemId.Value).ToHashSet();
        return lines.Any(line => held.Contains(line.ItemId));
    }

    private async Task<Result<StoreOpening>> DeclineAsync(Warehouse store, (OpeningBalanceId Id, string? Reason) rejection, CancellationToken cancellationToken)
    {
        if (await stock.FindOpeningAsync(rejection.Id, cancellationToken).ConfigureAwait(false) is not { } opening || opening.WarehouseId != store.Id)
        {
            return OpeningBalance.NotFound;
        }

        var rejected = opening.Reject(clock, rejection.Reason, access.Subject);
        if (!rejected.IsSuccess)
        {
            return rejected.Error;
        }

        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreOpening(opening, store.SiteId) : RecordVersions.Conflict;
    }

    /// <summary>Reads from a store the caller sees; any other is not found.</summary>
    private async Task<Result<T>> InStoreAsync<T>(WarehouseId warehouse, Func<Warehouse, Task<Result<T>>> read, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess ? await read(store.Value).ConfigureAwait(false) : store.Error;
    }
}
