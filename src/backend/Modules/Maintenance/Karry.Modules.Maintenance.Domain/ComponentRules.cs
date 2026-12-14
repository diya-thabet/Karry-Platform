using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>A rated life as given: a unit and an amount.</summary>
public sealed record LifeInput(string? Unit, decimal? Amount);

/// <summary>A part number as given: the maker's own (original) or another's.</summary>
public sealed record PartNumberInput(string? Number, bool Original);

/// <summary>A catalogue entry as given (US-P4-MNT-01 AC1).</summary>
public sealed record ComponentInput
{
    public string? Name { get; init; }

    public string? Category { get; init; }

    public IReadOnlyList<string>? AssetTypes { get; init; }

    public IReadOnlyList<LifeInput>? Lives { get; init; }

    public string? Criticality { get; init; }

    public string? Supplier { get; init; }

    public int? LeadTimeDays { get; init; }

    public IReadOnlyList<PartNumberInput>? PartNumbers { get; init; }

    public bool AbrasionSensitive { get; init; }
}

/// <summary>How long a part lasts in one unit: engine hours, kilometres, days, or tonnes processed.</summary>
public sealed record RatedLife(string Unit, decimal Amount);

public sealed record PartNumber(string Number, bool Original);

/// <summary>A catalogue entry that passed the rules; what a component type holds.</summary>
public sealed record ComponentSheet
{
    public required string Name { get; init; }

    public required string Category { get; init; }

    /// <summary>Machine type codes of the asset registry, sorted.</summary>
    public required IReadOnlyList<string> AssetTypes { get; init; }

    /// <summary>One per unit, in the order of <see cref="ComponentRules.Units"/>.</summary>
    public required IReadOnlyList<RatedLife> Lives { get; init; }

    public required string Criticality { get; init; }

    public string? Supplier { get; init; }

    public int? LeadTimeDays { get; init; }

    public IReadOnlyList<PartNumber> PartNumbers { get; init; } = [];

    public bool AbrasionSensitive { get; init; }

    /// <summary>Its lives and lead time are a draft from the library that nobody has checked yet.</summary>
    public bool Unconfirmed { get; init; }

    /// <summary>Records compare their lists by reference; two sheets say the same when their entries do.</summary>
    public bool SaysTheSameAs(ComponentSheet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return AssetTypes.SequenceEqual(other.AssetTypes) && Lives.SequenceEqual(other.Lives) && PartNumbers.SequenceEqual(other.PartNumbers)
            && this with { AssetTypes = other.AssetTypes, Lives = other.Lives, PartNumbers = other.PartNumbers } == other;
    }
}

/// <summary>The rules of a catalogue entry (US-P4-MNT-01 AC1, ADR-0055).</summary>
public static class ComponentRules
{
    public const int NameMinLength = 2;
    public const int NameMaxLength = 80;
    public const int SupplierMaxLength = 100;
    public const int PartNumberMaxLength = 60;
    public const int MaxPartNumbers = 20;
    public const int MaxLeadTimeDays = 730;
    public const decimal MaxLife = 10_000_000m;

    /// <summary>The units a life is rated in, in the order an entry lists them.</summary>
    public static readonly IReadOnlyList<string> Units = ["hours", "km", "days", "tonnes"];

    public static readonly IReadOnlyList<string> Categories = ["wear-part", "fluid", "filter", "tyre-track", "structural", "electrical"];

    public static readonly IReadOnlyList<string> Criticalities = ["A", "B", "C"];

    public static readonly Error NameInvalid = Error.Validation("maintenance.name_invalid", $"A name is {NameMinLength} to {NameMaxLength} characters.");

    public static readonly Error CategoryInvalid = Error.Validation("maintenance.category_invalid", "Choose the kind of part from the list.");

    public static readonly Error AssetTypesInvalid = Error.Validation("maintenance.asset_types_invalid", "Choose at least one machine type from the list.");

    public static readonly Error LivesInvalid = Error.Validation(
        "maintenance.lives_invalid", "Give at least one rated life, one per unit, above zero with at most one decimal.");

    public static readonly Error CriticalityInvalid = Error.Validation("maintenance.criticality_invalid", "Criticality is A, B or C.");

    public static readonly Error SupplierInvalid = Error.Validation("maintenance.supplier_invalid", $"A supplier is at most {SupplierMaxLength} characters.");

    public static readonly Error LeadTimeInvalid = Error.Validation("maintenance.lead_time_invalid", $"A lead time is 0 to {MaxLeadTimeDays} days.");

    public static readonly Error PartNumbersInvalid = Error.Validation(
        "maintenance.part_numbers_invalid", $"At most {MaxPartNumbers} part numbers of up to {PartNumberMaxLength} characters, each once.");

    /// <summary>The entry as the catalogue keeps it, or the first rule it breaks. <paramref name="knownType"/> is the asset registry's.</summary>
    public static Result<ComponentSheet> Sheet(ComponentInput input, Func<string, bool> knownType)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(knownType);
        var sheet = Tidied(input);
        var broken = BrokenIdentity(sheet, knownType) ?? BrokenRating(sheet) ?? BrokenSupply(sheet);
        return broken is null ? sheet : broken;
    }

    /// <summary>Rated lives on their own, checked as in a catalogue entry.</summary>
    public static Result<IReadOnlyList<RatedLife>> Lives(IReadOnlyList<LifeInput> given)
    {
        ArgumentNullException.ThrowIfNull(given);
        IReadOnlyList<RatedLife> lives = [.. given.Select(Life).OrderBy(life => IndexOfUnit(life.Unit))];
        return LivesValid(lives) ? Result.Success<IReadOnlyList<RatedLife>>(lives) : LivesInvalid;
    }

    /// <summary>The entry trimmed, ordered and without repeats, before it is checked.</summary>
    private static ComponentSheet Tidied(ComponentInput input) => new()
    {
        Name = Text(input.Name),
        Category = Text(input.Category),
        AssetTypes = [.. Listed(input.AssetTypes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        Lives = [.. Listed(input.Lives).Select(Life).OrderBy(life => IndexOfUnit(life.Unit))],
        Criticality = Text(input.Criticality).ToUpperInvariant(),
        Supplier = Optional(input.Supplier),
        LeadTimeDays = input.LeadTimeDays,
        PartNumbers = [.. Listed(input.PartNumbers).Select(p => new PartNumber(Text(p.Number), p.Original))],
        AbrasionSensitive = input.AbrasionSensitive,
    };

    private static string Text(string? value) => value?.Trim() ?? "";

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<T> Listed<T>(IReadOnlyList<T>? values) => values ?? [];

    private static Error? BrokenIdentity(ComponentSheet sheet, Func<string, bool> knownType)
    {
        if (sheet.Name.Length is < NameMinLength or > NameMaxLength)
        {
            return NameInvalid;
        }

        if (!Categories.Contains(sheet.Category))
        {
            return CategoryInvalid;
        }

        return sheet.AssetTypes.Count > 0 && sheet.AssetTypes.All(knownType) ? null : AssetTypesInvalid;
    }

    private static Error? BrokenRating(ComponentSheet sheet)
    {
        if (!Criticalities.Contains(sheet.Criticality))
        {
            return CriticalityInvalid;
        }

        return LivesValid(sheet.Lives) ? null : LivesInvalid;
    }

    private static Error? BrokenSupply(ComponentSheet sheet)
    {
        if (sheet.Supplier?.Length > SupplierMaxLength)
        {
            return SupplierInvalid;
        }

        if (sheet.LeadTimeDays is < 0 or > MaxLeadTimeDays)
        {
            return LeadTimeInvalid;
        }

        return PartNumbersValid(sheet.PartNumbers) ? null : PartNumbersInvalid;
    }

    private static RatedLife Life(LifeInput life) => new(life.Unit ?? "", life.Amount ?? 0);

    private static int IndexOfUnit(string unit) => Units.TakeWhile(known => known != unit).Count();

    private static bool LivesValid(IReadOnlyList<RatedLife> lives) =>
        lives.Count > 0
        && lives.Select(life => life.Unit).Distinct(StringComparer.Ordinal).Count() == lives.Count
        && lives.All(life => Units.Contains(life.Unit) && life.Amount is > 0 and <= MaxLife && decimal.Round(life.Amount, 1) == life.Amount);

    private static bool PartNumbersValid(IReadOnlyList<PartNumber> numbers) =>
        numbers.Count <= MaxPartNumbers
        && numbers.All(part => part.Number.Length is > 0 and <= PartNumberMaxLength)
        && numbers.Select(part => part.Number).Distinct(StringComparer.OrdinalIgnoreCase).Count() == numbers.Count;
}
