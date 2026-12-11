using System.Security.Cryptography;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Tenancy.Application;

/// <summary>The company's exports. <see cref="SaveAsync"/> keeps the changes and their ledger entries together.</summary>
public interface ITenantExportStore
{
    void Add(TenantExport export);

    Task<TenantExport?> FindAsync(TenantExportId id, CancellationToken cancellationToken);

    /// <summary>The latest exports, newest first.</summary>
    Task<IReadOnlyList<TenantExport>> RecentAsync(int take, CancellationToken cancellationToken);

    /// <summary>Exports whose file is past its time and still stored.</summary>
    Task<IReadOnlyList<TenantExport>> ExpiredAsync(DateTimeOffset now, int take, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>Reads the company's rows of each table, all as they were at one moment.</summary>
public interface ITenantDataReader
{
    Task<IReadOnlyList<ExportCsv>> ReadAsync(TenantId tenant, IReadOnlyList<ExportedTable> tables, CancellationToken cancellationToken);
}

public static class ExportErrors
{
    public static readonly Error InProgress = Error.Conflict("tenancy.export_in_progress", "An export is already being prepared.");
    public static readonly Error NotFound = Error.NotFound("tenancy.export_not_found", "No such export, or it has expired.");
    public static readonly Error Unavailable = Error.BusinessRule("tenancy.export_unavailable", "File storage is not configured on this server.");
}

public static class ExportFiles
{
    public static string Key(TenantExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return ObjectKeys.ForTenant(export.TenantId.Value, "tenancy", $"exports/{export.Id.Value:N}.zip");
    }
}

/// <summary>What a person does with exports: ask for one, see them, download one (each download is in the ledger).</summary>
public sealed class TenantExports(
    ITenantExportStore store, IObjectStore files, ICallerAccess caller, AuthorizationCatalog catalog, ITenantContext tenant, TimeProvider clock)
{
    private const int Shown = 20;

    /// <summary>A request older than this that never finished no longer stops a new one.</summary>
    private static readonly TimeSpan Stuck = TimeSpan.FromHours(1);

    public async Task<Result<TenantExport>> RequestAsync(CancellationToken cancellationToken)
    {
        if (!files.Available)
        {
            return ExportErrors.Unavailable;
        }

        var recent = await store.RecentAsync(1, cancellationToken).ConfigureAwait(false);
        if (recent is [{ ReadyAt: null } last] && clock.GetUtcNow() - last.RequestedAt < Stuck)
        {
            return ExportErrors.InProgress;
        }

        var hidden = catalog.SensitiveFields.Select(f => f.Code).Where(code => caller.Current.FieldAccessFor(code, siteId: null) < FieldAccess.Read).ToList();
        var current = tenant.Current ?? throw new InvalidOperationException("An export is of a company.");
        var export = TenantExport.Request(clock, current, caller.Subject, hidden);
        store.Add(export);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return export;
    }

    public Task<IReadOnlyList<TenantExport>> RecentAsync(CancellationToken cancellationToken) => store.RecentAsync(Shown, cancellationToken);

    public async Task<Result<byte[]>> DownloadAsync(Guid exportId, CancellationToken cancellationToken)
    {
        var export = await store.FindAsync(new TenantExportId(exportId), cancellationToken).ConfigureAwait(false);
        if (export is null || !export.IsDownloadable(clock.GetUtcNow()))
        {
            return ExportErrors.NotFound;
        }

        var file = await files.GetAsync(ExportFiles.Key(export), cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return ExportErrors.NotFound;
        }

        export.Downloaded(clock, caller.Subject);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return file.Content;
    }
}

/// <summary>
/// The worker's side, run by the module's outbox in the company's context: reads its data, zips it and stores the file.
/// A failure is retried by the outbox; a repeated delivery of a finished export does nothing.
/// </summary>
public sealed class TenantExportRunner(ITenantExportStore store, ITenantDataReader data, IObjectStore files, TimeProvider clock)
    : IDomainEventSubscriber<TenantExportRequested>
{
    public async Task HandleAsync(TenantExportRequested domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        var export = await store.FindAsync(new TenantExportId(domainEvent.ExportId), cancellationToken).ConfigureAwait(false);
        if (export is not { ReadyAt: null })
        {
            return;
        }

        var tables = await data.ReadAsync(export.TenantId, ExportManifest.For(export.HiddenFields), cancellationToken).ConfigureAwait(false);
        var zip = ExportArchive.Zip(tables);
        await files.PutAsync(ExportFiles.Key(export), zip, ExportArchive.ContentType, cancellationToken).ConfigureAwait(false);
        export.Ready(clock, zip.Length, Convert.ToHexStringLower(SHA256.HashData(zip)));
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}
