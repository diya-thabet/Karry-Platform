using Karry.BuildingBlocks.Sync;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Persistence port of the mechanics' reports, joined to the upload's transaction.</summary>
public interface IFieldWorkStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    /// <summary>The work order, tracked: the report changes it.</summary>
    Task<WorkOrder?> FindOrderAsync(Guid workOrderId, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid reportId, CancellationToken cancellationToken);

    Task AddAsync(FieldReport report, CancellationToken cancellationToken);
}

/// <summary>
/// <c>maintenance.field_report.v1</c> (US-P4-MNT-09): a mechanic's signed report of the work since the last one. It is a
/// fact: kept whatever became of the work order, with the flags that say what is off (ADR-0031 §3), and added to the work
/// order while it is scheduled or in progress; a signed completion completes it. The planner verifies on the portal.
/// </summary>
public sealed class ReportFieldWork(IFieldWorkStore store, FieldEvidence evidence, FieldSigners signers) : ISyncCommandHandler
{
    public const string Name = "maintenance.field_report.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("maintenance.field_report_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("maintenance.envelope_mismatch", Retryable: false);

    public static readonly HandlerOutcome.Rejected NotInPlan = new("maintenance.not_in_plan", Retryable: false);

    /// <summary>No work order of the company has this ID.</summary>
    public static readonly HandlerOutcome.Rejected WorkOrderUnknown = new("maintenance.workorder_not_found", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!command.Payload.TryGetProperty("record", out var json) || FieldReportRecord.Read(json) is not { } record)
        {
            return Invalid;
        }

        var (signed, problem) = SignedPayloads.Read(command.Payload, new SignedRecordKey(FieldReportRecord.Type, record.ReportId, 1));
        if (signed is null)
        {
            return problem == SignedPayloadProblem.EnvelopeMismatch ? EnvelopeMismatch : Invalid;
        }

        if (!await evidence.PlanHasMaintenanceAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotInPlan;
        }

        await store.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await store.ExistsAsync(record.ReportId, cancellationToken).ConfigureAwait(false))
        {
            return new HandlerOutcome.Accepted(record.ReportId);
        }

        var order = await store.FindOrderAsync(record.WorkOrderId, cancellationToken).ConfigureAwait(false);
        if (order is null)
        {
            return WorkOrderUnknown;
        }

        return await StoredAsync(new Received(record, signed, order), command, transaction, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HandlerOutcome> StoredAsync(Received received, VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        if (await evidence.RecordAsync(command, transaction, received.Signed, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var signer = Guid.Parse(received.Signed.Envelope.GetProperty("signer").GetProperty("userId").GetString()!);
        var by = await signers.AsDoerAsync(signer, cancellationToken).ConfigureAwait(false);
        var flags = new List<string>(await FlagsAsync(received.Order, command, signer, cancellationToken).ConfigureAwait(false));
        var applied = received.Order.Receive(by, received.Record.Work(by.Actor!));
        flags.AddRange(applied);
        var report = new FieldReport(evidence.Company, received.Record.ReportId, received.Order.Id.Value)
        {
            SiteId = command.SiteId,
            SignerId = signer,
            DeviceId = command.DeviceId,
            EnvelopeId = EnvelopeIdOf(received.Signed),
            CommandId = command.CommandId,
            ReceivedAt = command.ReceivedAt,
            Record = received.Signed.Record.GetRawText(),
            Applied = !applied.Contains(FieldReportFlags.WorkOrderNotOpen) && !applied.Contains(FieldReportFlags.ReportInvalid),
            Flags = flags,
        };
        await store.AddAsync(report, cancellationToken).ConfigureAwait(false);
        return flags.Count == 0 ? new HandlerOutcome.Accepted(report.Id) : new HandlerOutcome.Conflict(report.Id, flags);
    }

    private async Task<IReadOnlyList<string>> FlagsAsync(WorkOrder order, VerifiedCommand command, Guid signer, CancellationToken cancellationToken)
    {
        var flags = new List<string>();
        if (order.SiteId != command.SiteId)
        {
            flags.Add(FieldReportFlags.NotOnSite);
        }

        if (await signers.RefusedAsync(signer, command.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(FieldReportFlags.SignerNotAllowed);
        }

        if (order.Plan is { } plan && !await signers.PlannedForAsync(plan.Mechanics, signer, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(FieldReportFlags.NotPlanned);
        }

        return flags;
    }

    private static Guid EnvelopeIdOf(SignedPayload signed) =>
        signed.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

    /// <summary>A report with its envelope and the work order it is about.</summary>
    private sealed record Received(FieldReportRecord Record, SignedPayload Signed, WorkOrder Order);
}
