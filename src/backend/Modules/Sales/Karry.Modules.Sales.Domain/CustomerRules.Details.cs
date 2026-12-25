using System.Net.Mail;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Sales.Domain;

/// <summary>A customer's details as they are sent, not yet checked.</summary>
public sealed record CustomerEntry
{
    public string? LegalName { get; init; }

    public string? TaxId { get; init; }

    public IReadOnlyList<CustomerAddress>? Addresses { get; init; }

    public IReadOnlyList<CustomerContact>? Contacts { get; init; }

    /// <summary>30 days when it is not given.</summary>
    public int? PaymentTermsDays { get; init; }

    /// <summary>Tonnes when it is not given.</summary>
    public string? Basis { get; init; }

    public IReadOnlyList<Guid>? AllowedSiteIds { get; init; }
}

public static partial class CustomerRules
{
    /// <summary>Checks and tidies the details (trimmed text, normalised tax ID, sorted distinct sites); the first problem answers.</summary>
    public static Result<CustomerDetails> Details(CustomerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var name = entry.LegalName?.Trim();
        var tax = TidyTaxId(entry.TaxId);
        var terms = entry.PaymentTermsDays ?? 30;
        var basis = Basis(entry.Basis ?? "t");
        var addresses = TidyAddresses(entry.Addresses);
        var contacts = TidyContacts(entry.Contacts);
        (bool Wrong, Error Error)[] checks =
        [
            (name is not { Length: > 0 and <= NameMaxLength }, NameInvalid),
            (tax is { Length: > TaxIdMaxLength }, TaxIdInvalid),
            (terms is < 0 or > MaxPaymentTermsDays, PaymentTermsInvalid),
            (!basis.IsSuccess, BasisInvalid),
            (addresses is null, AddressInvalid),
            (contacts is null, ContactInvalid),
            (addresses is { Count: > MaxAddresses }, AddressInvalid),
            (contacts is { Count: > MaxContacts }, ContactInvalid),
        ];
        return checks.FirstOrDefault(c => c.Wrong) is { Wrong: true } problem
            ? problem.Error
            : new CustomerDetails(name!, tax, addresses!, contacts!, terms, basis.Value, [.. (entry.AllowedSiteIds ?? []).Distinct().Order()]);
    }

    private static string? TidyTaxId(string? taxId) =>
        string.IsNullOrWhiteSpace(taxId) ? null : TaxIdSpaces().Replace(taxId.Trim().ToUpperInvariant(), string.Empty);

    /// <summary>The addresses trimmed, country codes in capitals; null when one is not a valid address (the count is checked after the contacts).</summary>
    private static List<CustomerAddress>? TidyAddresses(IReadOnlyList<CustomerAddress>? addresses)
    {
        var list = addresses ?? [];
        if (!list.All(IsAddress))
        {
            return null;
        }

        return [.. list.Select(a => new CustomerAddress(a.Kind, a.Line1.Trim(), Optional(a.Line2), a.City.Trim(), Optional(a.Region), Optional(a.PostalCode),
            a.Country.Trim().ToUpperInvariant()))];
    }

    /// <summary>A billing or delivery address with a first line, a city and a country, every part within <see cref="TextMaxLength"/>.</summary>
    private static bool IsAddress(CustomerAddress? address) =>
        address is { Kind: "billing" or "delivery" } && !new[] { address.Line1, address.City, address.Country }.Any(Blank)
        && !TooLong(address.Line1, address.Line2, address.City, address.Region, address.PostalCode, address.Country);

    /// <summary>The contacts trimmed; null when one is not a valid contact.</summary>
    private static List<CustomerContact>? TidyContacts(IReadOnlyList<CustomerContact>? contacts)
    {
        var list = contacts ?? [];
        if (!list.All(IsContact))
        {
            return null;
        }

        return [.. list.Select(c => new CustomerContact(c.Name.Trim(), Optional(c.Role), Optional(c.Phone), Optional(c.Email)))];
    }

    /// <summary>A contact with a name, every part within <see cref="TextMaxLength"/>, and a valid e-mail when one is given.</summary>
    private static bool IsContact(CustomerContact? contact) =>
        contact is not null && !Blank(contact.Name) && !TooLong(contact.Name, contact.Role, contact.Phone, contact.Email) && EmailReads(contact.Email);

    private static bool EmailReads(string? email) => Optional(email) is not { } text || MailAddress.TryCreate(text, out _);

    private static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool TooLong(params string?[] texts) => texts.Any(t => t is { Length: > TextMaxLength });

    [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
    private static partial Regex TaxIdSpaces();
}
