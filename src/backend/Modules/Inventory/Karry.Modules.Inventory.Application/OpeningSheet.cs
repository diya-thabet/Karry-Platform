using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What an opening-balances file says: its checks, the store it is for and the lines it makes.</summary>
public sealed record OpeningRead(ImportValidation Validation, Warehouse? Store, IReadOnlyList<ReceiptLineInput> Lines);

/// <summary>Reads the rows of an opening-balances file like the lines of goods received, one line to a row.</summary>
public sealed class OpeningSheet(IWarehouseStore stores, IStockItemStore items, ReceiptPoster poster, StockAccess access, OpeningPlan plan)
{
    public static readonly Error OneStore = Error.Validation("inventory.opening_one_store", "A file is the opening balance of one store.");

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [StockRules.QuantityInvalid.Code] = "quantity",
        [StockRules.PackUnknown.Code] = "quantity",
        [StockRules.PriceInvalid.Code] = "unitPrice",
        [Batch.LotInvalid.Code] = "lot",
        [Batch.SerialsInvalid.Code] = "serial",
    };

    public async Task<OpeningRead> ReadAsync(IReadOnlyList<ImportRow> rows, IReadOnlyList<ImportColumn> columns, CancellationToken cancellationToken)
    {
        if (!await plan.IncludesInventoryAsync(cancellationToken).ConfigureAwait(false))
        {
            return Refused(ImportIssue.ForFile(ItemImport.NotInPlan));
        }

        var store = await StoreOfFileAsync(rows, cancellationToken).ConfigureAwait(false);
        if (store.Issues.Count > 0)
        {
            return Refused([.. store.Issues]);
        }

        var codes = rows.Select(row => row["item"]?.Trim().ToUpperInvariant()).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var known = (await items.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.Code, StringComparer.Ordinal);
        var planner = new ImportPlanner(rows, "serial", SerialKey);
        var lines = new List<ReceiptLineInput>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            reader.Required(columns);
            var line = Line(reader, known);
            await Count(reader, line, cancellationToken).ConfigureAwait(false);
            if (planner.Accept(reader) && line is not null)
            {
                lines.Add(line);
                planner.Plan(row, row["item"]!.Trim().ToUpperInvariant(), ImportAction.Create);
            }
        }

        return new(planner.Validation, store.Store, lines);
    }

    /// <summary>The one store the file is for, or what is wrong with it.</summary>
    private async Task<(Warehouse? Store, IReadOnlyList<ImportIssue> Issues)> StoreOfFileAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var named = rows.Select(row => row["store"]?.Trim()).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (named.Count != 1)
        {
            return (null, named.Count > 1 ? [ImportIssue.ForFile(OneStore)] : []);
        }

        var store = await StoreAsync(named[0]!, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess ? (store.Value, []) : (null, [.. rows.Select(row => ImportIssue.Error(row, "store", store.Error))]);
    }

    private static string? SerialKey(ImportRow row) => row["serial"] is { } serial ? $"{row["item"]?.Trim().ToUpperInvariant()}|{Batch.Tidy(serial)}" : null;

    private static OpeningRead Refused(params ImportIssue[] issues) => new(new ImportValidation(issues, []), null, []);

    private static ReceiptLineInput? Line(RowReader reader, Dictionary<string, StockItem> known)
    {
        var quantity = reader.Number("quantity") ?? (reader["serial"] is null ? null : 1m);
        var price = reader.Number("unitPrice");
        if (quantity is null && !reader.HasIssueOn("quantity"))
        {
            reader.Add("quantity", Error.Validation(ImportCodes.ValueRequired, "A quantity is required."));
        }

        if (reader["item"]?.Trim().ToUpperInvariant() is not { } code || !known.TryGetValue(code, out var item))
        {
            reader.AddIf(!reader.HasIssueOn("item"), "item", StockRules.ItemUnusable);
            return null;
        }

        return new()
        {
            ItemId = item.Id.Value,
            Quantity = quantity.GetValueOrDefault(),
            UnitPrice = price,
            Lot = reader["lot"]?.Trim(),
            Serials = reader["serial"] is { } serial ? [serial] : null,
        };
    }

    /// <summary>The line checked as goods received are: its quantity, price, lot and serial number against its item.</summary>
    private async Task Count(RowReader reader, ReceiptLineInput? line, CancellationToken cancellationToken)
    {
        if (line is null || reader.Issues.Count > 0)
        {
            return;
        }

        var counted = await poster.CountAsync([line], markStocked: false, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            reader.Add(ColumnOfError.GetValueOrDefault(counted.Error.Code, "item"), counted.Error);
        }
    }

    private async Task<Result<Warehouse>> StoreAsync(string name, CancellationToken cancellationToken)
    {
        var all = await stores.ListAsync(includeArchived: false, cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(store => string.Equals(store.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found
            ? await access.ReceivingAsync(found.Id, cancellationToken).ConfigureAwait(false)
            : WarehouseRegister.NotFound;
    }
}

/// <summary>Whether the company's plan includes inventory.</summary>
public sealed class OpeningPlan(IEntitlementResolver plans, ITenantContext tenant)
{
    public async Task<bool> IncludesInventoryAsync(CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");
        return (await plans.ResolveAsync(company, cancellationToken).ConfigureAwait(false)).Features.Contains(Features.Inventory);
    }
}
