using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Materials.Contracts;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Application;

/// <summary>
/// The <c>products</c> import (US-P3-SAL-02 AC1, ADR-0027): one row per product, keyed by its code, naming its material
/// by the material's code (a sold fraction of the company, so materials are imported first). A new code creates the
/// product; a known code changes its name, material and sale unit; an archived product is an error (restore it on
/// screen first). Nothing is saved unless every row is valid.
/// </summary>
public sealed class ProductImport(IProductStore store, IMaterialDirectory materials, ICallerAccess caller, ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    public static readonly Error Archived = Error.Conflict("sales.product_archived", "This product is archived: restore it before changing it.");

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [ProductRules.CodeInvalid.Code] = "code",
        [ProductRules.NameInvalid.Code] = "name",
        [ProductRules.MaterialRequired.Code] = "material",
        [ProductRules.SaleUnitInvalid.Code] = "saleUnit",
    };

    public string Kind => "products";

    public string Permission => SalesPermissions.ProductsManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("code", "Code", "Code") { Required = true, Example = "G-8/16" },
        new("name", "Name", "Nom") { Required = true, Example = "Gravier 8/16" },
        new("material", "Material (code)", "Matériau (code)") { Required = true, List = "materials", Example = "G-8/16" },
        new("saleUnit", "Sale unit", "Unité de vente") { List = "units", Example = "t" },
    ];

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["materials"] = [.. (await SoldAsync(cancellationToken).ConfigureAwait(false)).Keys.Order(StringComparer.Ordinal)],
            ["units"] = [CustomerRules.BasisCode(InvoicingBasis.Tonnes), CustomerRules.BasisCode(InvoicingBasis.CubicMetresLoose)],
        };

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
            store.Add(Product.Create(clock, Tenant, code, details, caller.Subject));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");

    /// <summary>The company's sold fractions that are not archived, by material code.</summary>
    private async Task<Dictionary<string, Guid>> SoldAsync(CancellationToken cancellationToken) =>
        (await materials.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(m => m is { IsProduct: true, Archived: false }).ToDictionary(m => m.Code, m => m.Id, StringComparer.OrdinalIgnoreCase);

    private async Task<(ImportValidation Validation, List<(string Code, ProductDetails Details)> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var codes = rows.Select(CodeOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(p => p.Code, StringComparer.Ordinal);
        var sold = await SoldAsync(cancellationToken).ConfigureAwait(false);
        var planner = new ImportPlanner(rows, "code", CodeOf);
        var creates = new List<(string, ProductDetails)>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            reader.Required(Columns);
            var code = reader.Text("code", ProductRules.Code);
            var materialId = reader.Lookup("material", sold, ProductOperations.MaterialNotSold);
            var product = code is null ? null : existing.GetValueOrDefault(code);
            reader.AddIf(product is { Status: ProductStatus.Archived }, "code", Archived);
            var details = reader.Issues.Count == 0 ? Details(reader, product, materialId) : null;
            if (!planner.Accept(reader) || code is null || details is null)
            {
                continue;
            }

            if (product is null)
            {
                creates.Add((code, details));
                planner.Plan(row, code, ImportAction.Create);
                continue;
            }

            planner.Plan(row, code, product.Change(clock, details, caller.Subject));
        }

        return (planner.Validation, creates);
    }

    /// <summary>The product's details as the API checks them; an empty sale unit keeps the known product's. Null with an issue.</summary>
    private static ProductDetails? Details(RowReader reader, Product? product, Guid? materialId)
    {
        var unit = reader["saleUnit"]?.Trim().ToLowerInvariant() ?? (product is null ? null : CustomerRules.BasisCode(product.SaleUnit));
        var details = ProductRules.Details(reader["name"], materialId, unit);
        if (details.IsSuccess)
        {
            return details.Value;
        }

        reader.Add(ColumnOfError.GetValueOrDefault(details.Error!.Code, "code"), details.Error!);
        return null;
    }

    private static string? CodeOf(ImportRow row) => ProductRules.Code(row["code"]) is { IsSuccess: true } code ? code.Value : null;
}
