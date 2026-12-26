using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>A number the part is ordered by; <paramref name="Original"/> when it is the machine maker's own.</summary>
public sealed record ItemPartNumber(string Number, bool Original);

/// <summary>A pack the item is bought or counted in: <paramref name="Quantity"/> base units make one (ADR-0056 §6).</summary>
public sealed record ItemPack(string Name, decimal Quantity);

/// <summary>What a person gives for an item, as sent.</summary>
public sealed record ItemInput
{
    public string? Code { get; init; }

    public string? Name { get; init; }

    public string? Category { get; init; }

    public string? Unit { get; init; }

    public string? Tracking { get; init; }

    public string? Criticality { get; init; }

    public IReadOnlyList<ItemPartNumber>? PartNumbers { get; init; }

    public IReadOnlyList<ItemPack>? Packs { get; init; }
}

/// <summary>An item as the company keeps it: every value checked (US-P5-INV-02).</summary>
public sealed partial record ItemSheet
{
    public const int CodeMaxLength = 40;

    public const int NameMaxLength = 120;

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required string Category { get; init; }

    public required string Unit { get; init; }

    public required string Tracking { get; init; }

    public required string Criticality { get; init; }

    public IReadOnlyList<ItemPartNumber> PartNumbers { get; init; } = [];

    public IReadOnlyList<ItemPack> Packs { get; init; } = [];

    public static IReadOnlyList<string> Categories { get; } = ["spare-part", "consumable", "filter", "lubricant", "tyre", "safety", "other"];

    /// <summary>The base units of stock: pieces, litres, kilograms, tonnes.</summary>
    public static IReadOnlyList<string> Units { get; } = ["pcs", "l", "kg", "t"];

    public static IReadOnlyList<string> Trackings { get; } = ["none", "lot", "serial"];

    public static IReadOnlyList<string> Criticalities { get; } = ["A", "B", "C"];

    public static readonly Error CodeInvalid = Error.Validation("inventory.item_code_invalid", "A code has up to 40 capital letters, digits, dashes, dots or slashes.");

    public static readonly Error NameInvalid = Error.Validation("inventory.item_name_invalid", "An item needs a name of at most 120 characters.");

    public static readonly Error ChoiceUnknown = Error.Validation("inventory.item_choice_unknown", "Choose the category, unit, tracking and criticality from the lists.");

    public static readonly Error SerialNeedsPieces = Error.Validation("inventory.item_serial_needs_pieces", "An item followed by serial number is counted in pieces.");

    /// <summary>The sheet, checked and tidied (capital code, trimmed texts), or why not.</summary>
    public static Result<ItemSheet> Of(ItemInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sheet = Tidied(input);
        if (sheet.Wrong() is { } wrong)
        {
            return wrong;
        }

        var numbers = ItemLists.PartNumbers(input.PartNumbers);
        if (!numbers.IsSuccess)
        {
            return numbers.Error;
        }

        var packs = ItemLists.Packs(input.Packs);
        return packs.IsSuccess ? sheet with { PartNumbers = numbers.Value, Packs = packs.Value } : packs.Error;
    }

    /// <summary>Whether two sheets say the same, lists compared in order.</summary>
    public bool SaysTheSameAs(ItemSheet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var rest = this with { PartNumbers = other.PartNumbers, Packs = other.Packs };
        return rest == other && PartNumbers.SequenceEqual(other.PartNumbers) && Packs.SequenceEqual(other.Packs);
    }

    /// <summary>Every pack of <paramref name="before"/> is still there, under its name and with its size; others may be new.</summary>
    public bool KeepsPacksOf(ItemSheet before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return before.Packs.All(kept => Packs.Any(pack => string.Equals(pack.Name, kept.Name, StringComparison.OrdinalIgnoreCase) && pack.Quantity == kept.Quantity));
    }

    private static ItemSheet Tidied(ItemInput input) => new()
    {
        Code = (input.Code ?? string.Empty).Trim().ToUpperInvariant(),
        Name = (input.Name ?? string.Empty).Trim(),
        Category = input.Category ?? string.Empty,
        Unit = input.Unit ?? string.Empty,
        Tracking = input.Tracking ?? "none",
        Criticality = input.Criticality ?? "C",
    };

    private Error? Wrong()
    {
        if (!CodePattern().IsMatch(Code))
        {
            return CodeInvalid;
        }

        if (Name.Length is 0 or > NameMaxLength)
        {
            return NameInvalid;
        }

        if (!ChoicesKnown())
        {
            return ChoiceUnknown;
        }

        var countedOtherwise = Tracking == "serial" && Unit != "pcs";
        return countedOtherwise ? SerialNeedsPieces : null;
    }

    private bool ChoicesKnown() =>
        new[] { Categories.Contains(Category), Units.Contains(Unit), Trackings.Contains(Tracking), Criticalities.Contains(Criticality) }.All(known => known);

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9./-]{0,39}$")]
    private static partial Regex CodePattern();
}
