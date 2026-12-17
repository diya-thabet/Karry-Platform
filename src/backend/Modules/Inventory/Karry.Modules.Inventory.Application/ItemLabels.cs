using Karry.BuildingBlocks.Labels;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Labels to print in this order on A4 sheets; a repeated item gets as many labels, <c>Skip</c> leaves places empty.</summary>
public sealed record ItemLabelInput(IReadOnlyList<Guid>? ItemIds, int? Skip);

/// <summary>The QR labels stuck where items are kept (US-P5-INV-02 AC2, ADR-0056 §11).</summary>
public sealed class ItemLabels(IStockItemStore store)
{
    /// <summary>Says "item": a machine's label starts <c>KRY1:</c>, so neither is read as the other.</summary>
    public const string Prefix = "KRI1:";

    public static readonly Error SheetInvalid = Error.Validation(
        "inventory.label_sheet_invalid", $"Print 1 to {QrLabelSheet.MaxLabels} labels, skipping 0 to {QrLabelSheet.PerPage - 1} places of the first sheet.");

    /// <summary>The item's identifier, not its code: a code can be changed, and printed labels stay right.</summary>
    public static string Text(StockItemId id) => Prefix + id.Value.ToString("N").ToUpperInvariant();

    /// <summary>The PDF of the labels, in the order given.</summary>
    public async Task<Result<byte[]>> SheetAsync(ItemLabelInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var skip = input.Skip ?? 0;
        if (input.ItemIds is not { } ids || !QrLabelSheet.Fits(ids.Count, skip))
        {
            return SheetInvalid;
        }

        var faces = new List<LabelFace>();
        foreach (var id in ids)
        {
            if (await store.FindAsync(new StockItemId(id), cancellationToken).ConfigureAwait(false) is not { } item)
            {
                return ItemCatalog.NotFound;
            }

            faces.Add(new LabelFace(Text(item.Id), item.Code, item.Sheet.Name, item.Sheet.Unit));
        }

        return QrLabelSheet.Render(faces, skip);
    }
}
