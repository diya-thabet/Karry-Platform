using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Application;

/// <summary>Someone a case may be given to.</summary>
public sealed record CaseCandidate(string Subject, string Name);

/// <summary>Who the caller may give a case to: the same rule that refuses an assignee, so nobody offered is refused.</summary>
public sealed class CaseCandidates(CaseDesk desk, IUserRoster roster)
{
    /// <summary>By name; the case must be one the caller may handle.</summary>
    public async Task<Result<IReadOnlyList<CaseCandidate>>> OfAsync(IntegrityCaseId id, CancellationToken cancellationToken)
    {
        var found = await desk.Store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (found is null || !desk.Covers(CaseAct.Handle, found.SiteId))
        {
            return CaseErrors.NotFound;
        }

        var people = await roster.EveryoneAsync(cancellationToken).ConfigureAwait(false);
        var offered = new List<CaseCandidate>();
        foreach (var (subject, name) in people.OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase))
        {
            if (await desk.Assignees.MayHandleAsync(subject, found.SiteId, cancellationToken).ConfigureAwait(false))
            {
                offered.Add(new CaseCandidate(subject, name));
            }
        }

        return offered;
    }
}
