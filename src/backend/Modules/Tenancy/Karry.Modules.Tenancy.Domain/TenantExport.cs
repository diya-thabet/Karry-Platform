using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Tenancy.Domain;

public readonly record struct TenantExportId(Guid Value) : IEntityId<TenantExportId>
{
    public static TenantExportId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("tenancy.export_requested.v1")]
[AuditSubject("tenant_export", nameof(ExportId))]
public sealed record TenantExportRequested(Guid ExportId, string? Actor) : DomainEvent;

[EventType("tenancy.export_ready.v1")]
[AuditSubject("tenant_export", nameof(ExportId))]
public sealed record TenantExportReady(Guid ExportId, long Size, string Sha256) : DomainEvent;

[EventType("tenancy.export_downloaded.v1")]
[AuditSubject("tenant_export", nameof(ExportId))]
public sealed record TenantExportDownloaded(Guid ExportId, string? Actor) : DomainEvent;

[EventType("tenancy.export_deleted.v1")]
[AuditSubject("tenant_export", nameof(ExportId))]
public sealed record TenantExportDeleted(Guid ExportId, string Sha256) : DomainEvent;

/// <summary>
/// One full export of a company's data (US-P3-OPS-04, ADR-0050): asked by a person, built by a worker, downloadable
/// for seven days, then deleted. Each step, every download included, is in the company's ledger.
/// </summary>
public sealed class TenantExport : AggregateRoot<TenantExportId>, ITenantOwned
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private TenantExport(TenantExportId id, TenantId tenantId, string? requestedBy)
        : base(id)
    {
        TenantId = tenantId;
        RequestedBy = requestedBy;
    }

    public TenantId TenantId { get; private set; }

    public string? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>The sensitive fields the requester could not read when asking: left out of the files.</summary>
    public string[] HiddenFields { get; private set; } = [];

    public DateTimeOffset? ReadyAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public long? Size { get; private set; }

    public string? Sha256 { get; private set; }

    public DateTimeOffset? FileDeletedAt { get; private set; }

    public bool IsDownloadable(DateTimeOffset now) => FileDeletedAt is null && ExpiresAt > now;

    public static TenantExport Request(TimeProvider clock, TenantId tenant, string? actor, IReadOnlyCollection<string> hiddenFields)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(hiddenFields);
        var export = new TenantExport(new TenantExportId(Guid.CreateVersion7()), tenant, actor)
        {
            RequestedAt = clock.GetUtcNow(),
            HiddenFields = [.. hiddenFields],
        };
        export.Raise(new TenantExportRequested(export.Id.Value, actor) { OccurredAt = export.RequestedAt });
        return export;
    }

    /// <summary>The file is stored; a second delivery of the request changes nothing.</summary>
    public void Ready(TimeProvider clock, long size, string sha256)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (ReadyAt is not null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        (ReadyAt, ExpiresAt, Size, Sha256) = (now, now + Lifetime, size, sha256);
        Raise(new TenantExportReady(Id.Value, size, sha256) { OccurredAt = now });
    }

    public void Downloaded(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Raise(new TenantExportDownloaded(Id.Value, actor) { OccurredAt = clock.GetUtcNow() });
    }

    public void FileDeleted(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        FileDeletedAt = clock.GetUtcNow();
        Raise(new TenantExportDeleted(Id.Value, Sha256 ?? string.Empty) { OccurredAt = FileDeletedAt.Value });
    }
}
