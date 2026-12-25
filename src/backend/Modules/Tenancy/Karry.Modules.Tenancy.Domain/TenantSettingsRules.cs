using Karry.SharedKernel.Results;
using NodaTime;
using SupportedCurrency = Karry.SharedKernel.Monetary.Currency;

namespace Karry.Modules.Tenancy.Domain;

/// <summary>What a company's settings may be (US-P1-TEN-04 AC1): each value is checked before anything is stored.</summary>
public static class TenantSettingsRules
{
    public const int LegalNameMaxLength = 200;

    /// <summary>
    /// Brand colours must carry white text (the apps' header and the sign-in button): contrast at least 4.5:1 against
    /// white (WCAG 2.2 AA, 1.4.3).
    /// </summary>
    public const double MinimumContrastWithWhite = 4.5;

    /// <summary>
    /// Languages the apps are translated into (ADR-0020 catalogs, `supportedLanguages` of @karry/i18n): French, English,
    /// Arabic, Malinké in Latin script (`emk`) and in N'Ko script (`nqo`).
    /// </summary>
    public static IReadOnlyList<string> Languages { get; } = ["fr", "en", "ar", "emk", "nqo"];

    /// <summary>Settings of a new company until its administrator changes them.</summary>
    public static TenantSettings DefaultsFor(string name) => new(name, null, "fr", "EUR", UnitSystem.Metric, "UTC", 1);

    /// <summary>The settings as they are kept (spaces and case tidied), or the first problem in the order of the form.</summary>
    public static Result<TenantSettings> Create(UpdateTenantSettings asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var name = string.Join(' ', (asked.LegalName ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var colour = string.IsNullOrWhiteSpace(asked.PrimaryColour) ? null : asked.PrimaryColour.Trim().ToUpperInvariant();
        var units = UnitsOf(asked.UnitSystem);
        Error?[] problems =
        [
            NameProblem(name), ColourProblem(colour), LanguageProblem(asked.Language), CurrencyProblem(asked.Currency),
            units is null ? Error.Validation("tenant.unit_system_invalid", "The unit system must be metric or imperial.") : null,
            TimeZoneProblem(asked.TimeZone), FiscalMonthProblem(asked.FiscalYearStartMonth),
        ];
        return problems.FirstOrDefault(p => p is not null) is { } problem
            ? problem
            : new TenantSettings(name, colour, asked.Language!, asked.Currency!, units!.Value, asked.TimeZone!, asked.FiscalYearStartMonth);
    }

    private static Error? NameProblem(string name) =>
        name.Length is < 2 or > LegalNameMaxLength || name.Any(char.IsControl)
            ? Error.Validation("tenant.legal_name_invalid", $"The legal name must be 2–{LegalNameMaxLength} characters.")
            : null;

    private static Error? ColourProblem(string? text)
    {
        if (text is null)
        {
            return null;
        }

        if (BrandColour.Parse(text) is not { } colour)
        {
            return Error.Validation("tenant.colour_invalid", "The colour must be written #RRGGBB.");
        }

        return colour.ContrastWithWhite < MinimumContrastWithWhite
            ? Error.Validation("tenant.colour_contrast", "This colour is too light for white text; choose a darker shade (contrast at least 4.5:1).")
                .With("minimumContrast", MinimumContrastWithWhite)
            : null;
    }

    private static Error? LanguageProblem(string? language) =>
        language is not null && Languages.Contains(language, StringComparer.Ordinal)
            ? null
            : Error.Validation("tenant.language_unsupported", $"The language must be one of: {string.Join(", ", Languages)}.");

    private static Error? CurrencyProblem(string? currency) =>
        currency is not null && SupportedCurrency.SupportedCodes.Contains(currency)
            ? null
            : Error.Validation("tenant.currency_unsupported", $"The currency must be one of: {string.Join(", ", SupportedCurrency.SupportedCodes.Order(StringComparer.Ordinal))}.");

    /// <summary>The unit system by its name in any case; null for another word, and for a number.</summary>
    private static UnitSystem? UnitsOf(string? text) =>
        !int.TryParse(text, out _) && Enum.TryParse<UnitSystem>(text, ignoreCase: true, out var units) && Enum.IsDefined(units) ? units : null;

    private static Error? TimeZoneProblem(string? timeZone) =>
        timeZone is not null && DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) is not null
            ? null
            : Error.Validation("tenant.time_zone_unknown", "The time zone must be an IANA name such as Africa/Tunis.");

    private static Error? FiscalMonthProblem(int month) =>
        month is >= 1 and <= 12 ? null : Error.Validation("tenant.fiscal_month_invalid", "The fiscal year starts in a month from 1 to 12.");
}
