using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// The <c>stock-items</c> import (US-P5-INV-02 AC2, ADR-0027): one row per item, keyed by its code. A new code adds the
/// item; a known one changes what the row's cells say, and an empty optional cell keeps what the item has. A company
/// whose plan does not include inventory imports nothing.
/// </summary>
public sealed class ItemImport(IStockItemStore store, ICallerAccess caller, IEntitlementResolver plans, ITenantContext tenant, TimeProvider clock)
    : IImportTarget
{
    private static readonly Error NotInPlan = Error.Forbidden(EntitlementMiddleware.FeatureNotInPlanCode, "The plan does not include inventory.")
        .With("feature", Features.Inventory);

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [ItemSheet.CodeInvalid.Code] = "code",
        [ItemSheet.NameInvalid.Code] = "name",
        [ItemSheet.ChoiceUnknown.Code] = "category",
        [ItemSheet.SerialNeedsPieces.Code] = "unit",
        [ItemLists.PartNumbersInvalid.Code] = "partNumbers",
        [ItemLists.PacksInvalid.Code] = "packName",
        [StockItem.Archived.Code] = "code",
    };

    public string Kind => "stock-items";

    public string Permission => InventoryPermissions.ItemsManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("code", "Code", "Code", Required: true, Example: "FIL-01"),
        new("name", "Name", "Nom", Required: true, Example: "Filtre à huile"),
        new("category", "Category", "Catégorie", Required: true, List: "categories", Example: "filter"),
        new("unit", "Unit", "Unité", Required: true, List: "units", Example: "pcs"),
        new("tracking", "Followed by", "Suivi par", Required: false, List: "trackings", Example: "none"),
        new("criticality", "Criticality", "Criticité", Required: false, List: "criticalities", Example: "B"),
        new("partNumbers", "Part numbers (; between)", "Références (; entre)", Required: false),
        new("packName", "Pack", "Conditionnement", Required: false, Example: "Carton"),
        new("packQuantity", "Units in a pack", "Unités par conditionnement", Required: false, ImportColumnType.Number, Example: "12"),
    ];

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["categories"] = ItemSheet.Categories,
            ["units"] = ItemSheet.Units,
            ["trackings"] = ItemSheet.Trackings,
            ["criticalities"] = ItemSheet.Criticalities,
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

        foreach (var sheet in prepared.Creates)
        {
            store.Add(StockItem.Create(clock, Tenant, sheet, caller.Subject));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");

    private async Task<(ImportValidation Validation, List<ItemSheet> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var entitlements = await plans.ResolveAsync(Tenant, cancellationToken).ConfigureAwait(false);
        if (!entitlements.Features.Contains(Features.Inventory))
        {
            return (new ImportValidation([ImportIssue.ForFile(NotInPlan)], []), []);
        }

        var codes = rows.Select(KeyOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var known = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(i => i.Code, StringComparer.Ordinal);
        var planner = new ImportPlanner(rows, "code", KeyOf);
        var creates = new List<ItemSheet>();
        foreach (var row in rows)
        {
            Plan(row, KeyOf(row) is { } key ? known.GetValueOrDefault(key) : null, planner, creates);
        }

        return (planner.Validation, creates);
    }

    /// <summary>One row: its cells over what a known item already says, checked like a form, then added or changed.</summary>
    private void Plan(ImportRow row, StockItem? item, ImportPlanner planner, List<ItemSheet> creates)
    {
        var reader = new RowReader(row);
        reader.Required(Columns);
        var input = ItemRow.Read(reader, item?.Sheet);
        if (!planner.Accept(reader))
        {
            return;
        }

        var sheet = ItemSheet.Of(input);
        if (!sheet.IsSuccess)
        {
            Refuse(planner, row, sheet.Error!);
        }
        else if (item is null)
        {
            creates.Add(sheet.Value);
            planner.Plan(row, sheet.Value.Code, ImportAction.Create);
        }
        else
        {
            Change(row, item, sheet.Value, planner);
        }
    }

    private void Change(ImportRow row, StockItem item, ItemSheet sheet, ImportPlanner planner)
    {
        var changed = item.Change(clock, sheet, caller.Subject);
        if (changed.IsSuccess)
        {
            planner.Plan(row, sheet.Code, changed.Value);
        }
        else
        {
            Refuse(planner, row, changed.Error!);
        }
    }

    private static void Refuse(ImportPlanner planner, ImportRow row, Error error) =>
        planner.Refuse(row, ColumnOfError.GetValueOrDefault(error.Code, "code"), error);

    private static string? KeyOf(ImportRow row) => row["code"]?.Trim() is { Length: > 0 } code ? code.ToUpperInvariant() : null;
}
