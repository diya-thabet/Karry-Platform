using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>What a mechanic did on the tablet since the last sync: the checklist lines done, the labour, the parts, and whether the work is complete.</summary>
public sealed record FieldWork
{
    public required IReadOnlyList<int> DoneTasks { get; init; }

    /// <summary>When the work told of began, and when it was signed: by the tablet's clock, which may be off.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset SignedAt { get; init; }

    public required IReadOnlyList<LabourLine> Labour { get; init; }

    public required IReadOnlyList<PartLine> Parts { get; init; }

    /// <summary>The mechanic signs the work as complete (US-P4-MNT-09 AC3).</summary>
    public bool Complete { get; init; }
}

/// <summary>The flags a field report can come back with (ADR-0031 §3: a signed fact is kept, never refused for a business reason).</summary>
public static class FieldReportFlags
{
    /// <summary>The work order is not scheduled or in progress any more (completed, verified, cancelled…): the report is kept, not applied.</summary>
    public const string WorkOrderNotOpen = "work_order_not_open";

    /// <summary>The report's labour, parts or lines did not fit the work order: kept, not applied.</summary>
    public const string ReportInvalid = "report_invalid";

    /// <summary>The mechanic signed the work as complete while checklist lines were still open: kept, the work order stays in progress.</summary>
    public const string TasksOpen = "tasks_open";

    /// <summary>The signer is not one of the people the work is planned for.</summary>
    public const string NotPlanned = "not_planned";

    /// <summary>The work order is on another site than the tablet's.</summary>
    public const string NotOnSite = "not_on_site";

    /// <summary>The signer may no longer sign on the tablet's site.</summary>
    public const string SignerNotAllowed = "signer_not_allowed";
}

/// <summary>
/// A report a mechanic signed on the tablet, kept as it arrived (US-P4-MNT-09): immutable, with the envelope Trust holds
/// and the flags it came back with. Tenant-owned (RLS). Its ID is the record's, so sending it again finds it.
/// </summary>
public sealed class FieldReport : ITenantOwned
{
    public FieldReport(TenantId tenantId, Guid id, Guid workOrderId)
    {
        Id = id;
        TenantId = tenantId;
        WorkOrderId = workOrderId;
    }

    // EF Core
    private FieldReport()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid SiteId { get; init; }

    public Guid SignerId { get; init; }

    public Guid DeviceId { get; init; }

    public Guid EnvelopeId { get; init; }

    public Guid CommandId { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    /// <summary>The signed record as the tablet sent it (JSON).</summary>
    public string Record { get; init; } = "{}";

    /// <summary>Whether it changed the work order.</summary>
    public bool Applied { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];
}
