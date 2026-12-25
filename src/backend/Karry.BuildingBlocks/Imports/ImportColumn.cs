namespace Karry.BuildingBlocks.Imports;

/// <summary>How a template formats a column: text (so Excel never turns a code such as <c>1/2</c> into a date), number or date.</summary>
public enum ImportColumnType
{
    Text = 1,
    Number = 2,
    Date = 3,
}

/// <summary>
/// A column of an import template (ADR-0027): its stable key, its headers in English and French (either is accepted when
/// reading, in any order), whether a value is required, its type, the list its drop-down uses and an example value.
/// </summary>
public sealed record ImportColumn(string Key, string English, string French)
{
    public bool Required { get; init; }

    public ImportColumnType Type { get; init; } = ImportColumnType.Text;

    public string? List { get; init; }

    public string? Example { get; init; }

    public string HeaderIn(string language) => language == "fr" ? French : English;
}
