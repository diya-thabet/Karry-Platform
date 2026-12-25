using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.FieldOps.Application;

/// <summary>Persistence port of checklist submissions and the holds they open, in the upload's transaction (ADR-0035 §3, §4).</summary>
public interface IChecklistSubmissionStore
{
    /// <summary>Joins the upload's transaction; called before the first query.</summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<ChecklistTemplate?> TemplateAsync(ChecklistTemplateId id, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid rootId, CancellationToken cancellationToken);

    void Add(ChecklistSubmission submission, SafetyHold? hold);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>A checklist record as signed (ADR-0035 §3); the operator is the envelope's signer, never a record field.</summary>
public sealed record ChecklistRecord(Guid RootId, Guid TemplateId, int TemplateVersion, Guid AssetId, DateTimeOffset SubmittedAt, IReadOnlyList<ChecklistAnswer> Answers);

/// <summary>
/// <c>fieldops.checklist.submit.v1</c> (US-P2-FO-02, ADR-0035 §3, §4): an operator's signed pre-start checklist. Stored
/// once, with its envelope, in the upload's transaction; a critical Not OK opens a hold on the machine in the same
/// transaction (ledgered <c>fieldops.asset_marked_unsafe.v1</c>) and comes back flagged <c>ASSET_UNSAFE</c>.
/// </summary>
public sealed class SubmitChecklist(
    IChecklistSubmissionStore store, IEnvelopeRecorder envelopes, IAssetDirectory assets, ITenantContext tenant, TimeProvider clock, IShiftEntryStore entries,
    IIntegrityFlags integrity)
    : ISyncCommandHandler
{
    public const string Name = "fieldops.checklist.submit.v1";

    /// <summary>The record's shape is wrong, or its answers do not fit the template version it names.</summary>
    public static readonly HandlerOutcome.Rejected Invalid = new("fieldops.checklist_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected Exists = new("fieldops.checklist_exists", Retryable: false);

    public static readonly HandlerOutcome.Rejected AssetUnknown = new("fieldops.asset_unknown", Retryable: false);

    private static readonly HashSet<string> Required = ["rootId", "version", "templateId", "templateVersion", "assetId", "submittedAt", "answers"];

    private static readonly HashSet<string> AnswerRequired = ["item", "answer"];

    private static readonly HashSet<string> AnswerOptional = ["photo"];

    private static readonly HashSet<string> NoOptional = [];

    public string Type => Name;

    /// <summary>The checklist record when it has exactly the shape of ADR-0035 §3, else null (a final <c>fieldops.checklist_invalid</c>).</summary>
    public static ChecklistRecord? ReadRecord(JsonElement record)
    {
        if (!RecordFields.HasOnly(record, Required, NoOptional)
            || !RecordFields.Uuid(record, "rootId", out var rootId) || !RecordFields.WholeNumber(record, "version", 1, 1, out _)
            || !RecordFields.Uuid(record, "templateId", out var templateId) || !RecordFields.WholeNumber(record, "templateVersion", 1, int.MaxValue, out var templateVersion)
            || !RecordFields.Uuid(record, "assetId", out var assetId) || !RecordFields.Instant(record, "submittedAt", out var submittedAt)
            || record.GetProperty("answers") is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() is 0 or > ChecklistRules.MaxItems)
        {
            return null;
        }

        var answers = new List<ChecklistAnswer>();
        foreach (var answer in list.EnumerateArray())
        {
            if (!RecordFields.HasOnly(answer, AnswerRequired, AnswerOptional)
                || answer.GetProperty("item") is not { ValueKind: JsonValueKind.String } item || answer.GetProperty("answer") is not { ValueKind: JsonValueKind.String } value)
            {
                return null;
            }

            string? photo = null;
            if (answer.TryGetProperty("photo", out _))
            {
                if (!RecordFields.ContentHash(answer, "photo", out var hash))
                {
                    return null;
                }

                photo = hash;
            }

            answers.Add(new ChecklistAnswer(item.GetString()!, value.GetString()!, photo));
        }

        return new ChecklistRecord(rootId, templateId, templateVersion, assetId, submittedAt, answers);
    }

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        var (accepted, problem) = await AcceptAsync(command, transaction, cancellationToken).ConfigureAwait(false);
        if (accepted is null)
        {
            return problem!;
        }

        var submission = Submission(accepted);
        var unsafeMachine = submission.CriticalItems.Count > 0;
        store.Add(submission, unsafeMachine ? SafetyHold.Open(clock, submission) : null);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        await SyncStartsAsync(submission, transaction, cancellationToken).ConfigureAwait(false);
        return unsafeMachine ? new HandlerOutcome.Conflict(submission.RootId, [ShiftEntryFlags.AssetUnsafe]) : new HandlerOutcome.Accepted(submission.RootId);
    }

    /// <summary>A checklist that may be stored: the signed call, its record, the version it answers and the critical items answered Not OK.</summary>
    private sealed record Accepted(SignedCall Call, ChecklistRecord Record, Answered Answered);

    private sealed record Answered(ChecklistTemplate Template, IReadOnlyList<string> Critical);

    /// <summary>Checks the command in a fixed order, the first problem being the answer; the envelope is recorded last, once nothing else refuses.</summary>
    private async Task<(Accepted? Accepted, HandlerOutcome.Rejected? Problem)> AcceptAsync(
        VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        if (!command.Payload.TryGetProperty("record", out var json) || ReadRecord(json) is not { } record)
        {
            return (null, Invalid);
        }

        var (signed, problem) = SignedPayloads.Read(command.Payload, new RecordKey(ChecklistRules.RecordType, record.RootId, 1), Invalid);
        if (signed is null)
        {
            return (null, problem);
        }

        if (await assets.FindAsync(record.AssetId, cancellationToken).ConfigureAwait(false) is not { } asset)
        {
            return (null, AssetUnknown);
        }

        await store.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await AnsweredAsync(record, asset.Type, cancellationToken).ConfigureAwait(false) is not { } answered)
        {
            return (null, Invalid);
        }

        if (await store.ExistsAsync(record.RootId, cancellationToken).ConfigureAwait(false))
        {
            return (null, Exists);
        }

        var call = new SignedCall(signed, command, transaction);
        var refused = await call.RecordEnvelopeAsync(envelopes, tenant, cancellationToken).ConfigureAwait(false);
        return refused is null ? (new Accepted(call, record, answered), null) : (null, refused);
    }

    /// <summary>The version the record names, when it is a checklist of the machine's type and the answers fit it; else null.</summary>
    private async Task<Answered?> AnsweredAsync(ChecklistRecord record, string assetType, CancellationToken cancellationToken)
    {
        var template = await store.TemplateAsync(new ChecklistTemplateId(record.TemplateId), cancellationToken).ConfigureAwait(false);
        if (template is null || (template.Version, template.AssetType) != (record.TemplateVersion, assetType))
        {
            return null;
        }

        return ChecklistRules.CriticalNotOk(template, record.Answers) is { } critical ? new Answered(template, critical) : null;
    }

    private ChecklistSubmission Submission(Accepted accepted)
    {
        var ((signed, command, _), record, (template, critical)) = accepted;
        return new ChecklistSubmission
        {
            TenantId = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."),
            RootId = record.RootId,
            TemplateId = template.Id,
            AssetType = template.AssetType,
            TemplateVersion = template.Version,
            AssetId = record.AssetId,
            SiteId = command.SiteId,
            OperatorId = signed.Signer,
            SubmittedAt = record.SubmittedAt,
            Answers = record.Answers,
            CriticalItems = critical,
            EnvelopeId = signed.EnvelopeId,
            CommandId = command.CommandId,
            DeviceId = command.DeviceId,
            ReceivedAt = command.ReceivedAt,
        };
    }

    /// <summary>A checklist that arrives after the start it was signed for closes that start's RULE-FO-10 flag (R-14).</summary>
    private async Task SyncStartsAsync(ChecklistSubmission submission, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        await entries.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        var until = submission.SubmittedAt.AddMinutes(ChecklistRules.ValidMinutes);
        foreach (var start in await entries.StartsAsync(submission.AssetId, submission.OperatorId, submission.SubmittedAt, until, cancellationToken).ConfigureAwait(false))
        {
            await IntegrityFindings.SyncChecklistAsync(new FindingsTarget(entries, integrity, transaction), start, submission.AssetType, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The holds of the current company (RLS) and their releases.</summary>
public interface ISafetyHoldStore
{
    Task<SafetyHold?> FindAsync(SafetyHoldId id, CancellationToken cancellationToken);

    Task<bool> ReleasedAsync(SafetyHoldId id, CancellationToken cancellationToken);

    /// <summary>Saves the release; false when the hold was released meanwhile.</summary>
    Task<bool> TryAddAsync(SafetyHoldRelease release, CancellationToken cancellationToken);

    /// <summary>Holds matching the query with their release, if any, newest first.</summary>
    Task<IReadOnlyList<(SafetyHold Hold, SafetyHoldRelease? Release)>> SearchAsync(HoldQuery query, CancellationToken cancellationToken);
}

/// <summary>A checked search of holds; <c>Sites</c> null means every site of the company, <c>Released</c> null both states.</summary>
public sealed record HoldQuery(IReadOnlySet<Guid>? Sites, Guid? SiteId, bool? Released, int Take);

/// <summary>A hold as the portal lists it: the machine's code with it.</summary>
public sealed record HoldView(SafetyHold Hold, SafetyHoldRelease? Release, string? AssetCode);

/// <summary>A release as the portal sends it: why the machine may run again.</summary>
public sealed record ReleaseHold(string? Reason);

/// <summary>
/// Releasing a hold (ADR-0035 §5, US-P2-FO-02 AC3): a manager with <c>fieldops.holds.release</c> on the hold's site
/// decides, with a reason of 10 to 500 characters; the decision and its author are ledgered with the release.
/// </summary>
public sealed class SafetyHolds(ISafetyHoldStore store, IAssetDirectory assets, ICallerAccess caller, TimeProvider clock)
{
    public const int MaxListed = 200;

    public static readonly Error StatusInvalid = Error.Validation("fieldops.hold_status_invalid", "The status is open, released or all.");

    /// <summary>The states a list may ask for, and whether their holds are released (null: both).</summary>
    private static readonly Dictionary<string, bool?> States = new(StringComparer.Ordinal) { ["open"] = false, ["released"] = true, ["all"] = null };

    /// <summary>
    /// The holds of the caller's sites (those where they read shift entries), open ones by default, newest first, with the
    /// machine's code (P2.6 slice 6: the portal's list of held machines).
    /// </summary>
    public async Task<Result<IReadOnlyList<HoldView>>> ListAsync(Guid? siteId, string? status, CancellationToken cancellationToken)
    {
        if (!States.TryGetValue(status ?? "open", out var released))
        {
            return StatusInvalid;
        }

        var scope = caller.Current.ScopeOf(FieldOpsPermissions.EntriesRead);
        var found = await store.SearchAsync(new HoldQuery(scope.TenantWide ? null : scope.Sites, siteId, released, MaxListed), cancellationToken).ConfigureAwait(false);
        var views = new List<HoldView>();
        foreach (var (hold, release) in found)
        {
            views.Add(new HoldView(hold, release, (await assets.FindAsync(hold.AssetId, cancellationToken).ConfigureAwait(false))?.Code));
        }

        return views;
    }

    public static readonly Error NotFound = Error.NotFound("fieldops.hold_not_found", "No such hold on your sites.");

    public static readonly Error AlreadyReleased = Error.Conflict("fieldops.hold_released", "This hold is already released.");

    public static readonly Error ReasonInvalid = Error.Validation("fieldops.release_reason_invalid",
        $"Say why the machine may run again, in {SafetyHoldRelease.ReasonMinLength} to {SafetyHoldRelease.ReasonMaxLength} characters.");

    public async Task<Result<SafetyHoldRelease>> ReleaseAsync(Guid holdId, ReleaseHold command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // The hold first: outside the caller's sites (or company) it does not exist, whatever the body says.
        var id = new SafetyHoldId(holdId);
        var hold = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (hold is null || !caller.Current.ScopeOf(FieldOpsPermissions.HoldsRelease).CoversSite(hold.SiteId))
        {
            return NotFound;
        }

        var reason = command.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < SafetyHoldRelease.ReasonMinLength or > SafetyHoldRelease.ReasonMaxLength)
        {
            return ReasonInvalid;
        }

        if (await store.ReleasedAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return AlreadyReleased;
        }

        var release = SafetyHoldRelease.Release(clock, hold, reason, caller.Subject);
        return await store.TryAddAsync(release, cancellationToken).ConfigureAwait(false) ? release : AlreadyReleased;
    }
}
