using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>One named case of the shared vectors.</summary>
public sealed record ShiftEntryVector(string Name, JsonElement Json)
{
    public override string ToString() => Name;
}

/// <summary><c>tests/vectors/shift-entry-rules.json</c>, the cases the server and the field app both answer.</summary>
public static class ShiftEntryVectors
{
    public static JsonElement All { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "shift-entry-rules.json"))).RootElement;

    /// <summary>The cases of a rule.</summary>
    public static TheoryData<ShiftEntryVector> Of(string rule) => Cases(All.GetProperty(rule));

    /// <summary>The records of a kind (<c>start</c>, <c>end</c>) that are <c>valid</c> or <c>invalid</c>.</summary>
    public static TheoryData<ShiftEntryVector> Records(string kind, string validity) => Cases(All.GetProperty("records").GetProperty(kind).GetProperty(validity));

    private static TheoryData<ShiftEntryVector> Cases(JsonElement list) => [.. list.EnumerateArray().Select(i => new ShiftEntryVector(i.GetProperty("name").GetString()!, i))];
}
