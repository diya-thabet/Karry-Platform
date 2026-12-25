using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Application;

/// <summary>
/// The <c>customers</c> import (US-P3-SAL-01, ADR-0027, TC-P3-SAL-004): one row per customer, keyed by its code. A new
/// code creates the customer; a known code changes its legal name, tax ID, payment terms and basis, and its billing
/// address, contact and allowed sites only when those cells are filled (empty keeps what the customer has). Sites are
/// codes separated by commas or semicolons. The credit limit is not imported (a sensitive field, set on screen). Blocked
/// customers are changed like any other: blocking is a decision made on screen. Nothing is saved unless every row is valid.
/// </summary>
public sealed class CustomerImport(ICustomerStore store, ISiteDirectory sites, ICallerAccess caller, ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    private static readonly char[] SiteSeparators = [',', ';'];

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [CustomerRules.CodeInvalid.Code] = "code",
        [CustomerRules.NameInvalid.Code] = "legalName",
        [CustomerRules.TaxIdInvalid.Code] = "taxId",
        [CustomerRules.PaymentTermsInvalid.Code] = "paymentTermsDays",
        [CustomerRules.BasisInvalid.Code] = "basis",
        [CustomerRules.AddressInvalid.Code] = "address",
        [CustomerRules.ContactInvalid.Code] = "contactName",
    };

    public string Kind => "customers";

    public string Permission => SalesPermissions.CustomersManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("code", "Code", "Code") { Required = true, Example = "CLI-0042" },
        new("legalName", "Legal name", "Raison sociale") { Required = true, Example = "Carrières du Nord SARL" },
        new("taxId", "Tax ID", "Matricule fiscal") { Example = "1234567A" },
        new("paymentTermsDays", "Payment terms (days)", "Délai de paiement (jours)") { Type = ImportColumnType.Number, Example = "30" },
        new("basis", "Invoicing basis", "Base de facturation") { List = "bases", Example = "t" },
        new("address", "Billing address", "Adresse de facturation") { Example = "12 rue du Port" },
        new("city", "City", "Ville") { Example = "Bizerte" },
        new("country", "Country", "Pays") { Example = "TN" },
        new("contactName", "Contact name", "Nom du contact") { Example = "Awa Diallo" },
        new("contactPhone", "Contact phone", "Téléphone du contact") { Example = "+216 71 000 000" },
        new("contactEmail", "Contact e-mail", "E-mail du contact") { Example = "achats@nord.example" },
        new("sites", "Allowed sites (codes)", "Sites autorisés (codes)") { List = "sites", Example = "NORD" },
    ];

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken)
    {
        var siteCodes = (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).Where(s => !s.Archived).Select(s => s.Code).ToList();
        return new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["bases"] = [CustomerRules.BasisCode(InvoicingBasis.Tonnes), CustomerRules.BasisCode(InvoicingBasis.CubicMetresLoose)],
            ["sites"] = siteCodes,
        };
    }

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        if (prepared.Validation.HasErrors)
        {
            return new ImportCommit(prepared.Validation, 0, 0, 0);
        }

        foreach (var (code, details) in prepared.Creates)
        {
            store.Add(Customer.Create(clock, Tenant, new NewCustomer(code, details, caller.Subject)));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");

    private async Task<(ImportValidation Validation, List<(string Code, CustomerDetails Details)> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var codes = rows.Select(CodeOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Code, StringComparer.Ordinal);
        var siteByCode = (await sites.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => !s.Archived).ToDictionary(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase);
        var planner = new ImportPlanner(rows, "code", CodeOf);
        var lookup = new CustomerLookup(existing, siteByCode);
        var creates = new List<(string Code, CustomerDetails Details)>();
        foreach (var row in rows)
        {
            if (PlanRow(planner, row, lookup) is { } created)
            {
                creates.Add(created);
            }
        }

        return (planner.Validation, creates);
    }

    /// <summary>What rows are checked against: the customers the file names, by code, and the company's active sites by code.</summary>
    private sealed record CustomerLookup(Dictionary<string, Customer> Existing, Dictionary<string, Guid> SiteByCode);

    /// <summary>A row read without issue: its code, the known customer (if any) and the checked details.</summary>
    private sealed record CustomerRow(string Code, Customer? Customer, CustomerDetails Details);

    /// <summary>One row: refused with its issues, an update of a known customer, or the customer to create.</summary>
    private (string Code, CustomerDetails Details)? PlanRow(ImportPlanner planner, ImportRow row, CustomerLookup lookup)
    {
        var reader = new RowReader(row);
        var read = Read(reader, lookup);
        if (!planner.Accept(reader) || read is null)
        {
            return null;
        }

        if (read.Customer is not { } customer)
        {
            planner.Plan(row, read.Code, ImportAction.Create);
            return (read.Code, read.Details);
        }

        planner.Plan(row, read.Code, customer.Change(clock, read.Details, caller.Subject));
        return null;
    }

    /// <summary>Every cell of the row read and checked (the reader collects the issues); null when the code or details are missing.</summary>
    private CustomerRow? Read(RowReader reader, CustomerLookup lookup)
    {
        reader.Required(Columns);
        var code = reader.Text("code", CustomerRules.Code);
        var terms = reader.WholeNumber("paymentTermsDays");
        var siteIds = AllowedSites(reader, lookup.SiteByCode);
        var customer = code is null ? null : lookup.Existing.GetValueOrDefault(code);
        var details = reader.Issues.Count == 0 ? Details(reader, customer, terms, siteIds) : null;
        if (code is null || details is null)
        {
            return null;
        }

        return new CustomerRow(code, customer, details);
    }

    /// <summary>The sites the row allows, by code (comma or semicolon separated); the first unknown one is an error.</summary>
    private static List<Guid>? AllowedSites(RowReader reader, Dictionary<string, Guid> siteByCode)
    {
        if (reader["sites"] is not { } text)
        {
            return null;
        }

        var ids = new List<Guid>();
        foreach (var siteCode in text.Split(SiteSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!siteByCode.TryGetValue(siteCode, out var siteId))
            {
                reader.Add("sites", CustomerOperations.SiteUnknown);
                break;
            }

            ids.Add(siteId);
        }

        return ids;
    }

    /// <summary>
    /// The customer's details as the API checks them: the row's billing address and contact when it gives any, else the
    /// known customer's; empty optional cells keep what the customer has. Null with an issue.
    /// </summary>
    private static CustomerDetails? Details(RowReader reader, Customer? customer, int? terms, List<Guid>? siteIds)
    {
        var details = CustomerRules.Details(new CustomerEntry
        {
            LegalName = reader["legalName"],
            TaxId = reader["taxId"],
            Addresses = AddressesOf(reader, customer),
            Contacts = ContactsOf(reader, customer),
            PaymentTermsDays = terms ?? customer?.PaymentTermsDays,
            Basis = BasisOf(reader, customer),
            AllowedSiteIds = siteIds ?? customer?.AllowedSiteIds,
        });
        if (details.IsSuccess)
        {
            return details.Value;
        }

        reader.Add(ColumnOfError.GetValueOrDefault(details.Error!.Code, "code"), details.Error!);
        return null;
    }

    /// <summary>The row's billing address when it gives any part of one, else the known customer's addresses.</summary>
    private static IReadOnlyList<CustomerAddress> AddressesOf(RowReader reader, Customer? customer) =>
        AnyGiven(reader, "address", "city", "country")
            ? [new CustomerAddress("billing", reader["address"]!, null, reader["city"]!, null, null, reader["country"]!)]
            : customer?.Addresses ?? [];

    /// <summary>The row's contact when it gives any part of one, else the known customer's contacts.</summary>
    private static IReadOnlyList<CustomerContact> ContactsOf(RowReader reader, Customer? customer) =>
        AnyGiven(reader, "contactName", "contactPhone", "contactEmail")
            ? [new CustomerContact(reader["contactName"]!, null, reader["contactPhone"], reader["contactEmail"])]
            : customer?.Contacts ?? [];

    /// <summary>The row's pricing basis, else the known customer's.</summary>
    private static string? BasisOf(RowReader reader, Customer? customer) =>
        reader["basis"]?.Trim().ToLowerInvariant() ?? (customer is null ? null : CustomerRules.BasisCode(customer.Basis));

    private static bool AnyGiven(RowReader reader, params string[] columns) => columns.Any(column => reader[column] is not null);

    private static string? CodeOf(ImportRow row) => CustomerRules.Code(row["code"]) is { IsSuccess: true } code ? code.Value : null;
}
