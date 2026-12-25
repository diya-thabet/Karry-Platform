using System.Globalization;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Monetary;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Sales.Domain;

/// <summary>Customer input rules (US-P3-SAL-01).</summary>
public static partial class CustomerRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 200;
    public const int TaxIdMaxLength = 40;
    public const int ReasonMaxLength = 300;
    public const int TextMaxLength = 200;
    public const int MaxPaymentTermsDays = 365;
    public const int MaxAddresses = 10;
    public const int MaxContacts = 20;

    public static readonly Error CodeInvalid = Error.Validation(
        "sales.customer_code_invalid", "A code is 1 to 20 capital letters, digits or dashes, starting with a letter or digit.");

    public static readonly Error NameInvalid = Error.Validation("sales.customer_name_invalid", $"The legal name is 1 to {NameMaxLength} characters.");

    public static readonly Error TaxIdInvalid = Error.Validation("sales.customer_tax_id_invalid", $"A tax ID is up to {TaxIdMaxLength} characters.");

    public static readonly Error PaymentTermsInvalid = Error.Validation(
        "sales.customer_payment_terms_invalid", $"Payment terms are 0 to {MaxPaymentTermsDays} days.");

    public static readonly Error BasisInvalid = Error.Validation("sales.customer_basis_invalid", "The invoicing basis is t or m3-loose.");

    public static readonly Error AddressInvalid = Error.Validation(
        "sales.customer_address_invalid", $"An address has a kind (billing or delivery), a first line, a city and a country; up to {MaxAddresses} addresses.");

    public static readonly Error ContactInvalid = Error.Validation(
        "sales.customer_contact_invalid", $"A contact has a name, and a valid e-mail when one is given; up to {MaxContacts} contacts.");

    public static readonly Error ReasonInvalid = Error.Validation(
        "sales.customer_block_reason_invalid", $"Blocking needs a reason the weighmaster can read (1 to {ReasonMaxLength} characters).");

    public static readonly Error CreditLimitInvalid = Error.Validation(
        "sales.customer_credit_limit_invalid", "A credit limit is a positive amount with a known currency.");

    public static Result<string> Code(string? code)
    {
        var value = code?.Trim().ToUpperInvariant();
        return value is not null && CodePattern().IsMatch(value) ? value : CodeInvalid;
    }

    public static Result<string> Reason(string? reason)
    {
        var value = reason?.Trim();
        return value is { Length: > 0 and <= ReasonMaxLength } ? value : ReasonInvalid;
    }

    public static Result<InvoicingBasis> Basis(string? basis) => basis switch
    {
        "t" => InvoicingBasis.Tonnes,
        "m3-loose" => InvoicingBasis.CubicMetresLoose,
        _ => BasisInvalid,
    };

    public static string BasisCode(InvoicingBasis basis) => basis switch
    {
        InvoicingBasis.Tonnes => "t",
        InvoicingBasis.CubicMetresLoose => "m3-loose",
        _ => throw new ArgumentOutOfRangeException(nameof(basis), basis, null),
    };

    public static Result<Money?> CreditLimit(decimal? amount, string? currency)
    {
        if (amount is null)
        {
            return (Money?)null;
        }

        if (amount <= 0m || string.IsNullOrWhiteSpace(currency))
        {
            return CreditLimitInvalid;
        }

        try
        {
            return (Money?)Money.Of(amount.Value, currency.Trim().ToUpperInvariant());
        }
        catch (ArgumentException)
        {
            return CreditLimitInvalid;
        }
    }

    /// <summary>Equal details, list contents compared item by item (records compare lists by reference).</summary>
    public static bool Same(CustomerDetails a, CustomerDetails b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return SameTerms(a, b) && SameLists(a, b);
    }

    private static bool SameTerms(CustomerDetails a, CustomerDetails b) =>
        (a.LegalName, a.TaxId, a.PaymentTermsDays, a.Basis) == (b.LegalName, b.TaxId, b.PaymentTermsDays, b.Basis);

    private static bool SameLists(CustomerDetails a, CustomerDetails b) =>
        a.Addresses.SequenceEqual(b.Addresses) && a.Contacts.SequenceEqual(b.Contacts) && a.AllowedSiteIds.SequenceEqual(b.AllowedSiteIds);

    public static string? Text(Money? money) =>
        money is { } value ? string.Create(CultureInfo.InvariantCulture, $"{value.Amount} {value.Currency.Code}") : null;

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{0,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
