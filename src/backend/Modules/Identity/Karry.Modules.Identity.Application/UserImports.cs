using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Application;

/// <summary>
/// The <c>users</c> import (US-P1-ORG-03, ADR-0027 §5): one row per person with one role, on a site or company-wide.
/// An e-mail or phone makes an office user (invited, as on screen), an employee ID a field user (active, without a PIN:
/// a file never carries PINs; an administrator sets it on screen). The key is the e-mail, phone or employee ID. A known
/// user gets the row's role added when missing; nothing is ever removed and names are kept, so the same file again
/// changes nothing. Privileged roles are refused: they are given on screen, where a recent sign-in is required. The
/// commit saves users and invitations in one transaction; <see cref="ImportedUserAccounts"/> then creates the Keycloak
/// accounts and sends the invitations.
/// </summary>
public sealed class UserImport(
    IIdentityStore store, RoleDirectory directory, UserAdministration administration, ISiteDirectory sites, ILimitGuard limits, ICallerAccess caller,
    ITenantContext tenant, TimeProvider clock) : IImportTarget
{
    public string Kind => "users";

    public string Permission => IdentityPermissions.UsersManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("firstName", "First name", "Prénom") { Required = true, Example = "Sami" },
        new("lastName", "Last name", "Nom") { Required = true, Example = "Ben Salah" },
        new("email", "E-mail (office)", "E-mail (bureau)") { Example = "sami@example.tn" },
        new("phone", "Phone (office)", "Téléphone (bureau)") { Example = "+21612345678" },
        new("employeeId", "Employee ID (field)", "Matricule (terrain)") { Example = "OP-042" },
        new("role", "Role", "Rôle") { Required = true, List = "roles", Example = "operator" },
        new("site", "Site", "Site") { List = "sites" },
    ];

    /// <summary>The roles a file may give (not privileged), and the codes of the active sites the importer manages.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        return new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["roles"] = [.. roles.All.Where(r => !r.Privileged).Select(r => r.Code)],
            ["sites"] = [.. (await ManagedSitesAsync(cancellationToken).ConfigureAwait(false)).Keys.Order(StringComparer.Ordinal)],
        };
    }

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        if (prepared.Validation.HasErrors)
        {
            return new ImportCommit(prepared.Validation, 0, 0, 0);
        }

        foreach (var (user, invitation) in prepared.Creates)
        {
            store.Track(user, invitation);
        }

        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(prepared.Validation)
            : ImportCommits.DataChanged(prepared.Validation);
    }

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Users need a tenant.");

    private async Task<(ImportValidation Validation, List<(UserAccount User, Invitation? Invitation)> Creates)> PrepareAsync(
        IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var context = await ContextAsync(rows, cancellationToken).ConfigureAwait(false);
        var planner = new ImportPlanner(UserKey.Repeated(rows, context.Keys));
        var creates = new List<(UserAccount User, Invitation? Invitation)>();
        foreach (var row in rows)
        {
            if (PlanRow(planner, row, context) is { } created)
            {
                creates.Add(created);
            }
        }

        if (await OfficeLimitAsync(creates, cancellationToken).ConfigureAwait(false) is { } full)
        {
            planner.FileIssue(full);
        }

        return (planner.Validation, creates);
    }

    /// <summary>
    /// One row: refused when it has an issue; a known user gets the row's role (an update, or nothing when held already);
    /// otherwise the new user (and invitation) to create, or the reason it cannot be.
    /// </summary>
    private (UserAccount User, Invitation? Invitation)? PlanRow(ImportPlanner planner, ImportRow row, UserContext context)
    {
        var reader = new RowReader(row);
        var read = new UserRowReader(context, administration).Read(reader, Columns);
        if (!planner.Accept(reader) || read is null)
        {
            return null;
        }

        if (read.User is { } user)
        {
            planner.Plan(row, read.Key.Key, AddsRole(user, read.Assignment, context.Roles));
            return null;
        }

        var created = Created(row, read, context.Roles);
        if (!created.IsSuccess)
        {
            planner.Refuse(row, UserRowReader.ColumnOfError.GetValueOrDefault(created.Error!.Code, "firstName"), created.Error!);
            return null;
        }

        planner.Plan(row, read.Key.Key, ImportAction.Create);
        return created.Value;
    }

    /// <summary>Adds the role to a known user who does not hold it yet; true when the user changed.</summary>
    private bool AddsRole(UserAccount user, RoleAssignment assignment, TenantRoles roles) =>
        !user.Roles.Contains(assignment) && user.ChangeRoles(clock, [.. user.Roles, assignment], roles.Lookup, caller.Subject).Value;

    /// <summary>The plan's office users over the subscription's limit: an issue of the whole file.</summary>
    private async Task<Error?> OfficeLimitAsync(List<(UserAccount User, Invitation? Invitation)> creates, CancellationToken cancellationToken)
    {
        var offices = creates.Count(c => c.User.Kind == UserKind.Office);
        if (offices == 0)
        {
            return null;
        }

        return await limits.CheckCreateAsync(Metrics.OfficeUsers, offices, cancellationToken).ConfigureAwait(false);
    }

    private async Task<UserContext> ContextAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var managedSites = await ManagedSitesAsync(cancellationToken).ConfigureAwait(false);
        var keys = rows.ToDictionary(r => r.Number, UserKey.Of);
        var found = keys.Values.OfType<UserKey>().ToList();
        var keysOf = (string column) => found.Where(k => k.Column == column).Select(k => k.Key).ToList();
        var existing = await store.FindForImportAsync(keysOf("email"), keysOf("phone"), keysOf("employeeId"), cancellationToken).ConfigureAwait(false);
        return new UserContext(roles, managedSites, keys, existing);
    }

    /// <summary>
    /// A new user: an office user is invited (the token is dropped: ImportedUserAccounts issues the delivered one once the
    /// Keycloak account exists); a field user is created without a PIN.
    /// </summary>
    private Result<(UserAccount, Invitation?)> Created(ImportRow row, UserRow read, TenantRoles roles)
    {
        if (read.Key.Kind == UserKind.Office)
        {
            var invited = UserAccount.Invite(clock, Tenant, new NewOfficeUser(row["firstName"], row["lastName"], row["email"], row["phone"], [read.Assignment], caller.Subject), roles.Lookup);
            return invited.IsSuccess ? (invited.Value.User, invited.Value.Invitation) : invited.Error!;
        }

        var created = UserAccount.CreateFieldUserWithoutPin(clock, Tenant, new NewFieldUser(row["firstName"], row["lastName"], row["employeeId"], null, [read.Assignment], caller.Subject), roles.Lookup);
        return created.IsSuccess ? (created.Value, (Invitation?)null) : created.Error!;
    }

    /// <summary>Code → ID of the active sites where the importer manages users (codes compared without case).</summary>
    private async Task<Dictionary<string, Guid>> ManagedSitesAsync(CancellationToken cancellationToken)
    {
        var manage = caller.Current.ScopeOf(IdentityPermissions.UsersManage);
        return (await sites.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => !s.Archived && manage.CoversSite(s.Id))
            .ToDictionary(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase);
    }
}
