using System.Text.Json;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>
/// A part Karry proposes. Its figures are Karry's drafts, to be confirmed by the company: not a manufacturer's or an
/// industry's (carry-over C-12).
/// </summary>
public sealed record LibraryPart
{
    public required string Key { get; init; }

    public required string Category { get; init; }

    public required IReadOnlyList<string> AssetTypes { get; init; }

    public required IReadOnlyList<RatedLife> Lives { get; init; }

    public required string Criticality { get; init; }

    public int LeadTimeDays { get; init; }

    public bool AbrasionSensitive { get; init; }

    /// <summary>The part as an entry under the name the company gives it.</summary>
    public ComponentInput Named(string? name) => new()
    {
        Name = name,
        Category = Category,
        AssetTypes = AssetTypes,
        Lives = [.. Lives.Select(life => new LifeInput(life.Unit, life.Amount))],
        Criticality = Criticality,
        LeadTimeDays = LeadTimeDays,
        AbrasionSensitive = AbrasionSensitive,
    };
}

/// <summary>The proposed parts (US-P4-MNT-01 AC2), the same for every company; the apps translate their keys.</summary>
public static class ComponentLibrary
{
    public static IReadOnlyList<LibraryPart> All { get; } = Load();

    public static LibraryPart? Find(string? key) => All.SingleOrDefault(part => string.Equals(part.Key, key, StringComparison.Ordinal));

    private static List<LibraryPart> Load()
    {
        using var stream = typeof(ComponentLibrary).Assembly.GetManifestResourceStream("component-library.json")
            ?? throw new InvalidOperationException("The part library is missing from the build.");
        return JsonSerializer.Deserialize<List<LibraryPart>>(stream, JsonSerializerOptions.Web)!;
    }
}
