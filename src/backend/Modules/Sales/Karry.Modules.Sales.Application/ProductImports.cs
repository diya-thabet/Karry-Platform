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
            store.Add(Product.Create(clock, Tenant, new NewProduct(code, details, caller.Subject)));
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
        var lookup = new ProductLookup(existing, sold);
        var creates = new List<(string Code, ProductDetails Details)>();
        foreach (var row in rows)
        {
            if (PlanRow(planner, row, lookup) is { } created)
            {
                creates.Add(created);
            }
        }

        return (planner.Validation, creates);
    }

    /// <summary>What rows are checked against: the products the file names, by code, and the company's sold fractions by code.</summary>
    private sealed record ProductLookup(Dictionary<string, Product> Existing, Dictionary<string, Guid> Sold);

    /// <summary>A row read without issue: its code, the known product (if any) and the checked details.</summary>
    private sealed record ProductRow(string Code, Product? Product, ProductDetails Details);

    /// <summary>One row: refused with its issues, an update of a known product, or the product to create.</summary>
    private (string Code, ProductDetails Details)? PlanRow(ImportPlanner planner, ImportRow row, ProductLookup lookup)
    {
        var reader = new RowReader(row);
        var read = Read(reader, lookup);
        if (!planner.Accept(reader) || read is null)
        {
            return null;
        }

        if (read.Product is not { } product)
        {
            planner.Plan(row, read.Code, ImportAction.Create);
            return (read.Code, read.Details);
        }

        planner.Plan(row, read.Code, product.Change(clock, read.Details, caller.Subject));
        return null;
    }

    /// <summary>Every cell of the row read and checked (the reader collects the issues); null when the row has an issue.</summary>
    private ProductRow? Read(RowReader reader, ProductLookup lookup)
    {
        reader.Required(Columns);
        var code = reader.Text("code", ProductRules.Code);
        var materialId = reader.Lookup("material", lookup.Sold, ProductOperations.MaterialNotSold);
        var product = code is null ? null : lookup.Existing.GetValueOrDefault(code);
        reader.AddIf(product is { Status: ProductStatus.Archived }, "code", Archived);
        if (code is null || reader.Issues.Count > 0)
        {
            return null;
        }

        return Details(reader, product, materialId) is { } details ? new ProductRow(code, product, details) : null;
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
