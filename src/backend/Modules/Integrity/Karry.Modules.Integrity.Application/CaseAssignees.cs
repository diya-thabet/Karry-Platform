using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Application;

/// <summary>
/// Who a case may be given to (ADR-0048): a user of the company who may handle cases where the case is, so nobody is
/// made responsible for flags they cannot open. A case without a site takes a company-wide role.
/// </summary>
public sealed class CaseAssignees(IUserNames users, IAccessResolver access, AuthorizationCatalog catalog, ITenantContext tenant)
{
    /// <summary>Null when the person may be given a case of the site; otherwise why not.</summary>
    public async Task<Error?> RefusalAsync(string subject, Guid? siteId, CancellationToken cancellationToken)
    {
        if (!(await users.BySubjectAsync([subject], cancellationToken).ConfigureAwait(false)).ContainsKey(subject))
        {
            return CaseErrors.UnknownAssignee;
        }

        return await MayHandleAsync(subject, siteId, cancellationToken).ConfigureAwait(false) ? null : CaseErrors.AssigneeNotAllowed;
    }

    /// <summary>Whether a person of the company may handle cases where a case is.</summary>
    public async Task<bool> MayHandleAsync(string subject, Guid? siteId, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Cases are assigned in a tenant.");
        var held = CallerAccess.From(catalog, await access.AssignmentsAsync(company, subject, cancellationToken).ConfigureAwait(false));
        var scope = held.ScopeOf(IntegrityPermissions.CasesManage);
        return siteId is { } site ? scope.CoversSite(site) : scope.TenantWide;
    }
}
