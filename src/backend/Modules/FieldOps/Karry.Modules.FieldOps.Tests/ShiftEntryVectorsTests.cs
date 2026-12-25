using System.Text.Json;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>
/// TC-P2-FO-012: the server's shift entry rules give exactly the answers of <c>tests/vectors/shift-entry-rules.json</c>,
/// the file the field app's tests read too (<c>shiftRules.test.ts</c>), so the tablet and the server never disagree on
/// a record's shape, a meter value, a time, Δ, continuity or an overlap.
/// </summary>
[Trait("TestCase", "TC-P2-FO-012")]
public sealed class ShiftEntryVectorsTests
{
    [Fact]
    public void Meter_values_read_as_the_vectors_say()
    {
        foreach (var valid in ShiftEntryVectors.All.GetProperty("meterValues").GetProperty("valid").EnumerateArray())
        {
            ShiftEntryRules.TryParseMeterValue(valid.GetProperty("text").GetString(), out var value).Should().BeTrue(valid.GetProperty("text").GetString());
            (value * 10).Should().Be(valid.GetProperty("tenths").GetInt64());
        }

        foreach (var invalid in ShiftEntryVectors.All.GetProperty("meterValues").GetProperty("invalid").EnumerateArray())
        {
            ShiftEntryRules.TryParseMeterValue(invalid.GetString(), out _).Should().BeFalse($"'{invalid.GetString()}'");
        }
    }

    [Fact]
    public void Instants_read_as_the_vectors_say()
    {
        foreach (var (section, expected) in new[] { ("valid", true), ("invalid", false) })
        {
            foreach (var text in ShiftEntryVectors.All.GetProperty("instants").GetProperty(section).EnumerateArray())
            {
                using var record = JsonDocument.Parse(JsonSerializer.Serialize(new { t = text.GetString() }));
                RecordFields.Instant(record.RootElement, "t", out _).Should().Be(expected, text.GetString());
            }
        }
    }

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Of), "endFlags", MemberType = typeof(ShiftEntryVectors))]
    public void An_end_raises_the_flags_of_the_vectors(ShiftEntryVector vector)
    {
        var v = vector.Json;

        var flags = ShiftEntryRules.EndFlags(
            new MeterRun(v.GetProperty("meterKind").GetString()!, v.Instant("startedAt"), v.Value("startValue"), v.Instant("endedAt"), v.Value("endValue")));

        flags.Should().Equal(v.Strings("flags"));
    }

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Of), "startFlags", MemberType = typeof(ShiftEntryVectors))]
    public void A_start_raises_the_flags_of_the_vectors(ShiftEntryVector vector)
    {
        var v = vector.Json;
        decimal? continuesFrom = v.GetProperty("continuesFrom").ValueKind == JsonValueKind.Null ? null : v.Value("continuesFrom");

        ShiftEntryRules.StartFlags(continuesFrom, v.Value("startValue")).Should().Equal(v.Strings("flags"));
    }

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Of), "overlaps", MemberType = typeof(ShiftEntryVectors))]
    public void Segments_overlap_as_the_vectors_say_in_either_order(ShiftEntryVector vector)
    {
        var v = vector.Json;
        var (a, b) = (v.GetProperty("a"), v.GetProperty("b"));

        ShiftEntryRules.Overlaps(a.Instant("start"), a.OptionalInstant("end"), b.Instant("start"), b.OptionalInstant("end")).Should().Be(v.GetProperty("overlaps").GetBoolean());
        ShiftEntryRules.Overlaps(b.Instant("start"), b.OptionalInstant("end"), a.Instant("start"), a.OptionalInstant("end")).Should().Be(v.GetProperty("overlaps").GetBoolean());
    }

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Records), "start", "valid", MemberType = typeof(ShiftEntryVectors))]
    public void A_valid_start_record_is_read(ShiftEntryVector vector) =>
        StartShiftEntry.ReadRecord(vector.Json.GetProperty("record")).Should().NotBeNull();

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Records), "start", "invalid", MemberType = typeof(ShiftEntryVectors))]
    public void An_invalid_start_record_is_refused(ShiftEntryVector vector) =>
        StartShiftEntry.ReadRecord(vector.Json.GetProperty("record")).Should().BeNull();

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Records), "end", "valid", MemberType = typeof(ShiftEntryVectors))]
    public void A_valid_end_record_is_read(ShiftEntryVector vector) =>
        EndShiftEntry.ReadRecord(vector.Json.GetProperty("record")).Should().NotBeNull();

    [Theory]
    [MemberData(nameof(ShiftEntryVectors.Records), "end", "invalid", MemberType = typeof(ShiftEntryVectors))]
    public void An_invalid_end_record_is_refused(ShiftEntryVector vector) =>
        EndShiftEntry.ReadRecord(vector.Json.GetProperty("record")).Should().BeNull();
}
