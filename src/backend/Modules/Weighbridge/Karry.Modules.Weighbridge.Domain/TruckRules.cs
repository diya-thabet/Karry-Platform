using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Domain;

/// <summary>Truck and hauler input rules (US-P3-SAL-04).</summary>
public static partial class TruckRules
{
    public const int PlateMaxLength = 20;
    public const int NameMaxLength = 200;
    public const int PhoneMaxLength = 40;

    /// <summary>The heaviest tare or payload accepted, in kg: no road truck comes near 100 t empty or loaded.</summary>
    public const decimal MaxKg = 100_000m;

    public static readonly Error PlateInvalid = Error.Validation(
        "weighbridge.truck_plate_invalid", "A plate has 2 to 20 letters, digits, spaces or dashes, with at least one letter or digit.");

    public static readonly Error HaulerNameInvalid = Error.Validation("weighbridge.hauler_name_invalid", $"A hauler's name is 1 to {NameMaxLength} characters.");

    public static readonly Error PhoneInvalid = Error.Validation("weighbridge.hauler_phone_invalid", $"A phone number is up to {PhoneMaxLength} characters.");

    public static readonly Error TareInvalid = Error.Validation(
        "weighbridge.truck_tare_invalid", "A registered tare is a positive mass in kg (whole kg) with the day it was established, not in the future, and how (weighed or declared).");

    public static readonly Error PayloadInvalid = Error.Validation("weighbridge.truck_payload_invalid", "The legal payload is a positive mass in kg (whole kg).");

    public static readonly Error AxlesInvalid = Error.Validation(
        "weighbridge.truck_axles_invalid", "The axle configuration is a number of axles (2 to 9), or units joined by + (e.g. 2+3).");

    /// <summary>The plate as written: capitals, single spaces, dashes kept. Letters of any script are kept (Arabic plates).</summary>
    public static Result<string> Plate(string? plate)
    {
        var value = Spaces().Replace(plate?.Trim().ToUpperInvariant() ?? string.Empty, " ");
        return IsPlate(value) ? value : PlateInvalid;
    }

    /// <summary>
    /// The search and uniqueness key: letters and digits only, upper case, accents and spaces removed
    /// ("123 tu-4567" → "123TU4567"), so the way a plate is typed never makes a second truck (TC-P3-WB-016).
    /// </summary>
    public static string Key(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToUpperInvariant(c));
            }
        }

        return builder.ToString();
    }

    public static Result<string> HaulerName(string? name)
    {
        var value = name?.Trim();
        return value is { Length: > 0 and <= NameMaxLength } && Key(value).Length > 0 ? value : HaulerNameInvalid;
    }

    public static Result<string?> Phone(string? phone)
    {
        var value = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        return value is { Length: > PhoneMaxLength } ? PhoneInvalid : value;
    }

    /// <summary>2 to <see cref="PlateMaxLength"/> characters of letters, digits, spaces or dashes, with at least two letters or digits.</summary>
    private static bool IsPlate(string value) => value.Length is >= 2 and <= PlateMaxLength && PlatePattern().IsMatch(value) && Key(value).Length >= 2;

    [GeneratedRegex(@"^[\p{L}\p{Nd}][\p{L}\p{Nd} -]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlatePattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
