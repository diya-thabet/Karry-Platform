using Karry.Modules.Fuel.Domain;
using Karry.Modules.Identity.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>An other use and the decision on it, if any.</summary>
public sealed record OtherUseView(FuelOtherUse Use, OtherUseDecision? Decision);

/// <summary>What a site manager decides: <c>approve</c> or <c>decline</c>, and a note (a decline needs one).</summary>
public sealed record DecisionInput(string? Decision, string? Note);

/// <summary>
/// The other uses of a storage and the site manager's decision on each (US-P3-FUEL-05 AC1, ADR-0046): a person other than
/// the one who gave the fuel out, after a recent sign-in, once; an other use stands as pending until then.
/// </summary>
public sealed class OtherUseOperations(IOtherUseStore store, StorageOperations storages, IReviewers reviewers, FuelCaller caller)
{
    public static readonly Error NotFound = Error.NotFound("fuel.other_use_not_found", "No such other use on your sites.");

    public static readonly Error Forbidden = Error.Forbidden("fuel.other_use_forbidden", "You may not decide on this site's other uses.");

    public static readonly Error OwnRecord = Error.Forbidden("fuel.approver_is_signer", "You gave this fuel out yourself: another person decides.");

    public static readonly Error Decided = Error.Conflict("fuel.other_use_decided", "This other use was already decided.");

    public async Task<Result<IReadOnlyList<OtherUseView>>> ListAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage.Error;
        }

        var uses = await store.ListAsync(id, DipListing.MaxTake, cancellationToken).ConfigureAwait(false);
        var decisions = (await store.DecisionsAsync([.. uses.Select(u => u.Id)], cancellationToken).ConfigureAwait(false)).ToDictionary(d => d.Id);
        return Result.Success<IReadOnlyList<OtherUseView>>([.. uses.Select(u => new OtherUseView(u, decisions.GetValueOrDefault(u.Id)))]);
    }

    public async Task<Result<OtherUseView>> DecideAsync(OtherUseId id, DecisionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var use = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (use is null || !(await storages.GetAsync(use.StorageId, cancellationToken).ConfigureAwait(false)).IsSuccess)
        {
            return NotFound;
        }

        if (await RefusalAsync(use, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var verdict = OtherUseRules.Verdict(input.Decision);
        if (!verdict.IsSuccess)
        {
            return verdict.Error;
        }

        var decision = OtherUseDecision.Decide(caller.Clock, caller.Tenant, use, new DecisionDraft { Verdict = verdict.Value, Note = input.Note, Actor = caller.Subject });
        if (!decision.IsSuccess)
        {
            return decision.Error;
        }

        return await store.TryAddDecisionAsync(decision.Value, cancellationToken).ConfigureAwait(false) ? new OtherUseView(use, decision.Value) : Decided;
    }

    /// <summary>The caller may decide on this site's uses, and did not give the fuel out themself (through a linked field account).</summary>
    private async Task<Error?> RefusalAsync(FuelOtherUse use, CancellationToken cancellationToken)
    {
        if (!caller.ScopeOf(FuelPermissions.OtherUseApprove).CoversSite(use.SiteId))
        {
            return Forbidden;
        }

        var person = caller.Subject is { } subject ? await reviewers.FieldAccountOfAsync(subject, cancellationToken).ConfigureAwait(false) : null;
        return person == use.SignerId ? OwnRecord : null;
    }
}
