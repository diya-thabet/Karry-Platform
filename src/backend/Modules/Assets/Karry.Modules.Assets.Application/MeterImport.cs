using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Assets.Application;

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
        new("asset", "Asset code", "Code engin") { Required = true, Example = "PEL-01" },
        new("meter", "Meter", "Compteur") { Required = true, List = "meters", Example = "hours" },
        new("reading", "Reading", "Relevé") { Required = true, Type = ImportColumnType.Number, Example = "4250.5" },
        new("readOn", "Read on", "Date du relevé") { Type = ImportColumnType.Date, Example = "2026-10-01" },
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

            var outcome = context.WorkingMeter(read) is { } meter ? Recorded(meter, read, context) : Added(read, context.At.Today, creates);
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

    /// <summary>When the file is read: the company's day, and the instant.</summary>
    private sealed record ImportMoment(DateOnly Today, DateTimeOffset Now);

    /// <summary>What every row is checked against: today, now, the sites the importer manages, the assets the file names and their meters.</summary>
    private sealed record MeterContext(ImportMoment At, Func<Guid, bool> Manages, Dictionary<string, Asset> ByCode, IReadOnlyList<Meter> Loaded)
    {
        /// <summary>The asset's meter of the row's kind that counts; null when it has none.</summary>
        public Meter? WorkingMeter(MeterRow read) =>
            Loaded.Where(m => m.AssetId == read.Asset.Id && m.Kind == read.Kind).FirstOrDefault(m => m.Status == MeterStatus.Ok);
    }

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
        return new MeterContext(new ImportMoment(today, clock.GetUtcNow()), manage.CoversSite, byCode, loaded);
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

        var readAt = read.ReadOn is not { } on || on == context.At.Today ? context.At.Now : new DateTimeOffset(on, new TimeOnly(12, 0), TimeSpan.Zero);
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
