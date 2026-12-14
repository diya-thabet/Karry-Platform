using Karry.BuildingBlocks.Imports;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A row of the parts sheet as an entry: a cell, or else what the part already says.</summary>
internal static class ComponentRow
{
    public static ComponentInput Read(RowReader reader, ComponentSheet? kept) => new()
    {
        Name = reader["name"],
        Category = reader["category"]?.Trim().ToLowerInvariant(),
        AssetTypes = Split(reader["assetTypes"]?.ToLowerInvariant()),
        Criticality = reader["criticality"],
        Lives = Lives(reader, kept),
        LeadTimeDays = reader.WholeNumber("leadTimeDays") ?? kept?.LeadTimeDays,
        Supplier = reader["supplier"] ?? kept?.Supplier,
        PartNumbers = PartNumbers(reader["partNumbers"], kept),
        AbrasionSensitive = YesNo(reader) ?? kept?.AbrasionSensitive ?? false,
    };

    /// <summary>Whether the row states a life or a lead time.</summary>
    public static bool GivesFigures(ImportRow row) =>
        row["leadTimeDays"] is not null || ComponentRules.Units.Any(unit => row[unit] is not null);

    private static List<string> Split(string? cell) =>
        [.. (cell ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    // The units are also the column names; a unit the row leaves empty keeps the part's life in it.
    private static List<LifeInput> Lives(RowReader reader, ComponentSheet? kept) =>
    [
        .. ComponentRules.Units
            .Select(unit => new LifeInput(unit, reader.Number(unit) ?? kept?.Lives.FirstOrDefault(life => life.Unit == unit)?.Amount))
            .Where(life => life.Amount is not null),
    ];

    /// <summary>The numbers of the cell, as originals; an empty cell keeps the part's, with whose they are.</summary>
    private static List<PartNumberInput> PartNumbers(string? cell, ComponentSheet? kept) =>
        cell is null
            ? [.. (kept?.PartNumbers ?? []).Select(part => new PartNumberInput(part.Number, part.Original))]
            : [.. Split(cell).Select(number => new PartNumberInput(number, Original: true))];

    private static bool? YesNo(RowReader reader)
    {
        var text = reader["abrasionSensitive"]?.Trim().ToLowerInvariant();
        var answer = text switch
        {
            "yes" or "oui" => true,
            "no" or "non" => false,
            _ => (bool?)null,
        };
        reader.AddIf(text is not null && answer is null, "abrasionSensitive", ComponentImport.YesNoInvalid);
        return answer;
    }
}
