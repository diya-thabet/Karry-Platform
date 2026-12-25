using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when stock is put in other bins.</summary>
public sealed record BinMoveRequest
{
    public IReadOnlyList<BinMoveLineInput>? Lines { get; init; }
}

/// <summary>
/// Stock put in another bin of its store, or in a bin for the first time (C-50, ADR-0060 §14). Whoever may correct what
/// the store says it holds may say where it is; no second person, since neither quantity nor value changes.
/// </summary>
public sealed class BinMoving(IStockStore stock, IBinStore bins, BinShifting shifting, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    /// <summary>The list shows the latest ones; every one is in the audit trail.</summary>
    public const int ListLimit = 200;

    public async Task<Result<BinMove>> MoveAsync(WarehouseId warehouse, BinMoveRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.AdjustingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        return request.Lines is { Count: > 0 and <= MaxLines } lines && lines.All(line => line.FromBinId != line.ToBinId)
            ? await stock.PostingAsync(() => PostAsync(store.Value, lines, cancellationToken), cancellationToken).ConfigureAwait(false)
            : BinMove.LinesInvalid;
    }

    /// <summary>What was moved in the store, newest first.</summary>
    public async Task<Result<IReadOnlyList<BinMove>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? Result.Success(await bins.MovesAsync(warehouse, cancellationToken).ConfigureAwait(false))
            : store.Error;
    }

    private async Task<Result<BinMove>> PostAsync(Warehouse store, IReadOnlyList<BinMoveLineInput> inputs, CancellationToken cancellationToken)
    {
        var moved = await shifting.ShiftAsync(store, inputs, cancellationToken).ConfigureAwait(false);
        if (!moved.IsSuccess)
        {
            return moved.Error;
        }

        var move = BinMove.Post(clock, store, moved.Value, access.Subject);
        bins.Add(move);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? move : RecordVersions.Conflict;
    }
}
