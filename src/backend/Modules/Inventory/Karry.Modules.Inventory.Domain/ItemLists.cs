using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>The rules of an item's part numbers and packs.</summary>
public static class ItemLists
{
    public const int MaxPartNumbers = 10;

    public const int MaxPacks = 5;

    public const int TextMaxLength = 60;

    /// <summary>More than any pack holds, and small enough to stay exact.</summary>
    public const decimal MaxPackQuantity = 1_000_000m;

    public static readonly Error PartNumbersInvalid = Error.Validation("inventory.item_part_numbers_invalid", "Give up to 10 part numbers, each once.");

    public static readonly Error PacksInvalid = Error.Validation(
        "inventory.item_packs_invalid", "Give up to 5 packs with different names, each holding more than zero, to three decimals.");

    public static Result<IReadOnlyList<ItemPartNumber>> PartNumbers(IReadOnlyList<ItemPartNumber>? given)
    {
        var numbers = (given ?? []).Select(one => one with { Number = (one.Number ?? string.Empty).Trim() }).ToList();
        var right = numbers.Count <= MaxPartNumbers && numbers.All(one => Fits(one.Number)) && Distinct(numbers.Select(one => one.Number));
        return right ? numbers : PartNumbersInvalid;
    }

    public static Result<IReadOnlyList<ItemPack>> Packs(IReadOnlyList<ItemPack>? given)
    {
        var packs = (given ?? []).Select(pack => pack with { Name = (pack.Name ?? string.Empty).Trim() }).ToList();
        var right = packs.Count <= MaxPacks && packs.All(Holds) && Distinct(packs.Select(pack => pack.Name));
        return right ? packs : PacksInvalid;
    }

    private static bool Holds(ItemPack pack)
    {
        var inRange = pack.Quantity is > 0 and <= MaxPackQuantity;
        return inRange && Fits(pack.Name) && decimal.Round(pack.Quantity, 3) == pack.Quantity;
    }

    private static bool Fits(string text) => text.Length is > 0 and <= TextMaxLength;

    private static bool Distinct(IEnumerable<string> texts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return texts.All(seen.Add);
    }
}
