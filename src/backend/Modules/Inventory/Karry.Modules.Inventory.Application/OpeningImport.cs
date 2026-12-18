using Karry.BuildingBlocks.Imports;
using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// The <c>opening-balances</c> import (US-P5-INV-03): one store's opening balance, a row for each item, lot or serial
/// number. It submits the balance for approval by a second person; it posts nothing. A file is for one store.
/// </summary>
public sealed class OpeningImport(OpeningBalances openings, OpeningSheet reading, IStockStore stock) : AddingImport<OpeningBalance>
{
    public override string Kind => "opening-balances";

    public override string Permission => InventoryPermissions.StockReceive;

    public override IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("store", "Store", "Magasin", Required: true, Example: "Magasin central"),
        new("item", "Item code", "Code article", Required: true, Example: "FIL-01"),
        new("quantity", "Quantity", "Quantité", Required: false, ImportColumnType.Number, Example: "12"),
        new("unitPrice", "Unit cost", "Coût unitaire", Required: true, ImportColumnType.Number, Example: "4.5"),
        new("bin", "Bin", "Emplacement", Required: false, Example: "A-01"),
        new("lot", "Lot", "Lot", Required: false, Example: "L-2026-01"),
        new("serial", "Serial number (one per row)", "Numéro de série (un par ligne)", Required: false, Example: "SN-0001"),
    ];

    public override Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>());

    protected override void Add(OpeningBalance sheet) => stock.Add(sheet);

    protected override Task<bool> TrySaveAsync(CancellationToken cancellationToken) => stock.TrySaveAsync(cancellationToken);

    protected override async Task<ImportDraft<OpeningBalance>> PrepareAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var read = await reading.ReadAsync(rows, Columns, cancellationToken).ConfigureAwait(false);
        if (read.Validation.HasErrors || read.Store is null)
        {
            return new(read.Validation, []);
        }

        var drafted = await openings.DraftAsync(read.Store, read.Lines, cancellationToken).ConfigureAwait(false);
        if (drafted.IsSuccess)
        {
            return new(read.Validation, [drafted.Value]);
        }

        return new(new ImportValidation([ImportIssue.ForFile(drafted.Error)], read.Validation.Plans), []);
    }
}
