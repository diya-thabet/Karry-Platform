namespace Karry.Modules.Tenancy.Domain;

/// <summary>Units the company works in by default (US-P1-TEN-04); every stored quantity still carries its own unit.</summary>
public enum UnitSystem
{
    Metric = 1,
    Imperial = 2,
}

/// <summary>
/// A company's settings (US-P1-TEN-04 AC1): legal name, brand colour, default language, functional currency, unit system,
/// default time zone and fiscal year start. <see cref="TenantSettingsRules"/> makes valid ones; the logo is a <see cref="TenantLogo"/>.
/// </summary>
public sealed record TenantSettings(
    string LegalName, string? PrimaryColour, string Language, string Currency, UnitSystem UnitSystem, string TimeZone, int FiscalYearStartMonth);

/// <summary>New settings, every field given (a full replacement).</summary>
public sealed record UpdateTenantSettings(
    string? LegalName, string? PrimaryColour, string? Language, string? Currency, string? UnitSystem, string? TimeZone, int FiscalYearStartMonth);
