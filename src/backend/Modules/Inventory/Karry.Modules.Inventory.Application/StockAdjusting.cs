using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when a store's stock is corrected: why, and what is found or missing.</summary>
public sealed record StockAdjustmentRequest
{
    public string? Reason { get; init; }

    public IReadOnlyList<AdjustmentLineInput>? Lines { get; init; }
}

/// <summary>An adjustment with the site of its store.</summary>
public sealed record StoreAdjustment(StockAdjustment Adjustment, Guid SiteId);

/// <summary>US-P5-INV-07: stock corrected with a reason, by one person, once another approves; never silently (ADR-0058 §8).</summary>
public sealed class StockAdjusting(IStockStore stock, AdjustmentPosting posting, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    public static readonly Error LinesInvalid = Error.Validation("inventory.adjustment_lines_invalid", "An adjustment has 1 to 100 lines, each of more or less than the store says.");

    public async Task<Result<StoreAdjustment>> SubmitAsync(WarehouseId warehouse, StockAdjustmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.AdjustingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (access.Subject is null)
        {
            return StockAdjustment.Forbidden;
        }

        var reason = StockAdjustment.ReasonOf(request.Reason);
        if (!reason.IsSuccess)
        {
            return reason.Error;
        }

        return request.Lines is { Count: > 0 and <= MaxLines } lines && lines.All(line => line.Quantity != 0)
            ? await stock.PostingAsync(() => KeepAsync(store.Value, (reason.Value, lines), cancellationToken), cancellationToken).ConfigureAwait(false)
            : LinesInvalid;
    }

    public async Task<Result<IReadOnlyList<StoreAdjustment>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var adjustments = await stock.AdjustmentsAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<StoreAdjustment>>([.. adjustments.Select(one => new StoreAdjustment(one, store.Value.SiteId))]);
    }

    /// <summary>Approves it and posts it, when it still makes what was submitted.</summary>
    public async Task<Result<StoreAdjustment>> ApproveAsync(WarehouseId warehouse, StockAdjustmentId id, CancellationToken cancellationToken)
    {
        var store = await access.ApprovingAsync(warehouse, StockAccess.Adjustments, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => PostAsync(store.Value, id, cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    public async Task<Result<StoreAdjustment>> RejectAsync(WarehouseId warehouse, StockAdjustmentId id, string? reason, CancellationToken cancellationToken)
    {
        var store = await access.DecidingAsync(warehouse, StockAccess.Adjustments, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => DeclineAsync(store.Value, (id, reason), cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    /// <summary>Tries the lines to see what they make and that they can be posted, forgets that, and keeps only the request.</summary>
    private async Task<Result<StoreAdjustment>> KeepAsync(Warehouse store, (string Reason, IReadOnlyList<AdjustmentLineInput> Lines) what, CancellationToken cancellationToken)
    {
        var tried = await posting.ApplyAsync(store, what.Lines, cancellationToken).ConfigureAwait(false);
        stock.Forget();
        if (!tried.IsSuccess)
        {
            return tried.Error;
        }

        var adjustment = StockAdjustment.Submit(clock, store, new AdjustmentContent(what.Reason, tried.Value.Currency, tried.Value.Lines), access.Subject);
        stock.Add(adjustment);
        return await SavedAsync(store, adjustment, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<StoreAdjustment>> PostAsync(Warehouse store, StockAdjustmentId id, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, id, cancellationToken).ConfigureAwait(false) is not { } adjustment)
        {
            return StockAdjustment.NotFound;
        }

        var approved = adjustment.Approve(clock, access.Subject);
        if (!approved.IsSuccess)
        {
            return approved.Error;
        }

        var applied = await posting.ApplyAsync(store, [.. adjustment.Lines.Select(line => line.Entered)], cancellationToken).ConfigureAwait(false);
        if (!applied.IsSuccess || !PostsAsSubmitted(applied.Value, adjustment))
        {
            stock.Forget();
            return StockAdjustment.Changed;
        }

        foreach (var entry in adjustment.Lines.SelectMany(line => StockEntry.Adjusted(clock, adjustment, line)))
        {
            stock.Add(entry);
        }

        return await SavedAsync(store, adjustment, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What a person approved is exactly what is posted.</summary>
    private static bool PostsAsSubmitted((string Currency, IReadOnlyList<AdjustmentLine> Lines) now, StockAdjustment submitted) =>
        now.Currency == submitted.Currency && now.Lines.Zip(submitted.Lines).All(pair => pair.First.Posts(pair.Second));

    private async Task<Result<StoreAdjustment>> DeclineAsync(Warehouse store, (StockAdjustmentId Id, string? Reason) rejection, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, rejection.Id, cancellationToken).ConfigureAwait(false) is not { } adjustment)
        {
            return StockAdjustment.NotFound;
        }

        var rejected = adjustment.Reject(clock, rejection.Reason, access.Subject);
        return rejected.IsSuccess ? await SavedAsync(store, adjustment, cancellationToken).ConfigureAwait(false) : rejected.Error;
    }

    private async Task<StockAdjustment?> FindAsync(Warehouse store, StockAdjustmentId id, CancellationToken cancellationToken) =>
        await stock.FindAdjustmentAsync(id, cancellationToken).ConfigureAwait(false) is { } adjustment && adjustment.WarehouseId == store.Id ? adjustment : null;

    private async Task<Result<StoreAdjustment>> SavedAsync(Warehouse store, StockAdjustment adjustment, CancellationToken cancellationToken) =>
        await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreAdjustment(adjustment, store.SiteId) : RecordVersions.Conflict;
}
