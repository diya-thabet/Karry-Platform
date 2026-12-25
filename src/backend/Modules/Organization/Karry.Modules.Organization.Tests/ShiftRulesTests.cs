using Karry.Modules.Organization.Application;
using Karry.Modules.Organization.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Organization.Tests;

/// <summary>A shift as a person types it.</summary>
public sealed record TypedShift(string Code, string Start, string End, IReadOnlyList<string> Days);

/// <summary>Shift pattern and non-working day input (US-P1-ORG-02 AC1–AC2): each refusal has its own code.</summary>
[Trait("Story", "US-P1-ORG-02")]
public sealed class ShiftRulesTests
{
    private static readonly string[] Week = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    /// <summary>Days off as typed, and the code of the refusal (none: accepted).</summary>
    public static TheoryData<NonWorkingDayInput, string?> Days => new()
    {
        { new("public-holiday", "Fête de l'indépendance"), null },
        { new("CLOSURE", "Inventaire"), null },
        { new("holiday", "x"), "organization.day_kind_invalid" },
        { new("other", " "), "organization.day_name_invalid" },
    };

    /// <summary>Pairs of shifts that cannot be together, and the code of the refusal.</summary>
    public static TheoryData<TypedShift, TypedShift, string> Refused => new()
    {
        { new("A", "06:00", "18:00", ["mon"]), new("B", "17:00", "20:00", ["mon"]), "organization.shifts_overlap" },
        { new("A", "22:00", "06:00", ["sun"]), new("B", "05:00", "13:00", ["mon"]), "organization.shifts_overlap" },
        { new("A", "6:00", "18:00", ["mon"]), new("B", "18:00", "06:00", ["mon"]), "organization.shift_time_invalid" },
        { new("A", "06:00", "24:00", ["mon"]), new("B", "18:00", "06:00", ["mon"]), "organization.shift_time_invalid" },
        { new("A", "06:00", "18:00", ["lundi"]), new("B", "18:00", "06:00", ["mon"]), "organization.shift_days_invalid" },
    };

    private static Result<IReadOnlyList<ShiftDefinition>> Validate(params IEnumerable<TypedShift> shifts) =>
        ShiftRules.Validate([.. shifts.Select(s => ((string?)s.Code, (string?)$"Shift {s.Code}", (string?)s.Start, (string?)s.End, (IReadOnlyList<string>?)s.Days))]);

    [Fact]
    public void Two_twelve_hour_shifts_are_valid_and_normalised()
    {
        var shifts = Validate(new TypedShift("day", "06:00", "18:00", Week), new("night", "18:00", "06:00", Week)).Value;

        shifts.Select(s => s.Code).Should().Equal("DAY", "NIGHT");
        shifts[1].WallLength().Should().Be(TimeSpan.FromHours(12), "an end before the start is the next day");
        shifts[0].Days.Should().HaveCount(7).And.StartWith(DayOfWeek.Monday);
        ShiftRules.Snapshot(shifts)[1].Should().BeEquivalentTo(new ShiftSnapshot("NIGHT", "Shift night", "18:00", "06:00", Week));
    }

    [Fact]
    public void A_shift_with_equal_start_and_end_lasts_24_hours()
    {
        Validate(new TypedShift("FULL", "07:00", "07:00", Week)).Value.Single().WallLength().Should().Be(TimeSpan.FromHours(24));
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Invalid_pairs_of_shifts_are_refused(TypedShift first, TypedShift second, string code) => Validate(first, second).Error!.Code.Should().Be(code);

    [Fact]
    public void A_night_shift_on_sunday_and_a_morning_shift_on_monday_do_not_overlap_when_they_meet()
    {
        Validate(new TypedShift("N", "22:00", "06:00", ["sun"]), new("M", "06:00", "14:00", ["mon"])).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Other_refusals_have_their_own_codes()
    {
        ShiftRules.Validate([]).Error!.Code.Should().Be("organization.shifts_invalid");
        ShiftRules.Validate(null).Error!.Code.Should().Be("organization.shifts_invalid");
        Validate(Enumerable.Range(0, 13).Select(i => new TypedShift($"S{i}", "00:00", "00:01", ["mon"]))).Error!.Code.Should().Be("organization.shifts_invalid");
        Validate(new TypedShift("A B", "06:00", "18:00", Week)).Error!.Code.Should().Be("organization.shift_code_invalid");
        Validate(new TypedShift("A", "06:00", "12:00", ["mon"]), new("a", "12:00", "18:00", ["mon"])).Error!.Code.Should().Be("organization.shift_code_duplicate");
        ShiftRules.Validate([("A", " ", "06:00", "18:00", Week)]).Error!.Code.Should().Be("organization.shift_name_invalid");
        ShiftRules.Validate([("A", "Jour", "06:00", "18:00", [])]).Error!.Code.Should().Be("organization.shift_days_invalid");
        ShiftRules.Validate([("A", "Jour", "06:00", "18:00", ["mon", "Mon"])]).Error!.Code.Should().Be("organization.shift_days_invalid");
    }

    [Theory]
    [MemberData(nameof(Days))]
    public void Non_working_days_have_a_known_kind_and_a_name(NonWorkingDayInput input, string? code)
    {
        var day = ShiftRules.ValidateDay(input.Kind, input.Name);

        if (code is null)
        {
            day.IsSuccess.Should().BeTrue();
            ShiftRules.KindCode(day.Value.Kind).Should().Be(input.Kind!.ToLowerInvariant());
        }
        else
        {
            day.Error!.Code.Should().Be(code);
        }
    }
}
