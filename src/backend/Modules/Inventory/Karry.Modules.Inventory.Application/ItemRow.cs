using Karry.BuildingBlocks.Imports;
using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Application;

/// <summary>A row of the items sheet as an entry: a cell, or else what the item already says.</summary>
internal static class ItemRow
{
    public static ItemInput Read(RowReader reader, ItemSheet? kept) => new()
    {
        Code = reader["code"],
        Name = reader["name"],
        Category = Lower(reader["category"]),
        Unit = Lower(reader["unit"]),
        Tracking = Lower(reader["tracking"]) ?? kept?.Tracking,
        Criticality = reader["criticality"]?.Trim().ToUpperInvariant() ?? kept?.Criticality,
        PartNumbers = PartNumbers(reader["partNumbers"], kept),
        Packs = Packs(reader, kept),
    };

    private static string? Lower(string? cell) => cell?.Trim().ToLowerInvariant();

    /// <summary>The numbers of the cell; one the item already had keeps whose it is. An empty cell keeps them all.</summary>
    private static IReadOnlyList<ItemPartNumber>? PartNumbers(string? cell, ItemSheet? kept)
    {
        if (cell is null)
        {
            return kept?.PartNumbers;
        }

        var original = (kept?.PartNumbers ?? []).Where(one => one.Original).Select(one => one.Number).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. cell.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(number => new ItemPartNumber(number, original.Contains(number)))];
    }

    /// <summary>The row's pack added to the item's, or its quantity changed; name and quantity go together.</summary>
    private static IReadOnlyList<ItemPack>? Packs(RowReader reader, ItemSheet? kept)
    {
        var name = reader["packName"]?.Trim();
        var quantity = reader.Number("packQuantity");
        if (reader.HasIssueOn("packQuantity"))
        {
            return kept?.Packs;
        }

        if (name is null)
        {
            reader.AddIf(quantity is not null, "packName", ItemLists.PacksInvalid);
            return kept?.Packs;
        }

        if (quantity is not { } holds)
        {
            reader.Add("packQuantity", ItemLists.PacksInvalid);
            return kept?.Packs;
        }

        var others = (kept?.Packs ?? []).Where(pack => !string.Equals(pack.Name, name, StringComparison.OrdinalIgnoreCase));
        return [.. others, new ItemPack(name, holds)];
    }
}
