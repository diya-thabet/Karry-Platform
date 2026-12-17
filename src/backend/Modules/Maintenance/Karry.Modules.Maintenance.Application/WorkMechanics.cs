using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Someone work may be planned for: their sign-in subject and their name.</summary>
public sealed record WorkPerson(string Subject, string Name);

/// <summary>
/// Who work may be planned for: the people of the company who may do work where the work order is, so nobody is planned
/// for work they cannot open. The list offered and the refusal are one rule.
/// </summary>
public sealed class WorkMechanics(IUserRoster roster, IAccessResolver access, AuthorizationCatalog catalog, ITenantContext tenant)
{
    public static readonly Error NotAllowed = Error.Validation(
        "maintenance.workorder_mechanic_not_allowed", "One of the mechanics may not do work on this site.");

    /// <summary>Everyone of the company, by name: the list of the first version of the picker, kept for its callers.</summary>
    public async Task<IReadOnlyList<WorkPerson>> EveryoneAsync(CancellationToken cancellationToken) =>
        [.. (await ByNameAsync(cancellationToken).ConfigureAwait(false)).Select(p => new WorkPerson(p.Key, p.Value))];

    /// <summary>The people who may do work on the site, by name.</summary>
    public async Task<IReadOnlyList<WorkPerson>> CandidatesAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var offered = new List<WorkPerson>();
        foreach (var (subject, name) in await ByNameAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await MayWorkAsync(subject, siteId, cancellationToken).ConfigureAwait(false))
            {
                offered.Add(new WorkPerson(subject, name));
            }
        }

        return offered;
    }

    /// <summary>The people of the plan, by name; a person who can no longer sign in keeps their subject.</summary>
    public async Task<IReadOnlyList<WorkPerson>> NamedAsync(IEnumerable<string> subjects, CancellationToken cancellationToken)
    {
        var everyone = await roster.PlannableAsync(cancellationToken).ConfigureAwait(false);
        return [.. subjects.Select(s => new WorkPerson(s, everyone.GetValueOrDefault(s, s)))];
    }

    /// <summary>Null when every one of them may do work on the site; otherwise why not.</summary>
    public async Task<Error?> RefusalAsync(IEnumerable<string> subjects, Guid siteId, CancellationToken cancellationToken)
    {
        var everyone = await roster.PlannableAsync(cancellationToken).ConfigureAwait(false);
        foreach (var subject in subjects)
        {
            if (!everyone.ContainsKey(subject) || !await MayWorkAsync(subject, siteId, cancellationToken).ConfigureAwait(false))
            {
                return NotAllowed;
            }
        }

        return null;
    }

    private async Task<IEnumerable<KeyValuePair<string, string>>> ByNameAsync(CancellationToken cancellationToken) =>
        (await roster.PlannableAsync(cancellationToken).ConfigureAwait(false)).OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase);

    private async Task<bool> MayWorkAsync(string subject, Guid siteId, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Work is planned in a tenant.");
        var held = CallerAccess.From(catalog, await access.AssignmentsAsync(company, subject, cancellationToken).ConfigureAwait(false));
        return held.ScopeOf(MaintenancePermissions.WorkOrdersWork).CoversSite(siteId);
    }
}
