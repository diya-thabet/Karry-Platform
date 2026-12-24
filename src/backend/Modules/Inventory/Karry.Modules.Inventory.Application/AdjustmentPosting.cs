using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// Applies the lines of an adjustment to a store (ADR-0058 §8): what is found first, at the store's average, then what is
/// missing, so that stock put right between two bins keeps its value. Saving, and the posting lock, are the caller's.
/// </summary>
public sealed class AdjustmentPosting(IStockStore stock, StockPutting putting, StockTaking taking, ReceiptPoster poster)
{
    public async Task<Result<(string Currency, IReadOnlyList<AdjustmentLine> Lines)>> ApplyAsync(Warehouse store, IReadOnlyList<AdjustmentLineInput> inputs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(inputs);
        var held = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(b => b.ItemId.Value, b => (b.Quantity, b.Value));
        var currency = await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false);
        var found = await PutAsync(store, ([.. inputs.Where(line => line.Quantity > 0)], held), currency, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var missing = await TakeAsync(store, ([.. inputs.Where(line => line.Quantity <= 0)], held), currency, cancellationToken).ConfigureAwait(false);
        if (!missing.IsSuccess)
        {
            return missing.Error;
        }

        // Back in the order they were given.
        var (plus, minus) = (new Queue<AdjustmentLine>(found.Value), new Queue<AdjustmentLine>(missing.Value));
        IReadOnlyList<AdjustmentLine> lines = [.. inputs.Select(line => line.Quantity > 0 ? plus.Dequeue() : minus.Dequeue())];
        return (currency, lines);
    }

    /// <summary>What is found, counted as goods received are and worth the average the store had, or the cost given when it held none.</summary>
    private async Task<Result<IReadOnlyList<AdjustmentLine>>> PutAsync(
        Warehouse store, (IReadOnlyList<AdjustmentLineInput> Inputs, Dictionary<Guid, (decimal Quantity, decimal Value)> Held) what, string currency, CancellationToken cancellationToken)
    {
        if (what.Inputs.Count > 0 && store.Kind == WarehouseKind.Quarantine)
        {
            return Warehouse.IsQuarantine;
        }

        var received = what.Inputs.Select(line => new ReceiptLineInput
        {
            ItemId = line.ItemId,
            Quantity = line.Quantity,
            UnitPrice = line.UnitCost ?? 0,
            Lot = line.Lot,
            Serials = line.Serials,
            BinId = line.BinId,
        });
        var counted = await poster.CountAsync(store, [.. received], markStocked: true, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        var lines = new List<AdjustmentLine>(what.Inputs.Count);
        foreach (var (input, line) in what.Inputs.Zip(counted.Value))
        {
            var before = what.Held.GetValueOrDefault(line.ItemId);
            if (before.Quantity > 0 == input.UnitCost is not null)
            {
                return StockAdjustment.CostInvalid;
            }

            var worth = before.Quantity > 0 ? StockRules.Money(before.Value * line.Quantity / before.Quantity) : line.Value;
            lines.Add(AdjustmentLine.Of(input, line, (line.ItemCode, before.Quantity, worth)));
        }

        var put = await putting.PutAsync(store, lines, currency, cancellationToken).ConfigureAwait(false);
        return put.IsSuccess ? lines : put.Error;
    }

    /// <summary>What is missing, taken as an issue takes it, of items no longer in use too.</summary>
    private async Task<Result<IReadOnlyList<AdjustmentLine>>> TakeAsync(
        Warehouse store, (IReadOnlyList<AdjustmentLineInput> Inputs, Dictionary<Guid, (decimal Quantity, decimal Value)> Held) what, string currency, CancellationToken cancellationToken)
    {
        if (what.Inputs.Any(line => line.UnitCost is not null))
        {
            return StockAdjustment.CostInvalid;
        }

        var issued = what.Inputs.Select(line => new IssueLineInput { ItemId = line.ItemId, Quantity = -line.Quantity, Lot = line.Lot, Serials = line.Serials, BinId = line.BinId });
        var taken = await taking.TakeAsync(store, [.. issued], (currency, ArchivedToo: true), cancellationToken).ConfigureAwait(false);
        return taken.IsSuccess
            ? Result.Success<IReadOnlyList<AdjustmentLine>>(
                [.. what.Inputs.Zip(taken.Value, (input, line) => AdjustmentLine.Of(input, line, (line.ItemCode, what.Held.GetValueOrDefault(line.ItemId).Quantity, line.Value)))])
            : taken.Error;
    }
}
