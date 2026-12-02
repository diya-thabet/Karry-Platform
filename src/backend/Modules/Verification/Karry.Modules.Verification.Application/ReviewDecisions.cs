using System.Data.Common;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.Modules.Verification.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Verification.Application;

/// <summary>The current company's review items for a decision (RLS), and the decisions themselves.</summary>
public interface IReviewItemStore
{
    Task<ReviewItem?> FindAsync(ReviewItemId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<ReviewItem>> FindManyAsync(IReadOnlyCollection<ReviewItemId> ids, CancellationToken cancellationToken);

    void Add(ReviewAction action);

    void Add(ReviewBatch batch);

    void Add(ReviewItem item);

    /// <summary>Starts the transaction a correction shares with the record's module; <see cref="CommitAsync"/> ends it.</summary>
    Task<(DbConnection Connection, DbTransaction Transaction)> BeginAsync(CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>Items waiting for a decision whose due time has passed by <paramref name="now"/> and not yet escalated, oldest first.</summary>
    Task<IReadOnlyList<ReviewItem>> OverdueAsync(DateTimeOffset now, int take, CancellationToken cancellationToken);

    /// <summary>False when someone else decided on the item first (its version moved): nothing is saved.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>One entry of a bulk approval: the item and the version the reviewer saw (its <c>If-Match</c>).</summary>
public sealed record BulkItem(Guid Id, uint? Version);

/// <summary>A correction (US-P2-VER-04 AC1): the fields with their new values as the records write them, and why.</summary>
public sealed record CorrectEntry(IReadOnlyDictionary<string, string>? Fields, string? Reason);

/// <summary>What a reviewer sends to reject an entry (US-P2-VER-03 AC1).</summary>
public sealed record RejectEntry(string? ReasonCode, string? Comment);

/// <summary>
/// Approve and reject (ADR-0037 §2–§4): only on an item of the caller's sites, only on the version the reviewer saw
/// (<c>If-Match</c>, TC-P2-VER-008), never on one's own record or a machine one operated in the time it covers, with
/// the permissions as they are at the moment of the decision (TC-P2-VER-009). Every decision is ledgered with the
/// record version's hash.
/// </summary>
public sealed class ReviewDecisions(
    IReviewItemStore store, ICallerAccess caller, IReviewers reviewers, IEnumerable<IReviewableRecords> records, IReviewPolicyStore policies, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("verification.item_not_found", "No such entry to review.");

    public Task<Result<ReviewItem>> ApproveAsync(Guid itemId, uint? expectedVersion, CancellationToken cancellationToken) =>
        DecideAsync(itemId, expectedVersion, item => item.Approve(clock, caller.Subject), cancellationToken);

    public Task<Result<ReviewItem>> RejectAsync(Guid itemId, RejectEntry command, uint? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return DecideAsync(itemId, expectedVersion, item => item.Reject(clock, caller.Subject, command.ReasonCode, command.Comment), cancellationToken);
    }

    /// <summary>
    /// Approves several entries in one decision (US-P2-VER-02 AC1, AC2): every one must be of the caller's sites, at the
    /// version the reviewer saw, pending, without flags and allowed by separation of duties, or nothing is approved
    /// (TC-P2-VER-002). One ledger entry lists every item and the hash of its record version.
    /// </summary>
    public async Task<Result<(ReviewBatch Batch, IReadOnlyList<ReviewItem> Items)>> ApproveManyAsync(IReadOnlyList<BulkItem> requested, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!BulkSizeValid(requested))
        {
            return ReviewRules.BulkSize;
        }

        var found = await store.FindManyAsync([.. requested.Select(r => new ReviewItemId(r.Id))], cancellationToken).ConfigureAwait(false);
        var scope = caller.Current.ScopeOf(VerificationPermissions.ItemsReview);
        var items = new List<ReviewItem>();
        foreach (var request in requested)
        {
            var item = Reviewable(found, request, scope);
            if (!item.IsSuccess)
            {
                return item.Error;
            }

            items.Add(item.Value);
        }

        var flagged = items.Where(i => i.Flags.Count > 0).Select(i => i.Id.Value).ToList();
        if (flagged.Count > 0)
        {
            return ReviewRules.BulkFlagged(flagged);
        }

        if (await FirstRefusalAsync(items, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var batch = ReviewBatch.Approve(clock, items[0].TenantId, items, caller.Subject);
        if (ApproveIn(items, batch) is { } failed)
        {
            return failed;
        }

        store.Add(batch);
        return await store.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? (batch, items) : RecordVersions.Conflict;
    }

    /// <summary>1 to <see cref="ReviewRules.BulkMax"/> items, each once.</summary>
    private static bool BulkSizeValid(IReadOnlyList<BulkItem> requested) =>
        requested.Count is > 0 and <= ReviewRules.BulkMax && requested.Select(r => r.Id).Distinct().Count() == requested.Count;

    /// <summary>One requested item: of the caller's sites (else it does not exist for them), at the version seen, pending.</summary>
    private static Result<ReviewItem> Reviewable(IReadOnlyList<ReviewItem> found, BulkItem request, ScopeSet scope)
    {
        var item = found.SingleOrDefault(i => i.Id.Value == request.Id);
        if (item is null || !scope.CoversSite(item.SiteId))
        {
            return NotFound;
        }

        if (!RecordVersions.Matches(item.Version, request.Version))
        {
            return RecordVersions.Conflict;
        }

        return item.Status == ReviewStatuses.Pending ? item : ReviewRules.NotPending;
    }

    private async Task<Error?> FirstRefusalAsync(IReadOnlyList<ReviewItem> items, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            if (await SeparationOfDutiesAsync(item, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }

    /// <summary>Each item approved in the batch; the first item that cannot be is the error.</summary>
    private Error? ApproveIn(IReadOnlyList<ReviewItem> items, ReviewBatch batch)
    {
        foreach (var item in items)
        {
            var action = item.ApproveIn(clock, batch.Id, caller.Subject);
            if (!action.IsSuccess)
            {
                return action.Error;
            }

            store.Add(action.Value);
        }

        return null;
    }

    /// <summary>
    /// Corrects an entry (US-P2-VER-04): the record's module writes the corrected values as a new version and Verification
    /// ledgers the before → after with both hashes, in one transaction. The new version is approved by the corrector, or
    /// waits for a second approver when the change is beyond the four-eyes thresholds. A recent sign-in is required.
    /// </summary>
    public async Task<Result<(ReviewItem Corrected, ReviewItem Next)>> CorrectAsync(
        Guid itemId, CorrectEntry command, uint? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var found = await ItemAsync(itemId, VerificationPermissions.ItemsReview, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var correction = await CorrectableAsync(found.Value, command, cancellationToken).ConfigureAwait(false);
        if (!correction.IsSuccess)
        {
            return correction.Error;
        }

        var corrected = await WriteCorrectionAsync(correction.Value, command.Fields, cancellationToken).ConfigureAwait(false);
        if (!corrected.IsSuccess)
        {
            return corrected.Error;
        }

        var (item, reason, _) = correction.Value;
        var result = item.Correct(clock, new ItemCorrection
        {
            Actor = caller.Subject,
            Reason = reason,
            ToVersion = corrected.Value.Version,
            ToHash = corrected.Value.Hash,
            Changes = [.. corrected.Value.Changes.Select(c => new CorrectionChange(c.Field, c.Before, c.After))],
            Material = corrected.Value.Material,
        });
        if (!result.IsSuccess)
        {
            return result.Error;
        }

        store.Add(result.Value.Action);
        store.Add(result.Value.Next);
        if (!await store.TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return RecordVersions.Conflict;
        }

        await store.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (item, result.Value.Next);
    }

    /// <summary>An item ready to correct, the reason given, and the module that owns its record.</summary>
    private sealed record Correction(ReviewItem Item, string Reason, IReviewableRecords Owner);

    /// <summary>Pending, allowed by separation of duties, a recent sign-in, a reason of the right length, a module that corrects the record.</summary>
    private async Task<Result<Correction>> CorrectableAsync(ReviewItem item, CorrectEntry command, CancellationToken cancellationToken)
    {
        if (item.Status != ReviewStatuses.Pending)
        {
            return ReviewRules.NotPending;
        }

        if (await SeparationOfDutiesAsync(item, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (StepUp.Check(caller, clock) is { } stepUp)
        {
            return stepUp;
        }

        var reason = command.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < ReviewRules.CommentMinLength or > ReviewRules.CommentMaxLength)
        {
            return ReviewRules.CommentInvalid;
        }

        return OwnerOf(item) is { } owner ? new Correction(item, reason, owner) : ReviewRules.NotCorrectable;
    }

    /// <summary>The record's module writes the new version, in the transaction the review shares with it.</summary>
    private async Task<Result<CorrectionOutcome.Corrected>> WriteCorrectionAsync(Correction correction, IReadOnlyDictionary<string, string>? fields, CancellationToken cancellationToken)
    {
        var (item, reason, owner) = correction;
        var policy = await policies.VersionAsync(item.RecordType, item.PolicyVersion, cancellationToken).ConfigureAwait(false);
        var (connection, transaction) = await store.BeginAsync(cancellationToken).ConfigureAwait(false);
        var request = new CorrectionRequest
        {
            RecordId = item.RecordId,
            Version = item.RecordVersion,
            Fields = fields ?? new Dictionary<string, string>(),
            Reason = reason,
            Actor = caller.Subject,
            Thresholds = new CorrectionThresholds(policy.Terms.FourEyesHours, policy.Terms.FourEyesShare),
        };
        var outcome = await owner.CorrectAsync(connection, transaction, request, cancellationToken).ConfigureAwait(false);
        return outcome switch
        {
            CorrectionOutcome.Corrected corrected => corrected,
            CorrectionOutcome.Refused no => Error.Validation(no.Code, no.Message),
            _ => RecordVersions.Conflict,
        };
    }

    /// <summary>
    /// The second approval of a material correction (US-P2-VER-04 AC3, TC-P2-VER-003): another person than the corrector,
    /// with <see cref="VerificationPermissions.ItemsSecondApprove"/> on the item's site and a recent sign-in.
    /// </summary>
    public async Task<Result<ReviewItem>> SecondApproveAsync(Guid itemId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(itemId, VerificationPermissions.ItemsSecondApprove, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!item.IsSuccess)
        {
            return item;
        }

        if (await SeparationOfDutiesAsync(item.Value, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (StepUp.Check(caller, clock) is { } stepUp)
        {
            return stepUp;
        }

        return await SaveDecisionAsync(item.Value, item.Value.SecondApprove(clock, caller.Subject), cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ReviewItem>> DecideAsync(Guid itemId, uint? expectedVersion, Func<ReviewItem, Result<ReviewAction>> decide, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(itemId, VerificationPermissions.ItemsReview, expectedVersion, cancellationToken).ConfigureAwait(false);
        if (!item.IsSuccess)
        {
            return item;
        }

        if (await SeparationOfDutiesAsync(item.Value, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        return await SaveDecisionAsync(item.Value, decide(item.Value), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The item for a decision under <paramref name="permission"/>: outside the caller's sites (or company) it does not
    /// exist, whatever the request says; then only the version the reviewer saw (If-Match).
    /// </summary>
    private async Task<Result<ReviewItem>> ItemAsync(Guid itemId, string permission, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var item = await store.FindAsync(new ReviewItemId(itemId), cancellationToken).ConfigureAwait(false);
        if (item is null || !caller.Current.ScopeOf(permission).CoversSite(item.SiteId))
        {
            return NotFound;
        }

        return RecordVersions.Matches(item.Version, expectedVersion) ? item : RecordVersions.Conflict;
    }

    /// <summary>Stores the decision; a conflict when someone decided on the item first.</summary>
    private async Task<Result<ReviewItem>> SaveDecisionAsync(ReviewItem item, Result<ReviewAction> action, CancellationToken cancellationToken)
    {
        if (!action.IsSuccess)
        {
            return action.Error;
        }

        store.Add(action.Value);
        return await store.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? item : RecordVersions.Conflict;
    }

    private IReviewableRecords? OwnerOf(ReviewItem item) => records.SingleOrDefault(r => r.RecordType == item.RecordType);

    /// <summary>The reviewer as a person (their linked field account) against the record's producer and the asset's operators.</summary>
    private async Task<Error?> SeparationOfDutiesAsync(ReviewItem item, CancellationToken cancellationToken)
    {
        if (caller.Subject is not { } subject || await reviewers.FieldAccountOfAsync(subject, cancellationToken).ConfigureAwait(false) is not { } person)
        {
            return null; // an office account with no field account produced nothing and operated nothing
        }

        if (person == item.ProducedBy)
        {
            return ReviewRules.OwnRecord;
        }

        return await OperatedAsync(person, item, cancellationToken).ConfigureAwait(false) ? ReviewRules.OperatedAsset : null;
    }

    /// <summary>The person operated the item's machine in the time the record covers.</summary>
    private async Task<bool> OperatedAsync(Guid person, ReviewItem item, CancellationToken cancellationToken)
    {
        if (item.AssetId is not { } asset || OwnerOf(item) is not { } owner)
        {
            return false;
        }

        return await owner.OperatedAsync(person, asset, item.CoveredFrom, item.CoveredTo, cancellationToken).ConfigureAwait(false);
    }
}

