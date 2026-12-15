using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What is off about a breakdown that is kept anyway (ADR-0031 §3: a signed field fact is never refused for a business reason).</summary>
public static class BreakdownFlags
{
    /// <summary>The machine is registered on another site than the tablet's.</summary>
    public const string NotOnSite = "not_on_site";

    /// <summary>The signer may not sign on the tablet's site (deactivated, moved, not a field user).</summary>
    public const string SignerNotAllowed = "signer_not_allowed";
}

/// <summary>Persistence port of work orders made from the tablet, joined to the upload's transaction.</summary>
public interface IBreakdownStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The next number of the year, taken under a lock held to the end of the upload, so two uploads never take the same.</summary>
    Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken);

    Task AddAsync(WorkOrder order, CancellationToken cancellationToken);
}

/// <summary>The envelope Trust keeps for a breakdown, and whether the company's plan has maintenance at all.</summary>
public sealed class BreakdownEvidence(IEnvelopeRecorder envelopes, IEntitlementResolver entitlements, ITenantContext tenant)
{
    public TenantId Company => tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");

    /// <summary>Whether the company's plan has maintenance (US-P4-MNT-08 is a feature of it).</summary>
    public async Task<bool> PlanHasMaintenanceAsync(CancellationToken cancellationToken) =>
        (await entitlements.ResolveAsync(Company, cancellationToken).ConfigureAwait(false)).Features.Contains(Features.Maintenance);

    /// <summary>The envelope with the device's signature; a final rejection when Trust refuses it.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, SignedPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        var submission = new EnvelopeSubmission(Company.Value, command.DeviceId, command.CommandId, payload.Envelope, payload.DeviceSignature, command.ReceivedAt);
        var outcome = await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }
}

/// <summary>Who signed a breakdown: whether they may sign on the site, and the name the work order carries as who asked for it.</summary>
public sealed class BreakdownSigners(IFieldSigners signers, IUserNames names, TimeProvider clock)
{
    public async Task<bool> RefusedAsync(Guid signer, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(signer, siteId, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>The signer as the one who asked: their name, else their ID.</summary>
    public async Task<Doer> AsDoerAsync(Guid signer, CancellationToken cancellationToken)
    {
        var found = await names.ByIdAsync([signer], cancellationToken).ConfigureAwait(false);
        return new Doer(clock, found.GetValueOrDefault(signer) ?? signer.ToString("D"));
    }
}

/// <summary>
/// <c>maintenance.breakdown.report.v1</c> (US-P4-MNT-08 AC3): an operator's signed breakdown, with a photo and a "machine
/// stopped" flag. It becomes a corrective work order in <em>Requested</em> (a planner approves it) in the upload's
/// transaction, with its envelope stored by Trust. The downtime itself is P4.8's.
/// </summary>
public sealed class ReportBreakdown(IBreakdownStore store, BreakdownEvidence evidence, BreakdownSigners signers, IAssetDirectory assets) : ISyncCommandHandler
{
    public const string Name = "maintenance.breakdown.report.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("maintenance.breakdown_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("maintenance.envelope_mismatch", Retryable: false);

    /// <summary>No machine of the company has this ID: the report names nothing it can be kept against.</summary>
    public static readonly HandlerOutcome.Rejected AssetUnknown = new("maintenance.asset_unknown", Retryable: false);

    /// <summary>The company's plan has no maintenance: nothing is made (the tablet keeps the report as refused).</summary>
    public static readonly HandlerOutcome.Rejected NotInPlan = new("maintenance.not_in_plan", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!command.Payload.TryGetProperty("record", out var json) || BreakdownRecord.Read(json) is not { } record)
        {
            return Invalid;
        }

        var (signed, problem) = SignedPayloads.Read(command.Payload, new SignedRecordKey(BreakdownRecord.Type, record.BreakdownId, 1));
        if (signed is null)
        {
            return problem == SignedPayloadProblem.EnvelopeMismatch ? EnvelopeMismatch : Invalid;
        }

        if (!await evidence.PlanHasMaintenanceAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotInPlan;
        }

        await store.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await store.FindAsync(record.BreakdownId, cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return new HandlerOutcome.Accepted(stored.Id.Value);
        }

        if (await assets.FindAsync(record.AssetId, cancellationToken).ConfigureAwait(false) is not { } asset)
        {
            return AssetUnknown;
        }

        return await StoredAsync(new ReportedBreakdown(record, signed, asset), command, transaction, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HandlerOutcome> StoredAsync(ReportedBreakdown reported, VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        if (await evidence.RecordAsync(command, transaction, reported.Signed, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var signer = Guid.Parse(reported.Signed.Envelope.GetProperty("signer").GetProperty("userId").GetString()!);
        var by = await signers.AsDoerAsync(signer, cancellationToken).ConfigureAwait(false);
        var year = reported.Record.ReportedAt.UtcDateTime.Year;
        var sequence = await store.NextSequenceAsync(year, cancellationToken).ConfigureAwait(false);
        var made = WorkOrder.Request(by, new NewWorkOrder { Id = reported.Record.BreakdownId, Tenant = evidence.Company, Year = year, Sequence = sequence, Request = reported.Request(command) });
        if (!made.IsSuccess)
        {
            return Invalid;
        }

        await store.AddAsync(made.Value, cancellationToken).ConfigureAwait(false);
        var flags = await FlagsAsync(reported, command, signer, cancellationToken).ConfigureAwait(false);
        return flags.Count == 0 ? new HandlerOutcome.Accepted(made.Value.Id.Value) : new HandlerOutcome.Conflict(made.Value.Id.Value, flags);
    }

    private async Task<IReadOnlyList<string>> FlagsAsync(ReportedBreakdown reported, VerifiedCommand command, Guid signer, CancellationToken cancellationToken)
    {
        var flags = new List<string>();
        if (reported.SiteOf(command) != command.SiteId)
        {
            flags.Add(BreakdownFlags.NotOnSite);
        }

        if (await signers.RefusedAsync(signer, command.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(BreakdownFlags.SignerNotAllowed);
        }

        return flags;
    }

    /// <summary>A breakdown record with its envelope and the machine it is about.</summary>
    private sealed record ReportedBreakdown(BreakdownRecord Record, SignedPayload Signed, AssetSummary Asset)
    {
        /// <summary>The machine's site when it was seen; its place now when it had none yet, and the tablet's when it never had one.</summary>
        public Guid SiteOf(VerifiedCommand command) => Asset.SiteAt(Record.ReportedAt) ?? Asset.SiteAt(command.ReceivedAt) ?? command.SiteId;

        public WorkRequest Request(VerifiedCommand command) => new()
        {
            AssetId = Asset.AssetId,
            AssetCode = Asset.Code,
            SiteId = SiteOf(command),
            Type = WorkOrderType.Corrective,
            Priority = Record.MachineStopped ? WorkOrderPriority.High : WorkOrderPriority.Normal,
            Description = Record.Description.Trim(),
            DowntimeRequired = Record.MachineStopped,
            Tasks = [],
            MachineStopped = Record.MachineStopped,
            Photos = [Record.Photo],
        };
    }
}
