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
        new("code", "Code", "Code", Required: true, Example: "CLI-0042"),
        new("legalName", "Legal name", "Raison sociale", Required: true, Example: "Carrières du Nord SARL"),
        new("taxId", "Tax ID", "Matricule fiscal", Required: false, Example: "1234567A"),
        new("paymentTermsDays", "Payment terms (days)", "Délai de paiement (jours)", Required: false, ImportColumnType.Number, Example: "30"),
        new("basis", "Invoicing basis", "Base de facturation", Required: false, List: "bases", Example: "t"),
        new("address", "Billing address", "Adresse de facturation", Required: false, Example: "12 rue du Port"),
        new("city", "City", "Ville", Required: false, Example: "Bizerte"),
        new("country", "Country", "Pays", Required: false, Example: "TN"),
        new("contactName", "Contact name", "Nom du contact", Required: false, Example: "Awa Diallo"),
        new("contactPhone", "Contact phone", "Téléphone du contact", Required: false, Example: "+216 71 000 000"),
        new("contactEmail", "Contact e-mail", "E-mail du contact", Required: false, Example: "achats@nord.example"),
        new("sites", "Allowed sites (codes)", "Sites autorisés (codes)", Required: false, List: "sites", Example: "NORD"),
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
            store.Add(Customer.Create(clock, Tenant, code, details, caller.Subject));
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
        var creates = new List<(string, CustomerDetails)>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            reader.Required(Columns);
            var code = reader.Text("code", CustomerRules.Code);
            var terms = reader.WholeNumber("paymentTermsDays");
            var siteIds = AllowedSites(reader, siteByCode);
            var customer = code is null ? null : existing.GetValueOrDefault(code);
            var details = reader.Issues.Count == 0 ? Details(reader, customer, terms, siteIds) : null;
            if (!planner.Accept(reader) || code is null || details is null)
            {
                continue;
            }

            if (customer is null)
            {
                creates.Add((code, details));
                planner.Plan(row, code, ImportAction.Create);
                continue;
            }

            planner.Plan(row, code, customer.Change(clock, details, caller.Subject));
        }

        return (planner.Validation, creates);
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
        IReadOnlyList<CustomerAddress> addresses = AnyGiven(reader, "address", "city", "country")
            ? [new CustomerAddress("billing", reader["address"]!, null, reader["city"]!, null, null, reader["country"]!)]
            : customer?.Addresses ?? [];
        IReadOnlyList<CustomerContact> contacts = AnyGiven(reader, "contactName", "contactPhone", "contactEmail")
            ? [new CustomerContact(reader["contactName"]!, null, reader["contactPhone"], reader["contactEmail"])]
            : customer?.Contacts ?? [];
        var basis = reader["basis"]?.Trim().ToLowerInvariant() ?? (customer is null ? null : CustomerRules.BasisCode(customer.Basis));
        var details = CustomerRules.Details(reader["legalName"], reader["taxId"], addresses, contacts, terms ?? customer?.PaymentTermsDays, basis,
            siteIds ?? customer?.AllowedSiteIds);
        if (details.IsSuccess)
        {
            return details.Value;
        }

        reader.Add(ColumnOfError.GetValueOrDefault(details.Error!.Code, "code"), details.Error!);
        return null;
    }

    private static bool AnyGiven(RowReader reader, params string[] columns) => columns.Any(column => reader[column] is not null);

    private static string? CodeOf(ImportRow row) => CustomerRules.Code(row["code"]) is { IsSuccess: true } code ? code.Value : null;
}
