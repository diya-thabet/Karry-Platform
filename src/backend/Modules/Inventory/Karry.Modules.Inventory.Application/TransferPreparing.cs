using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>A piece followed by serial number that is on its way between two stores.</summary>
public sealed record PieceOnRoad(string Serial, StockTransferId TransferId);

/// <summary>Persistence port of the transfers (the caller's unit of work, RLS); saved with the stock.</summary>
public interface ITransferStore
{
    /// <summary>A transfer, tracked so that a step changes it.</summary>
    Task<StockTransfer?> FindAsync(StockTransferId id, CancellationToken cancellationToken);

    /// <summary>The transfers to and from a store, newest first.</summary>
    Task<IReadOnlyList<StockTransfer>> OfStoreAsync(WarehouseId store, CancellationToken cancellationToken);

    Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken);

    /// <summary>The pieces of an item on the road, what this posting puts there or takes off included.</summary>
    Task<IReadOnlyList<PieceOnRoad>> OnRoadAsync(StockItemId item, CancellationToken cancellationToken);

    void Add(StockTransfer transfer);

    void Add(TransitEntry entry);
}

/// <summary>What is asked for a new transfer.</summary>
public sealed record StockTransferRequest
{
    public Guid FromWarehouseId { get; init; }

    public Guid ToWarehouseId { get; init; }

    public string? Carrier { get; init; }

    public string? Vehicle { get; init; }

    public string? Driver { get; init; }

    public DateOnly ExpectedOn { get; init; }

    public string? Note { get; init; }

    public IReadOnlyList<IssueLineInput>? Lines { get; init; }
}

/// <summary>A store goods can be sent to; nothing is said of its stock.</summary>
public sealed record TransferDestination(Guid Id, string Name, Guid SiteId, string SiteName);

/// <summary>
/// US-P5-INV-09 AC1: a transfer written down before it leaves (ADR-0060 §5). Nothing moves and nothing is reserved:
/// whether the store holds the goods is asked when they leave.
/// </summary>
public sealed class TransferPreparing(ITransferStore transfers, TransferView view, TransferParties parties, IStockStore stock, TimeProvider clock)
{
    public const int MaxLines = 100;

    public async Task<Result<StoreTransfer>> PrepareAsync(StockTransferRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var route = await parties.RouteAsync(new(request.FromWarehouseId), new(request.ToWarehouseId), cancellationToken).ConfigureAwait(false);
        if (!route.IsSuccess)
        {
            return route.Error;
        }

        var header = await parties.HeaderAsync(route.Value.From, request, cancellationToken).ConfigureAwait(false);
        if (!header.IsSuccess)
        {
            return header.Error;
        }

        var lines = await parties.LinesAsync(route.Value.From, request.Lines, cancellationToken).ConfigureAwait(false);
        return lines.IsSuccess
            ? await stock.PostingAsync(() => KeepAsync(route.Value, (header.Value, lines.Value), cancellationToken), cancellationToken).ConfigureAwait(false)
            : lines.Error;
    }

    /// <summary>The number is taken under the posting lock, so that two transfers never have the same one.</summary>
    private async Task<Result<StoreTransfer>> KeepAsync(TransferRoute route, (TransferHeader Header, IReadOnlyList<TransferLine> Lines) what, CancellationToken cancellationToken)
    {
        var currency = await parties.CurrencyAsync(route, cancellationToken).ConfigureAwait(false);
        if (!currency.IsSuccess)
        {
            return currency.Error;
        }

        var year = clock.GetUtcNow().Year;
        var content = new TransferContent
        {
            Number = new TransferNumber(year, await transfers.NextSequenceAsync(year, cancellationToken).ConfigureAwait(false)),
            Header = what.Header,
            Currency = currency.Value,
            Lines = what.Lines,
        };
        var transfer = StockTransfer.Prepare(clock, route, content, view.Subject);
        transfers.Add(transfer);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? view.Of(transfer, route) : RecordVersions.Conflict;
    }
}

/// <summary>Between which stores a transfer goes and what it may carry: checked when it is prepared, and the stores again when it leaves.</summary>
public sealed class TransferParties(IWarehouseStore stores, StockAccess access, IStockItemStore items, TransferPorts ports, TimeProvider clock)
{
    /// <summary>The caller sends from the first store; the second is any other of the company in use, whether they see it or not.</summary>
    public async Task<Result<TransferRoute>> RouteAsync(WarehouseId from, WarehouseId to, CancellationToken cancellationToken)
    {
        var sender = await access.SendingAsync(from, cancellationToken).ConfigureAwait(false);
        if (!sender.IsSuccess)
        {
            return sender.Error;
        }

        if (from == to)
        {
            return StockTransfer.SameStore;
        }

        return await stores.FindAsync(to, cancellationToken).ConfigureAwait(false) is { } receiver && Receives(receiver)
            ? new TransferRoute(sender.Value, receiver)
            : StockTransfer.DestinationUnusable;
    }

    /// <summary>One currency on both sides: no rate is ever guessed (ADR-0060 §9).</summary>
    public async Task<Result<string>> CurrencyAsync(TransferRoute route, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(route);
        var currency = await ports.Poster.CurrencyOfAsync(route.From, cancellationToken).ConfigureAwait(false);
        return currency == await ports.Poster.CurrencyOfAsync(route.To, cancellationToken).ConfigureAwait(false) ? currency : StockTransfer.CurrencyDiffers;
    }

    /// <summary>Whether the store is still valued in the currency the goods left with.</summary>
    public async Task<bool> ValuedInAsync(Warehouse store, string currency, CancellationToken cancellationToken) =>
        await ports.Poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false) == currency;

    public async Task<Result<TransferHeader>> HeaderAsync(Warehouse from, StockTransferRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var today = await ports.Days.DayOfAsync(from, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (request.ExpectedOn < today)
        {
            return StockTransfer.ExpectedInvalid;
        }

        return new TransferHeader { Carrier = request.Carrier, Vehicle = request.Vehicle, Driver = request.Driver, Note = request.Note, ExpectedOn = request.ExpectedOn }.Tidy();
    }

    public async Task<Result<IReadOnlyList<TransferLine>>> LinesAsync(Warehouse from, IReadOnlyList<IssueLineInput>? inputs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (inputs is not { Count: > 0 and <= TransferPreparing.MaxLines })
        {
            return StockTransfer.LinesInvalid;
        }

        if (IssueRules.NamesAPieceTwice(inputs))
        {
            return IssueRules.BatchInvalid;
        }

        var placed = await ports.Binning.CheckAsync(from.Id, inputs.Select(line => line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        var lines = new List<TransferLine>(inputs.Count);
        foreach (var input in inputs)
        {
            var item = await items.FindAsync(new StockItemId(input.ItemId), cancellationToken).ConfigureAwait(false);
            var line = item is null ? StockRules.ItemUnusable : TransferLine.Prepare(item, input);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            lines.Add(line.Value);
        }

        return lines;
    }

    /// <summary>Where goods can be sent from a store: names and sites only, never what a store holds (ADR-0060 §10).</summary>
    public async Task<Result<IReadOnlyList<TransferDestination>>> DestinationsAsync(WarehouseId from, CancellationToken cancellationToken)
    {
        var sender = await access.SendingAsync(from, cancellationToken).ConfigureAwait(false);
        if (!sender.IsSuccess)
        {
            return sender.Error;
        }

        var sites = (await ports.Sites.ListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(site => site.Id, site => site.Name);
        var others = await stores.ListAsync(includeArchived: false, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<TransferDestination>>(
            [.. others.Where(store => store.Id != from && Receives(store)).OrderBy(store => store.NameKey, StringComparer.Ordinal)
                .Select(store => new TransferDestination(store.Id.Value, store.Name, store.SiteId, sites.GetValueOrDefault(store.SiteId, string.Empty)))]);
    }

    private static bool Receives(Warehouse store) => store is { Status: WarehouseStatus.Active, Kind: not WarehouseKind.Quarantine };
}

/// <summary>What the checks of a transfer ask of others: currencies, days on the site's clock, bins and site names.</summary>
public sealed record TransferPorts(ReceiptPoster Poster, SiteDays Days, BinPosting Binning, ISiteDirectory Sites);
