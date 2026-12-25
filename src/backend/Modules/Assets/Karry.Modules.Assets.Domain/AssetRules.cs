using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Assets.Domain;

/// <summary>Asset input rules (US-P1-AST-02 AC1).</summary>
public static partial class AssetRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;
    public const int MakeMaxLength = 60;
    public const int SerialMaxLength = 40;
    public const int PlateMaxLength = 20;

    /// <summary>The oldest year and acquisition date accepted: older entries are typing mistakes.</summary>
    public const int FirstYear = 1950;

    public static readonly Error CodeInvalid = Error.Validation(
        "assets.code_invalid", "A code is 1 to 20 capital letters, digits, dashes, dots or slashes, starting with a letter or digit.");

    public static readonly Error NameInvalid = Error.Validation("assets.name_invalid", $"A name is 1 to {NameMaxLength} characters.");

    public static readonly Error TypeInvalid = Error.Validation("assets.type_invalid", "Choose a type from the catalogue.");

    public static readonly Error StatusInvalid = Error.Validation("assets.status_invalid", "The status is active, in-repair, idle or disposed.");

    /// <summary>The most a machine's fuel tank holds (the biggest haul trucks carry about 5 000 L).</summary>
    public const decimal FuelTankMaxLitres = 10_000m;

    public static readonly Error FuelTankInvalid = Error.Validation(
        "assets.fuel_tank_invalid", $"A fuel tank holds more than 0 and at most {FuelTankMaxLitres:0} litres, to 0.1 L.");

    public static readonly Error Disposed = Error.Conflict("assets.asset_disposed", "A disposed asset keeps its details; bring it back into use first.");

    public static Error TextTooLong(string field, int max) =>
        Error.Validation("assets.text_too_long", $"The {field} is at most {max} characters.").With("field", field).With("max", max);

    public static Error YearInvalid(int last) =>
        Error.Validation("assets.year_invalid", $"The year is from {FirstYear} to {last}.").With("last", last);

    public static Error AcquiredOnInvalid(DateOnly today) =>
        Error.Validation("assets.acquired_on_invalid", $"The acquisition date is from {FirstYear}-01-01 to today.")
            .With("today", today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The tank capacity (litres); null clears it.</summary>
    public static Result<decimal?> FuelTank(decimal? litres)
    {
        var valid = litres is not { } l || (l is > 0 and <= FuelTankMaxLitres && decimal.Round(l, 1) == l);
        return valid ? litres : FuelTankInvalid;
    }

    public static Result<string> Code(string? code)
    {
        var value = code?.Trim().ToUpperInvariant();
        return value is not null && CodePattern().IsMatch(value) ? value : CodeInvalid;
    }

    /// <summary>
    /// Validates and normalizes what describes an asset: blanks become null, serial numbers and plates are upper-case
    /// with single spaces, the year is up to next year (a machine ordered now) and the acquisition date up to today.
    /// </summary>
    public static Result<AssetDetails> Details(AssetDescription described, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(described);
        var (name, type, make, model, serialNumber, plate, year, acquiredOn) = described;
        var trimmedName = name?.Trim();
        if (trimmedName is not { Length: > 0 and <= NameMaxLength })
        {
            return NameInvalid;
        }

        if (AssetTypes.Find(type) is null)
        {
            return TypeInvalid;
        }

        if ((TextProblem(described) ?? DateProblem(described, today)) is { } problem)
        {
            return problem;
        }

        return new AssetDetails(trimmedName, type!, Optional(make), Optional(model), Optional(serialNumber)?.ToUpperInvariant(), Optional(plate)?.ToUpperInvariant(), year, acquiredOn);
    }

    /// <summary>The first of make, model, serial number and plate longer than allowed.</summary>
    private static Error? TextProblem(AssetDescription described)
    {
        var texts = new[]
        {
            ("make", described.Make, MakeMaxLength), ("model", described.Model, MakeMaxLength),
            ("serialNumber", described.SerialNumber, SerialMaxLength), ("plate", described.Plate, PlateMaxLength),
        };
        return texts.FirstOrDefault(t => Optional(t.Item2)?.Length > t.Item3) is { Item1: { } field, Item3: var max } ? TextTooLong(field, max) : null;
    }

    /// <summary>The year up to next year, the acquisition date up to today; neither before <see cref="FirstYear"/>.</summary>
    private static Error? DateProblem(AssetDescription described, DateOnly today)
    {
        if (described.Year is { } y && !YearFits(y, today))
        {
            return YearInvalid(today.Year + 1);
        }

        return described.AcquiredOn is { } on && !AcquiredFits(on, today) ? AcquiredOnInvalid(today) : null;
    }

    private static bool YearFits(int year, DateOnly today) => year >= FirstYear && year <= today.Year + 1;

    private static bool AcquiredFits(DateOnly on, DateOnly today) => on.Year >= FirstYear && on <= today;

    public static Result<AssetStatus> Status(string? status) => status switch
    {
        "active" => AssetStatus.Active,
        "in-repair" => AssetStatus.InRepair,
        "idle" => AssetStatus.Idle,
        "disposed" => AssetStatus.Disposed,
        _ => StatusInvalid,
    };

    public static string StatusCode(AssetStatus status) => status switch
    {
        AssetStatus.Active => "active",
        AssetStatus.InRepair => "in-repair",
        AssetStatus.Idle => "idle",
        AssetStatus.Disposed => "disposed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static string MeterKindCode(MeterKind kind) => kind switch
    {
        MeterKind.Hours => "hours",
        MeterKind.Km => "km",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Trimmed with inner runs of spaces collapsed; null when blank.</summary>
    private static string? Optional(string? value)
    {
        var text = value is null ? null : Spaces().Replace(value.Trim(), " ");
        return string.IsNullOrEmpty(text) ? null : text;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9./-]{0,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
