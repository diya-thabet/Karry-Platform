using System.Globalization;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Units;

namespace Karry.Modules.Materials.Domain;

/// <summary>
/// Material input rules (US-P1-AST-04 AC1, ADR-0025). Valid ranges are the formula handbook's (§1, draft until the
/// domain expert signs it off): density 1.2–3.2 t/m³, moisture 0–0.25, swell (derived) 0.10–0.80.
/// </summary>
public static partial class MaterialRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;
    public const decimal MinDensity = 1.2m;
    public const decimal MaxDensity = 3.2m;
    public const decimal MaxMoisture = 0.25m;
    public const decimal MinSwell = 0.10m;
    public const decimal MaxSwell = 0.80m;

    /// <summary>Up to 4 decimals: densities are measured to the kilogram per m³ at best.</summary>
    public const int Decimals = 4;

    public static readonly Error CodeInvalid = Error.Validation(
        "materials.code_invalid", "A code is 1 to 20 capital letters, digits, dashes, dots or slashes, starting with a letter or digit.");

    public static readonly Error NameInvalid = Error.Validation("materials.name_invalid", $"A name is 1 to {NameMaxLength} characters.");

    public static readonly Error KindInvalid = Error.Validation("materials.kind_invalid", "The kind is raw-rock or product.");

    public static readonly Error DensityRequired = Error.Validation("materials.density_required", "Give at least one density (bank, loose or compacted).");

    public static readonly Error MoistureInvalid = Error.Validation(
        "materials.moisture_invalid", $"Moisture is a mass fraction from 0 to {MaxMoisture.ToString(CultureInfo.InvariantCulture)} with at most {Decimals} decimals.");

    public static readonly Error Archived = Error.Conflict("materials.material_archived", "An archived material keeps its densities; restore it first.");

    public static readonly Error VersionNotFound = Error.NotFound("materials.density_version_not_found", "No density version starts on this date.");

    public static readonly Error LastVersion = Error.BusinessRule("materials.last_density_version", "A material keeps at least one density version.");

    public static Error DensityInvalid(MaterialState state) =>
        Error.Validation("materials.density_invalid", $"A density is from {MinDensity.ToString(CultureInfo.InvariantCulture)} to {MaxDensity.ToString(CultureInfo.InvariantCulture)} t/m³ with at most {Decimals} decimals.")
            .With("state", MaterialStates.Code(state));

    public static Error SwellInvalid(decimal swell) =>
        Error.Validation("materials.swell_invalid", "Bank and loose densities give a swell factor outside 0.10–0.80; check them.")
            .With("swell", decimal.Round(swell, 4).ToString(CultureInfo.InvariantCulture));

    public static Error DateInPast(DateOnly today) =>
        Error.Validation("materials.date_in_past", "Only densities from tomorrow on can change; past quantities keep theirs.")
            .With("today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public static Result<string> Code(string? code)
    {
        var value = code?.Trim().ToUpperInvariant();
        return value is not null && CodePattern().IsMatch(value) ? value : CodeInvalid;
    }

    public static Result<string> Name(string? name)
    {
        var value = name?.Trim();
        return value is { Length: > 0 and <= NameMaxLength } ? value : NameInvalid;
    }

    public static Result<MaterialKind> Kind(string? kind) => kind switch
    {
        "raw-rock" => MaterialKind.RawRock,
        "product" => MaterialKind.Product,
        _ => KindInvalid,
    };

    public static string KindCode(MaterialKind kind) => kind switch
    {
        MaterialKind.RawRock => "raw-rock",
        MaterialKind.Product => "product",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    [GeneratedRegex("^[A-Z0-9][A-Z0-9./-]{0,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
