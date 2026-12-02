using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Application;

/// <summary>
/// The <c>assets</c> import (US-P1-ORG-03, ADR-0027): one row per machine, keyed by its code. A new code registers the
/// asset with its type's default meters, as on screen; a known code changes its details and moves it to the row's site;
/// an identical row is left as it is. The same rules and ledger events as through the API, with the importer's sites:
/// a site the importer does not manage is an error on that row. Validation prepares the changes on the loaded assets and
/// never saves them; the commit prepares them again and saves the whole file in one transaction.
/// </summary>
public sealed class AssetImport(
    IAssetStore store, IMeterStore meters, ISiteDirectory sites, AssetOperations assets, ILimitGuard limits, ICallerAccess caller, ITenantContext tenant,
    TimeProvider clock) : IImportTarget
{
    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [AssetRules.NameInvalid.Code] = "name",
        [AssetRules.TypeInvalid.Code] = "type",
        ["assets.year_invalid"] = "year",
        ["assets.acquired_on_invalid"] = "acquiredOn",
    };

    public string Kind => "assets";

    public string Permission => AssetsPermissions.RegistryManage;

    public IReadOnlyList<ImportColumn> Columns => AssetColumns;

    /// <summary>The columns of the assets file, in template order (the demo fleet file uses them too).</summary>
    public static IReadOnlyList<ImportColumn> AssetColumns { get; } =
    [
        new("code", "Code", "Code", Required: true, Example: "PEL-01"),
        new("name", "Name", "Nom", Required: true, Example: "Pelle CAT 336"),
        new("type", "Type", "Type", Required: true, List: "types", Example: "excavator"),
        new("site", "Site", "Site", Required: true, List: "sites"),
        new("make", "Make", "Marque", Required: false, Example: "Caterpillar"),
        new("model", "Model", "Modèle", Required: false, Example: "336"),
        new("serialNumber", "Serial number", "N° de série", Required: false),
        new("plate", "Plate", "Immatriculation", Required: false),
        new("year", "Year", "Année", Required: false, ImportColumnType.Number, Example: "2019"),
        new("acquiredOn", "Acquired on", "Date d'acquisition", Required: false, ImportColumnType.Date, Example: "2019-03-15"),
    ];

    /// <summary>The type codes, and the codes of the active sites the importer manages.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["types"] = [.. AssetTypes.All.Select(t => t.Code)],
            ["sites"] = [.. (await ManagedSitesAsync(cancellationToken).ConfigureAwait(false)).Keys.Order(StringComparer.Ordinal)],
        };

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        return await ImportSaving.SaveAsync(prepared.Validation, prepared.Create, store, cancellationToken).ConfigureAwait(false);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Assets need a tenant.");

    private async Task<(ImportValidation Validation, Action Create)> PrepareAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var context = await ContextAsync(rows, cancellationToken).ConfigureAwait(false);
        var planner = new ImportPlanner(rows, "code", CodeOf);
        var creates = new List<NewAsset>();
        foreach (var row in rows)
        {
            if (Read(new RowReader(row), context, planner) is not { } read)
            {
                continue;
            }

            if (read.Existing is not { } asset)
            {
                creates.Add(new NewAsset(read.Code, read.Details, read.SiteId));
                planner.Plan(row, read.Code, ImportAction.Create);
                continue;
            }

            // Both run: a row can change the details and move the asset at once.
            var detailsChanged = asset.Change(clock, read.Details, caller.Subject).Value;
            var moved = asset.MoveTo(clock, read.SiteId, caller.Subject).Value;
            planner.Plan(row, asset.Code, detailsChanged || moved);
        }

        if (creates.Count > 0 && await limits.CheckCreateAsync(Metrics.Assets, creates.Count, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            planner.FileIssue(refused);
        }

        return (planner.Validation, () => Create(creates, context.Today));
    }

    /// <summary>What every row is checked against: today, the sites the importer manages, and the assets the file names.</summary>
    private sealed record AssetContext(DateOnly Today, Dictionary<string, Guid> Sites, Func<Guid, bool> Manages, Dictionary<string, Asset> Existing);

    /// <summary>A row read without issue: the asset's code, details and site, and the asset when the code is known.</summary>
    private sealed record AssetRow(string Code, AssetDetails Details, Guid SiteId, Asset? Existing);

    private sealed record NewAsset(string Code, AssetDetails Details, Guid SiteId);

    private async Task<AssetContext> ContextAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var today = await assets.TodayAsync(cancellationToken).ConfigureAwait(false);
        var managedSites = await ManagedSitesAsync(cancellationToken).ConfigureAwait(false);
        var manage = caller.Current.ScopeOf(AssetsPermissions.RegistryManage);
        var codes = rows.Select(CodeOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var existing = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.Code, StringComparer.Ordinal);
        return new AssetContext(today, managedSites, manage.CoversSite, existing);
    }

    /// <summary>
    /// The row read and checked: its cells, a disposed asset (an error) and an asset on a site the importer does not
    /// manage (an error); null when it has an issue, which the planner keeps.
    /// </summary>
    private AssetRow? Read(RowReader reader, AssetContext context, ImportPlanner planner)
    {
        reader.Required(Columns);
        var code = reader.Text("code", AssetRules.Code);
        var siteId = reader.Lookup("site", context.Sites, AssetOperations.SiteInvalid);
        var details = Details(reader, context.Today);
        var asset = code is null ? null : context.Existing.GetValueOrDefault(code);
        reader.AddIf(asset is { Status: AssetStatus.Disposed }, "code", AssetRules.Disposed);
        reader.AddIf(asset is { Status: not AssetStatus.Disposed } && !context.Manages(asset.SiteId), "site", AssetOperations.SiteForbidden);
        var accepted = planner.Accept(reader);
        return accepted && code is not null && details is not null && siteId is { } site ? new AssetRow(code, details, site, asset) : null;
    }

    /// <summary>The asset's details as the API checks them; a details error is not repeated over a year or date that did not read.</summary>
    private static AssetDetails? Details(RowReader reader, DateOnly today)
    {
        var year = reader.WholeNumber("year");
        var acquiredOn = reader.Date("acquiredOn");
        if (reader["name"] is null || reader["type"] is null)
        {
            return null;
        }

        var details = AssetRules.Details(new AssetDescription(reader["name"], reader["type"], reader["make"], reader["model"], reader["serialNumber"], reader["plate"], year, acquiredOn), today);
        if (details.IsSuccess)
        {
            return details.Value;
        }

        reader.AddIf(!reader.HasIssueOn("year") && !reader.HasIssueOn("acquiredOn"), ColumnOf(details.Error!), details.Error!);
        return null;
    }

    /// <summary>The new assets, each with its type's default meters, as on screen.</summary>
    private void Create(List<NewAsset> creates, DateOnly today)
    {
        foreach (var (code, details, siteId) in creates)
        {
            var asset = Asset.Register(clock, Tenant, new Domain.NewAsset(code, details, siteId, caller.Subject));
            store.Add(asset);
            foreach (var kind in AssetTypes.Find(details.Type)!.DefaultMeters)
            {
                meters.Add(Meter.Add(clock, Tenant, new Domain.NewMeter(asset.Id, kind, 0m, details.AcquiredOn ?? today, caller.Subject)));
            }
        }
    }

    private static string? CodeOf(ImportRow row) => AssetRules.Code(row["code"]) is { IsSuccess: true } code ? code.Value : null;

    private static string ColumnOf(Error error) =>
        ColumnOfError.TryGetValue(error.Code, out var column) ? column : error.Extensions.TryGetValue("field", out var field) ? (string)field : "code";

    /// <summary>Code → ID of the active sites the importer may put assets on (codes compared without case).</summary>
    private async Task<Dictionary<string, Guid>> ManagedSitesAsync(CancellationToken cancellationToken)
    {
        var manage = caller.Current.ScopeOf(AssetsPermissions.RegistryManage);
        return (await sites.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => !s.Archived && manage.CoversSite(s.Id))
            .ToDictionary(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The <c>meters</c> import (US-P1-ORG-03 AC1, "initial readings"): one row per meter of an existing asset, keyed by
/// (asset code, meter). When the asset has a working meter of that kind, the row is a reading of it (the meter never
/// goes back, as on screen; the same value is left as it is); otherwise it adds the meter with the row's value as its
/// first reading. Assets on sites the importer does not manage are errors on their rows.
/// </summary>
public sealed class MeterImport(IAssetStore store, IMeterStore meters, AssetOperations assets, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
    : IImportTarget
{
    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        [MeterRules.KindInvalid.Code] = "meter",
        [MeterRules.NotCounting.Code] = "meter",
        [MeterRules.ValueInvalid.Code] = "reading",
        ["assets.reading_decreased"] = "reading",
        [MeterRules.ReadInFuture.Code] = "readOn",
        ["assets.reading_before_last"] = "readOn",
        ["assets.installed_on_invalid"] = "readOn",
    };

    public string Kind => "meters";

    public string Permission => AssetsPermissions.RegistryManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("asset", "Asset code", "Code engin", Required: true, Example: "PEL-01"),
        new("meter", "Meter", "Compteur", Required: true, List: "meters", Example: "hours"),
        new("reading", "Reading", "Relevé", Required: true, ImportColumnType.Number, Example: "4250.5"),
        new("readOn", "Read on", "Date du relevé", Required: false, ImportColumnType.Date, Example: "2026-10-01"),
    ];

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["meters"] = [AssetRules.MeterKindCode(MeterKind.Hours), AssetRules.MeterKindCode(MeterKind.Km)],
        });

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        return await ImportSaving.SaveAsync(prepared.Validation, prepared.Create, store, cancellationToken).ConfigureAwait(false);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Assets need a tenant.");

    private async Task<(ImportValidation Validation, Action Create)> PrepareAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var context = await ContextAsync(rows, cancellationToken).ConfigureAwait(false);
        var planner = new ImportPlanner(rows, "asset", KeyOf);
        var creates = new List<NewMeter>();
        foreach (var row in rows)
        {
            var reader = new RowReader(row);
            var read = Read(reader, context);
            if (!planner.Accept(reader) || read is null)
            {
                continue;
            }

            var meter = context.Loaded.FirstOrDefault(m => m.AssetId == read.Asset.Id && m.Kind == read.Kind && m.Status == MeterStatus.Ok);
            var outcome = meter is null ? Added(read, context.Today, creates) : Recorded(meter, read, context);
            if (outcome.IsSuccess)
            {
                planner.Plan(row, $"{read.Asset.Code}/{AssetRules.MeterKindCode(read.Kind)}", outcome.Value);
            }
            else
            {
                planner.Refuse(row, ColumnOf(outcome.Error!), outcome.Error!);
            }
        }

        return (planner.Validation, () => Create(creates));
    }

    /// <summary>What every row is checked against: today, now, the sites the importer manages, the assets the file names and their meters.</summary>
    private sealed record MeterContext(DateOnly Today, DateTimeOffset Now, Func<Guid, bool> Manages, Dictionary<string, Asset> ByCode, IReadOnlyList<Meter> Loaded);

    /// <summary>A row read without issue: the asset, the meter kind, the reading and its day.</summary>
    private sealed record MeterRow(Asset Asset, MeterKind Kind, decimal Reading, DateOnly? ReadOn);

    private sealed record NewMeter(AssetId Asset, MeterKind Kind, decimal Initial, DateOnly On);

    private async Task<MeterContext> ContextAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var today = await assets.TodayAsync(cancellationToken).ConfigureAwait(false);
        var manage = caller.Current.ScopeOf(AssetsPermissions.RegistryManage);
        var codes = rows.Select(r => AssetRules.Code(r["asset"])).Where(c => c.IsSuccess).Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();
        var byCode = (await store.FindByCodesAsync(codes, cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.Code, StringComparer.Ordinal);
        var loaded = await meters.ForAssetsAsync([.. byCode.Values.Select(a => a.Id)], cancellationToken).ConfigureAwait(false);
        return new MeterContext(today, clock.GetUtcNow(), manage.CoversSite, byCode, loaded);
    }

    private MeterRow? Read(RowReader reader, MeterContext context)
    {
        reader.Required(Columns);
        var asset = AssetOf(reader, context);
        var kind = reader.Value("meter", text => MeterRules.Kind(text.Trim().ToLowerInvariant()));
        var reading = reader.Number("reading");
        var readOn = reader.Date("readOn");
        return asset is not null && kind is { } meterKind && reading is { } value ? new MeterRow(asset, meterKind, value, readOn) : null;
    }

    /// <summary>The asset the row names; one on a site the importer does not manage answers as unknown, as through the API.</summary>
    private static Asset? AssetOf(RowReader reader, MeterContext context)
    {
        if (reader["asset"] is not { } text)
        {
            return null;
        }

        var code = AssetRules.Code(text);
        var asset = code.IsSuccess ? context.ByCode.GetValueOrDefault(code.Value) : null;
        if (asset is null || !context.Manages(asset.SiteId))
        {
            reader.Add("asset", AssetOperations.NotFound);
            return null;
        }

        reader.AddIf(asset.Status == AssetStatus.Disposed, "asset", AssetRules.Disposed);
        return asset;
    }

    /// <summary>A meter the asset does not have yet, with the row's value as its first reading.</summary>
    private static Result<ImportAction> Added(MeterRow read, DateOnly today, List<NewMeter> creates)
    {
        var added = MeterOperations.Validate(new MeterInput(AssetRules.MeterKindCode(read.Kind), read.Reading, read.ReadOn), today);
        if (!added.IsSuccess)
        {
            return added.Error!;
        }

        creates.Add(new NewMeter(read.Asset.Id, added.Value.Kind, added.Value.Initial, added.Value.On));
        return ImportAction.Create;
    }

    /// <summary>A reading of a working meter: the same value is left as it is; a reading dated today is taken now, an earlier date at noon that day.</summary>
    private Result<ImportAction> Recorded(Meter meter, MeterRow read, MeterContext context)
    {
        if (read.Reading == meter.LastValue)
        {
            return ImportAction.Unchanged;
        }

        var readAt = read.ReadOn is not { } on || on == context.Today ? context.Now : new DateTimeOffset(on, new TimeOnly(12, 0), TimeSpan.Zero);
        var recorded = meter.Record(clock, read.Reading, readAt, caller.Subject);
        if (!recorded.IsSuccess)
        {
            return recorded.Error!;
        }

        meters.Stage(meter);
        return ImportAction.Update;
    }

    private void Create(List<NewMeter> creates)
    {
        foreach (var (asset, kind, initial, on) in creates)
        {
            meters.Add(Meter.Add(clock, Tenant, new Domain.NewMeter(asset, kind, initial, on, caller.Subject)));
        }
    }

    private static string? KeyOf(ImportRow row) =>
        AssetRules.Code(row["asset"]) is { IsSuccess: true } code && row["meter"] is { } meter ? $"{code.Value}/{meter.Trim().ToLowerInvariant()}" : null;

    private static string ColumnOf(Error error) => ColumnOfError.GetValueOrDefault(error.Code, "reading");
}

/// <summary>The end of an Assets import commit: nothing when an error remains, else the whole file in one save.</summary>
internal static class ImportSaving
{
    public static async Task<ImportCommit> SaveAsync(ImportValidation validation, Action create, IAssetStore store, CancellationToken cancellationToken)
    {
        if (validation.HasErrors)
        {
            return new ImportCommit(validation, 0, 0, 0);
        }

        create();
        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false) ? ImportCommits.Of(validation) : ImportCommits.DataChanged(validation);
    }
}
