using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>
/// The <c>components</c> import (US-P4-MNT-01, ADR-0027): one row per part, keyed by its name. A new name adds the
/// part; a known one changes what the row's cells say, and an empty optional cell keeps what the part has (a life per
/// unit). A row that gives a life or a lead time confirms a draft from the library. A company whose plan does not
/// include maintenance imports nothing.
/// </summary>
public sealed class ComponentImport(
    IComponentStore store, IAssetTypeBook types, ICallerAccess caller, IEntitlementResolver plans, ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    public static readonly Error YesNoInvalid = Error.Validation("maintenance.yes_no_invalid", "Write yes or no.");

    private static readonly Error NotInPlan = Error.Forbidden(EntitlementMiddleware.FeatureNotInPlanCode, "The plan does not include maintenance.")
        .With("feature", Features.Maintenance);

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [ComponentRules.NameInvalid.Code] = "name",
        [ComponentRules.CategoryInvalid.Code] = "category",
        [ComponentRules.AssetTypesInvalid.Code] = "assetTypes",
        [ComponentRules.LivesInvalid.Code] = "hours",
        [ComponentRules.CriticalityInvalid.Code] = "criticality",
        [ComponentRules.SupplierInvalid.Code] = "supplier",
        [ComponentRules.LeadTimeInvalid.Code] = "leadTimeDays",
        [ComponentRules.PartNumbersInvalid.Code] = "partNumbers",
        [ComponentType.Archived.Code] = "name",
    };

    public string Kind => "components";

    public string Permission => MaintenancePermissions.CatalogManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("name", "Name", "Nom", Required: true, Example: "Dents de godet"),
        new("category", "Kind of part", "Nature", Required: true, List: "categories", Example: "wear-part"),
        new("assetTypes", "Machine types (; between)", "Types d’engin (; entre)", Required: true, Example: "excavator; wheel-loader"),
        new("criticality", "Criticality", "Criticité", Required: true, List: "criticalities", Example: "A"),
        new("hours", "Life in hours", "Durée en heures", Required: false, ImportColumnType.Number, Example: "500"),
        new("km", "Life in km", "Durée en km", Required: false, ImportColumnType.Number),
        new("days", "Life in days", "Durée en jours", Required: false, ImportColumnType.Number),
        new("tonnes", "Life in tonnes", "Durée en tonnes", Required: false, ImportColumnType.Number),
        new("leadTimeDays", "Lead time (days)", "Délai d’approvisionnement (jours)", Required: false, ImportColumnType.Number, Example: "21"),
        new("supplier", "Supplier", "Fournisseur", Required: false),
        new("partNumbers", "Part numbers (; between)", "Références (; entre)", Required: false),
        new("abrasionSensitive", "Sensitive to abrasion", "Sensible à l’abrasion", Required: false, List: "yesNo", Example: "yes"),
    ];

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["categories"] = ComponentRules.Categories,
            ["criticalities"] = ComponentRules.Criticalities,
            ["yesNo"] = ["yes", "no"],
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
            store.Add(ComponentType.Create(clock, Tenant, sheet, caller.Subject));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant.");

    private async Task<(ImportValidation Validation, List<ComponentSheet> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var entitlements = await plans.ResolveAsync(Tenant, cancellationToken).ConfigureAwait(false);
        if (!entitlements.Features.Contains(Features.Maintenance))
        {
            return (new ImportValidation([ImportIssue.ForFile(NotInPlan)], []), []);
        }

        var names = rows.Select(KeyOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var known = (await store.FindByNamesAsync(names, cancellationToken).ConfigureAwait(false)).ToDictionary(p => p.NameKey, StringComparer.Ordinal);
        var planner = new ImportPlanner(rows, "name", KeyOf);
        var creates = new List<ComponentSheet>();
        foreach (var row in rows)
        {
            Plan(row, KeyOf(row) is { } key ? known.GetValueOrDefault(key) : null, planner, creates);
        }

        return (planner.Validation, creates);
    }

    /// <summary>One row: its cells over what a known part already says, checked like a form, then added or changed.</summary>
    private void Plan(ImportRow row, ComponentType? part, ImportPlanner planner, List<ComponentSheet> creates)
    {
        var reader = new RowReader(row);
        reader.Required(Columns);
        var input = ComponentRow.Read(reader, part?.Sheet);
        if (!planner.Accept(reader))
        {
            return;
        }

        var sheet = ComponentRules.Sheet(input, types.Knows);
        if (!sheet.IsSuccess)
        {
            Refuse(planner, row, sheet.Error!);
            return;
        }

        var key = ComponentType.KeyOf(sheet.Value.Name);
        if (part is null)
        {
            creates.Add(sheet.Value);
            planner.Plan(row, key, ImportAction.Create);
            return;
        }

        var confirmed = sheet.Value with { Unconfirmed = part.Sheet.Unconfirmed && !ComponentRow.GivesFigures(row) };
        var changed = part.Change(clock, confirmed, caller.Subject);
        if (changed.IsSuccess)
        {
            planner.Plan(row, key, changed.Value ? ImportAction.Update : ImportAction.Unchanged);
        }
        else
        {
            Refuse(planner, row, changed.Error!);
        }
    }

    private static void Refuse(ImportPlanner planner, ImportRow row, Error error) =>
        planner.Refuse(row, ColumnOfError.GetValueOrDefault(error.Code, "name"), error);

    private static string? KeyOf(ImportRow row) => row["name"]?.Trim() is { Length: > 0 } name ? ComponentType.KeyOf(name) : null;
}
