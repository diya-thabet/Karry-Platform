using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when worn parts are put in quarantine: the work order or the machine they came off, and the parts.</summary>
public sealed record WornPartsRequest
{
    public Guid? WorkOrderId { get; init; }

    public Guid? AssetId { get; init; }

    public string? Note { get; init; }

    public IReadOnlyList<WornLineInput>? Lines { get; init; }
}

/// <summary>Worn parts with the site of their store.</summary>
public sealed record StoreWornParts(WornParts Worn, Guid SiteId);

/// <summary>
/// US-P5-INV-06: worn parts taken off a machine go to a quarantine store at no value, to be refurbished or scrapped
/// (ADR-0058 §7). The state of the work order does not matter: worn parts often come in after it is closed.
/// </summary>
public sealed class WornPartsTaking(IStockStore stock, ReceiptPoster poster, StockPutting putting, IssueTargets targets, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    public static readonly Error LinesInvalid = Error.Validation("inventory.worn_lines_invalid", "Give 1 to 100 worn parts, each to refurbish or to scrap.");

    public async Task<Result<StoreWornParts>> TakeAsync(WarehouseId warehouse, WornPartsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.QuarantiningAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (request.Lines is not { Count: > 0 and <= MaxLines } lines || !lines.All(line => WornConditions.IsKnown(line.Condition)))
        {
            return LinesInvalid;
        }

        return await OriginAsync(request, cancellationToken).ConfigureAwait(false) is { } origin
            ? await stock.PostingAsync(() => PostAsync(store.Value, (origin, lines), cancellationToken), cancellationToken).ConfigureAwait(false)
            : WornOrigin.Invalid;
    }

    public async Task<Result<IReadOnlyList<StoreWornParts>>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var taken = await stock.WornPartsAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<StoreWornParts>>([.. taken.Select(worn => new StoreWornParts(worn, store.Value.SiteId))]);
    }

    /// <summary>One work order (the machine is its own) or one machine of the company, whatever its state; null when it is neither.</summary>
    private async Task<WornOrigin?> OriginAsync(WornPartsRequest request, CancellationToken cancellationToken)
    {
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > WornOrigin.NoteMaxLength } || (request.WorkOrderId is null) == (request.AssetId is null))
        {
            return null;
        }

        if (request.WorkOrderId is { } orderId)
        {
            var order = await targets.WorkOrders.FindAsync(orderId, cancellationToken).ConfigureAwait(false);
            return order is null ? null : new WornOrigin(orderId, order.AssetId, note);
        }

        var machine = await targets.Assets.FindAsync(request.AssetId!.Value, cancellationToken).ConfigureAwait(false);
        return machine is null ? null : new WornOrigin(null, machine.AssetId, note);
    }

    private async Task<Result<StoreWornParts>> PostAsync(Warehouse store, (WornOrigin Origin, IReadOnlyList<WornLineInput> Lines) what, CancellationToken cancellationToken)
    {
        var counted = await poster.CountAsync(store, [.. what.Lines.Select(line => line.AsReceived())], markStocked: true, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        IReadOnlyList<WornLine> lines = [.. counted.Value.Zip(what.Lines, (line, input) => WornLine.Of(line, input.Condition!))];
        var currency = await poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false);
        var put = await putting.PutAsync(store, lines, currency, cancellationToken).ConfigureAwait(false);
        if (!put.IsSuccess)
        {
            return put.Error;
        }

        var worn = WornParts.Post(clock, store, new WornContent(what.Origin, currency, lines), access.Subject);
        foreach (var entry in worn.Lines.SelectMany(line => StockEntry.Worn(clock, worn, line)))
        {
            stock.Add(entry);
        }

        stock.Add(worn);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreWornParts(worn, store.SiteId) : RecordVersions.Conflict;
    }
}
