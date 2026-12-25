using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Organization.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using SupportedCurrency = Karry.SharedKernel.Monetary.Currency;

namespace Karry.Modules.Organization.Application;

/// <summary>
/// The <c>sites</c> import (US-P1-ORG-03, ADR-0027): one row per site, keyed by its code. A new code creates the site
/// (within the site limit, counted for the whole file); a known code changes its details, keeping its boundary, which
/// the template does not carry; an identical row is left as it is. An archived site is an error: it is restored on
/// screen, where the limit is checked. Validation prepares the changes on the loaded sites and never saves them; the
/// commit prepares them again, updates the shifts of changed sites and saves the whole file in one transaction.
/// </summary>
public sealed class SiteImport(
    ISiteStore store, ShiftInstances shifts, SiteCurrencyChange currency, ITenantDirectory tenants, ILimitGuard limits, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
    : IImportTarget
{
    public static readonly Error Archived = Error.Conflict("organization.site_archived", "This site is archived; restore it before importing it.");

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        ["organization.site_code_invalid"] = "code",
        ["organization.site_name_invalid"] = "name",
        ["organization.site_type_invalid"] = "type",
        ["organization.site_address_invalid"] = "address",
        ["organization.site_location_invalid"] = "latitude",
        ["organization.time_zone_unknown"] = "timeZone",
        ["organization.currency_unsupported"] = "currency",
    };

    public string Kind => "sites";

    public string Permission => OrganizationPermissions.SitesManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("code", "Code", "Code") { Required = true, Example = "CAR-NORD" },
        new("name", "Name", "Nom") { Required = true, Example = "Carrière Nord" },
        new("type", "Type", "Type") { Required = true, List = "types", Example = "quarry" },
        new("address", "Address", "Adresse") { Required = true, Example = "Route de Zaghouan km 12" },
        new("city", "City", "Ville") { Required = true, Example = "Zaghouan" },
        new("region", "Region", "Gouvernorat / région"),
        new("postalCode", "Postal code", "Code postal"),
        new("country", "Country", "Pays") { Required = true, Example = "TN" },
        new("latitude", "Latitude", "Latitude") { Required = true, Type = ImportColumnType.Number, Example = "36.4029" },
        new("longitude", "Longitude", "Longitude") { Required = true, Type = ImportColumnType.Number, Example = "10.1429" },
        new("timeZone", "Time zone", "Fuseau horaire") { Example = "Africa/Tunis" },
        new("currency", "Currency", "Devise") { List = "currencies" },
    ];

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["types"] = [.. SiteRules.TypeCodes],
            ["currencies"] = [.. SupportedCurrency.SupportedCodes.Order(StringComparer.Ordinal)],
        });

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        if (prepared.Validation.HasErrors)
        {
            return new ImportCommit(prepared.Validation, 0, 0, 0);
        }

        foreach (var details in prepared.Creates)
        {
            store.Add(Site.Create(clock, Tenant, details, caller.Subject));
        }

        // A new clock or address moves the stored shift instances, as a change on screen does.
        foreach (var site in prepared.Changed)
        {
            await shifts.ReconcileAsync(site, cancellationToken).ConfigureAwait(false);
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Sites need a tenant.");

    /// <summary>What a file would do: its rows' plan, the sites to create and the ones changed.</summary>
    private sealed record Prepared(ImportPlanner Planner)
    {
        public List<SiteDetails> Creates { get; } = [];

        public List<Site> Changed { get; } = [];

        public ImportValidation Validation => Planner.Validation;
    }

    private async Task<Prepared> PrepareAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var companyZone = (await tenants.FindAsync(Tenant, cancellationToken).ConfigureAwait(false))?.TimeZone;
        var codes = rows.Select(CodeOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.Code, StringComparer.Ordinal);
        var prepared = new Prepared(new ImportPlanner(rows, "code", CodeOf));
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            var details = Details(reader, companyZone);
            var site = details is null ? null : existing.GetValueOrDefault(details.Code);
            reader.AddIf(site is { Status: SiteStatus.Archived }, "code", Archived);
            await CheckCurrencyAsync(reader, (site, details?.Currency), cancellationToken).ConfigureAwait(false);
            if (prepared.Planner.Accept(reader) && details is not null)
            {
                PlanRow(prepared, row, (site, details));
            }
        }

        var creates = prepared.Creates.Count;
        if (creates > 0 && await limits.CheckCreateAsync(Metrics.Sites, creates, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            prepared.Planner.FileIssue(refused);
        }

        return prepared;
    }

    /// <summary>A new code is a site to create; a known one takes the row's details and keeps its boundary.</summary>
    private void PlanRow(Prepared prepared, ImportRow row, (Site? Site, SiteDetails Details) read)
    {
        if (read.Site is not { } site)
        {
            prepared.Creates.Add(read.Details);
            prepared.Planner.Plan(row, read.Details.Code, ImportAction.Create);
            return;
        }

        var change = site.Change(clock, read.Details with { Boundary = site.Boundary }, caller.Subject);
        if (change.Value)
        {
            prepared.Changed.Add(site);
        }

        prepared.Planner.Plan(row, site.Code, change.Value);
    }

    private async Task CheckCurrencyAsync(RowReader reader, (Site? Site, string? Next) change, CancellationToken cancellationToken)
    {
        if (change.Site is { } site && await currency.RefusalAsync(site, change.Next, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            reader.Add("currency", refused);
        }
    }

    /// <summary>The site's details as the API checks them (the company's time zone when the row gives none); null with an issue.</summary>
    private SiteDetails? Details(RowReader reader, string? companyZone)
    {
        reader.Required(Columns);
        var latitude = reader.Number("latitude");
        var longitude = reader.Number("longitude");
        if (reader.Issues.Count > 0)
        {
            return null;
        }

        var details = SiteRules.Validate(new SiteFields
        {
            Code = reader["code"],
            Name = reader["name"],
            Type = reader["type"]?.Trim().ToLowerInvariant(),
            AddressLine = reader["address"],
            City = reader["city"],
            Region = reader["region"],
            PostalCode = reader["postalCode"],
            Country = reader["country"],
            Latitude = (double)latitude!.Value,
            Longitude = (double)longitude!.Value,
            TimeZone = reader["timeZone"]?.Trim() ?? companyZone,
            Currency = reader["currency"],
        });
        if (details.IsSuccess)
        {
            return details.Value;
        }

        reader.Add(ColumnOfError.GetValueOrDefault(details.Error!.Code, "code"), details.Error!);
        return null;
    }

    private static string? CodeOf(ImportRow row) => row["code"]?.Trim().ToUpperInvariant() is { Length: > 0 } code ? code : null;
}
