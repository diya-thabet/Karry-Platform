using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Materials.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Materials.Application;

/// <summary>
/// The <c>materials</c> import (US-P1-ORG-03, ADR-0027): one row per material, keyed by its code, with its densities.
/// A new code creates the material with these densities from <c>effectiveFrom</c> (default: the company's today). A
/// known code changes its name and kind; different densities become a version from a future <c>effectiveFrom</c> (past
/// quantities keep theirs, as on screen), so without one they are an error on the row. Empty densities leave a known
/// material's versions as they are. An archived material is an error. Validation prepares the changes on the loaded
/// materials and never saves them; the commit prepares them again and saves the whole file in one transaction.
/// </summary>
public sealed class MaterialImport(IMaterialStore store, MaterialOperations materials, ICallerAccess caller, ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [MaterialRules.CodeInvalid.Code] = "code",
        [MaterialRules.NameInvalid.Code] = "name",
        [MaterialRules.KindInvalid.Code] = "kind",
        [MaterialRules.DensityRequired.Code] = "bank",
        [MaterialRules.MoistureInvalid.Code] = "moisture",
        ["materials.swell_invalid"] = "loose",
        ["materials.date_in_past"] = "effectiveFrom",
        [MaterialRules.Archived.Code] = "code",
    };

    public string Kind => "materials";

    public string Permission => MaterialsPermissions.CatalogManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("code", "Code", "Code", Required: true, Example: "G-8/16"),
        new("name", "Name", "Nom", Required: true, Example: "Gravier 8/16"),
        new("kind", "Kind", "Nature", Required: true, List: "kinds", Example: "product"),
        new("bank", "Bank density (t/m³)", "Densité en place (t/m³)", Required: false, ImportColumnType.Number, Example: "2.65"),
        new("loose", "Loose density (t/m³)", "Densité foisonnée (t/m³)", Required: false, ImportColumnType.Number, Example: "1.6"),
        new("compacted", "Compacted density (t/m³)", "Densité compactée (t/m³)", Required: false, ImportColumnType.Number),
        new("moisture", "Moisture (fraction)", "Humidité (fraction)", Required: false, ImportColumnType.Number, Example: "0.03"),
        new("effectiveFrom", "Densities from", "Densités à partir du", Required: false, ImportColumnType.Date),
    ];

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["kinds"] = [MaterialRules.KindCode(MaterialKind.RawRock), MaterialRules.KindCode(MaterialKind.Product)],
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

        foreach (var (code, name, kind, version) in prepared.Creates)
        {
            store.Add(Material.Create(clock, Tenant, code, name, kind, version, caller.Subject));
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Materials need a tenant.");

    private async Task<(ImportValidation Validation, List<(string Code, string Name, MaterialKind Kind, DensityVersion Version)> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var today = await materials.TodayAsync(cancellationToken).ConfigureAwait(false);
        var codes = rows.Select(CodeOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(m => m.Code, StringComparer.Ordinal);
        var planner = new ImportPlanner(rows, "code", CodeOf);
        var creates = new List<(string, string, MaterialKind, DensityVersion)>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            var read = Read(reader, existing, today);
            if (!planner.Accept(reader) || read is null)
            {
                continue;
            }

            if (read.Material is not { } material)
            {
                creates.Add((read.Code, read.Name, read.Kind, read.Version!));
                planner.Plan(row, read.Code, ImportAction.Create);
                continue;
            }

            var changed = Changed(material, read, today);
            if (changed.IsSuccess)
            {
                planner.Plan(row, read.Code, changed.Value);
            }
            else
            {
                planner.Refuse(row, ColumnOf(changed.Error!), changed.Error!);
            }
        }

        return (planner.Validation, creates);
    }

    /// <summary>A row read without issue: the material's code, name and kind, the density version it gives (if any), and the material when the code is known.</summary>
    private sealed record MaterialRow(string Code, string Name, MaterialKind Kind, DensityVersion? Version, Material? Material);

    /// <summary>The density cells of a row and the day they apply from.</summary>
    private sealed record DensityCells(decimal? Bank, decimal? Loose, decimal? Compacted, decimal? Moisture, DateOnly? From)
    {
        public bool Given => new[] { Bank, Loose, Compacted, Moisture }.Any(value => value is not null);
    }

    /// <summary>The row read and checked; a known material without densities in the row keeps its versions. Null when it has an issue.</summary>
    private MaterialRow? Read(RowReader reader, Dictionary<string, Material> existing, DateOnly today)
    {
        reader.Required(Columns);
        var densities = new DensityCells(reader.Number("bank"), reader.Number("loose"), reader.Number("compacted"), reader.Number("moisture"), reader.Date("effectiveFrom"));
        var code = Check(reader, "code", MaterialRules.Code(reader["code"]));
        var name = Check(reader, "name", MaterialRules.Name(reader["name"]));
        var kind = reader.Value("kind", text => MaterialRules.Kind(text.Trim().ToLowerInvariant()));
        var material = code is null ? null : existing.GetValueOrDefault(code);
        reader.AddIf(material is { Status: MaterialStatus.Archived }, "code", MaterialRules.Archived);
        var version = reader.Issues.Count == 0 && (material is null || densities.Given)
            ? Check(reader, "bank", MaterialRules.Version(densities.From ?? today, densities.Bank, densities.Loose, densities.Compacted, densities.Moisture))
            : null;
        return code is not null && name is not null && kind is { } materialKind ? new MaterialRow(code, name, materialKind, version, material) : null;
    }

    /// <summary>The known material's new name and kind, and its density version unless the one in force that day is the same (the date alone is no change).</summary>
    private Result<bool> Changed(Material material, MaterialRow read, DateOnly today)
    {
        var changed = material.Change(clock, read.Name, read.Kind, caller.Subject);
        if (read.Version is not { } version || SameAsInForce(material, version))
        {
            return changed;
        }

        var set = material.SetVersion(clock, version, today, caller.Subject);
        return set.IsSuccess ? changed || set.Value : set.Error!;
    }

    private static bool SameAsInForce(Material material, DensityVersion version) =>
        material.VersionOn(version.EffectiveFrom) is { } current && current with { EffectiveFrom = version.EffectiveFrom } == version;

    /// <summary>A rule's result on a cell (the rule runs on an empty cell too, as through the API); the error goes to the cell it names.</summary>
    private static T? Check<T>(RowReader reader, string column, Result<T> result)
        where T : class
    {
        if (result.IsSuccess)
        {
            return result.Value;
        }

        reader.Add(ColumnOf(result.Error!, column), result.Error!);
        return default;
    }

    // A density error names its state (bank, loose, compacted), which is also its column.
    private static string ColumnOf(Error error, string fallback = "code") =>
        error.Extensions.TryGetValue("state", out var state) ? (string)state : ColumnOfError.GetValueOrDefault(error.Code, fallback);

    private static string? CodeOf(ImportRow row) => MaterialRules.Code(row["code"]) is { IsSuccess: true } code ? code.Value : null;
}
