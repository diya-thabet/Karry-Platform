using System.Diagnostics.CodeAnalysis;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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
    public static readonly Error KindAmbiguous = Error.Validation(
        "identity.user_kind_ambiguous", "Give an e-mail or a phone for an office user, or an employee ID for a field user, not both.");

    public static readonly Error RolePrivileged = Error.Validation(
        "identity.role_privileged", "This role gives sensitive rights: give it on screen, where your identity is confirmed.");

    public static readonly Error SiteInvalid = Error.Validation("identity.site_invalid", "No active site you manage has this code.");

    private static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        ["identity.name_invalid"] = "firstName",
        ["identity.email_invalid"] = "email",
        ["identity.phone_invalid"] = "phone",
        ["identity.contact_required"] = "email",
        ["identity.employee_id_invalid"] = "employeeId",
    };

    public string Kind => "users";

    public string Permission => IdentityPermissions.UsersManage;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("firstName", "First name", "Prénom", Required: true, Example: "Sami"),
        new("lastName", "Last name", "Nom", Required: true, Example: "Ben Salah"),
        new("email", "E-mail (office)", "E-mail (bureau)", Required: false, Example: "sami@example.tn"),
        new("phone", "Phone (office)", "Téléphone (bureau)", Required: false, Example: "+21612345678"),
        new("employeeId", "Employee ID (field)", "Matricule (terrain)", Required: false, Example: "OP-042"),
        new("role", "Role", "Rôle", Required: true, List: "roles", Example: "operator"),
        new("site", "Site", "Site", Required: false, List: "sites"),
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
        var planner = new ImportPlanner(KeyIssues(rows, context.Keys));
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
        var read = Read(reader, context);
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
            planner.Refuse(row, ColumnOfError.GetValueOrDefault(created.Error!.Code, "firstName"), created.Error!);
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

    /// <summary>A row's key: the e-mail (lower-cased), the phone or the employee ID as stored, its column and the user kind.</summary>
    private sealed record UserKey(string Key, string Column, UserKind Kind);

    /// <summary>What every row is checked against: the company's roles, the sites the importer manages, each row's key, and the users the file names.</summary>
    private sealed record UserContext(TenantRoles Roles, Dictionary<string, Guid> Sites, Dictionary<int, UserKey?> Keys, IReadOnlyList<UserAccount> Existing);

    /// <summary>A row read without issue: its key, the role it gives, and the user when the key is known.</summary>
    private sealed record UserRow(UserKey Key, RoleAssignment Assignment, UserAccount? User);

    private async Task<UserContext> ContextAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var managedSites = await ManagedSitesAsync(cancellationToken).ConfigureAwait(false);
        var keys = rows.ToDictionary(r => r.Number, KeyOf);
        var found = keys.Values.OfType<UserKey>().ToList();
        var keysOf = (string column) => found.Where(k => k.Column == column).Select(k => k.Key).ToList();
        var existing = await store.FindForImportAsync(keysOf("email"), keysOf("phone"), keysOf("employeeId"), cancellationToken).ConfigureAwait(false);
        return new UserContext(roles, managedSites, keys, existing);
    }

    /// <summary>A key on two rows is an error on each of them, on its own column (e-mail, phone or employee ID).</summary>
    private static IEnumerable<ImportIssue> KeyIssues(IReadOnlyList<ImportRow> rows, Dictionary<int, UserKey?> keys) =>
        rows.Where(r => keys[r.Number] is not null).GroupBy(r => keys[r.Number]!.Key, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(r => ImportIssue.Error(r, keys[r.Number]!.Column, ImportCodes.KeyDuplicate, new Dictionary<string, string>
            {
                ["key"] = g.Key,
                ["rows"] = string.Join(", ", g.Select(o => o.Number.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            })));

    /// <summary>The row read and checked: who it is (office or field), the role it gives, and the user it names; null when it has an issue.</summary>
    private UserRow? Read(RowReader reader, UserContext context)
    {
        reader.Required(Columns);
        var key = context.Keys[reader.Row.Number];
        var office = reader["email"] is not null || reader["phone"] is not null;
        CheckKind(reader, key, office);
        var assignment = Assignment(reader, context, office);
        var user = key is null ? null : context.Existing.FirstOrDefault(u => Holds(u, key));
        reader.AddIf(user is { Status: UserStatus.Deactivated }, key?.Column ?? "email", Error.BusinessRule("identity.user_deactivated", "This user was deactivated."));
        reader.AddIf(user is { Status: not UserStatus.Deactivated } && !administration.CanManage(user), key?.Column ?? "email",
            Error.Forbidden("identity.scope_exceeded", "This user also works outside the sites you manage."));
        return key is not null && assignment is not null ? new UserRow(key, assignment, user) : null;
    }

    /// <summary>A row is an office user (e-mail or phone) or a field user (employee ID), never both and never neither; a contact that does not read is an error.</summary>
    private static void CheckKind(RowReader reader, UserKey? key, bool office)
    {
        if (office && reader["employeeId"] is not null)
        {
            reader.Add("employeeId", KindAmbiguous);
        }
        else if (!office && reader["employeeId"] is null)
        {
            reader.Add("email", Error.Validation("identity.contact_required", "Give an e-mail, a phone or an employee ID."));
        }
        else if (key is null)
        {
            var error = office ? UserAccount.CheckContact(reader["email"], reader["phone"]).Error! : UserAccount.CheckEmployeeId(reader["employeeId"]).Error!;
            reader.Add(ColumnOfError.GetValueOrDefault(error.Code, "email"), error);
        }
    }

    /// <summary>The role the row gives on its site, as the importer may grant it (not privileged; office roles to office users).</summary>
    private RoleAssignment? Assignment(RowReader reader, UserContext context, bool office)
    {
        if (reader["role"] is not { } roleText)
        {
            return null;
        }

        var role = context.Roles.Find(roleText.Trim()) ?? context.Roles.Find(roleText.Trim().ToLowerInvariant());
        var siteId = reader.Lookup("site", context.Sites, SiteInvalid);
        if (RoleRefusal(role, office) is { } refusal)
        {
            reader.Add("role", refusal);
            return null;
        }

        if (reader.HasIssueOn("site"))
        {
            return null;
        }

        var assignment = new RoleAssignment(role!.Code, siteId);
        var refused = administration.CheckGrant(context.Roles, [assignment]);
        reader.AddIf(refused is not null, assignment.SiteId is null ? "role" : "site", refused!);
        return refused is null ? assignment : null;
    }

    /// <summary>Why a file may not give this role: unknown, privileged (only on screen, with a recent sign-in), or an office role for a field user.</summary>
    private static Error? RoleRefusal(RoleView? role, bool office) => role switch
    {
        null => Error.Validation("identity.role_unknown", "Unknown role."),
        { Privileged: true } => RolePrivileged,
        { Office: true } when !office => Error.Validation("identity.role_needs_account", "Office roles need an invited account with a password, not a PIN."),
        _ => null,
    };

    private static bool Holds(UserAccount user, UserKey key) => key.Column switch
    {
        "email" => user.Email == key.Key,
        "phone" => user.Phone == key.Key,
        _ => user.EmployeeId == key.Key,
    };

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

    /// <summary>The row's key as stored (e-mail lower-cased, phone, or employee ID), its column and the user kind; null when unusable.</summary>
    private static UserKey? KeyOf(ImportRow row)
    {
        var office = row["email"] is not null || row["phone"] is not null;
        if (office == (row["employeeId"] is not null))
        {
            return null;
        }

        if (!office)
        {
            return UserAccount.CheckEmployeeId(row["employeeId"]) is { IsSuccess: true } employee ? new UserKey(employee.Value, "employeeId", UserKind.Field) : null;
        }

        if (UserAccount.CheckContact(row["email"], row["phone"]) is not { IsSuccess: true } contact)
        {
            return null;
        }

        return contact.Value.Email is { } email ? new UserKey(email, "email", UserKind.Office) : new UserKey(contact.Value.Phone!, "phone", UserKind.Office);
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

/// <summary>
/// Second step of a users import (ADR-0027 §5): for an invited user saved without a Keycloak account (only the import
/// does that; the API links the account before saving), creates the account, issues a fresh invitation (the first
/// token was never sent) and delivers it. Runs from the Identity outbox, retried until done; an account that already
/// belongs to someone else in Keycloak cannot be fixed by retrying, so it is logged and left (the user stays invited).
/// </summary>
public sealed partial class ImportedUserAccounts(
    IIdentityStore store, IIdentityProvider provider, IInvitationSender sender, RoleDirectory directory, ITenantDirectory tenants,
    IOptions<IdentityOptions> options, TimeProvider clock, ILogger<ImportedUserAccounts> logger) : IDomainEventSubscriber<UserInvited>
{
    public async Task HandleAsync(UserInvited domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(context);
        var user = await store.FindUserAsync(new UserId(domainEvent.UserId), cancellationToken).ConfigureAwait(false);
        if (!AwaitsAccount(user))
        {
            return;
        }

        if (await CreateAccountAsync(user, cancellationToken).ConfigureAwait(false) is not { } subject)
        {
            return;
        }

        user.LinkAccount(subject);
        var previous = await store.FindOpenInvitationAsync(user.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Imported user {user.Id} has no open invitation.");
        var (invitation, token) = user.Reinvite(clock, previous, domainEvent.Actor).Value;
        store.Add(invitation);
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            throw new InvalidOperationException($"Imported user {user.Id} changed meanwhile: {saved.Error!.Code}.");
        }

        var company = await tenants.FindAsync(user.TenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {user.TenantId} is not in the catalog.");
        await sender.SendAsync(InviteUserHandler.MessageFor(options.Value, company, user, invitation, token), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An invited user the import saved without a Keycloak account.</summary>
    private static bool AwaitsAccount([NotNullWhen(true)] UserAccount? user)
    {
        if (user is null || user.Subject is not null)
        {
            return false;
        }

        return user.Status == UserStatus.Invited;
    }

    /// <summary>
    /// The new Keycloak account's subject; null when the username already belongs to another account (logged: retrying
    /// cannot fix it). Any other failure throws, so the outbox retries.
    /// </summary>
    private async Task<string?> CreateAccountAsync(UserAccount user, CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var username = user.Email ?? user.Phone!.TrimStart('+');
        var account = await provider.CreateAccountAsync(
            new NewAccount(user.TenantId, username, user.Email, user.FirstName, user.LastName, user.RequiresMfa(roles.Lookup)), cancellationToken).ConfigureAwait(false);
        if (account.IsSuccess)
        {
            return account.Value;
        }

        if (account.Error!.Code != "identity.account_exists")
        {
            throw new InvalidOperationException($"Keycloak account of imported user {user.Id} not created: {account.Error.Code}.");
        }

        LogAccountTaken(logger, user.Id.Value);
        return null;
    }

    [LoggerMessage(EventId = 2110, Level = LogLevel.Warning,
        Message = "Imported user {UserId}: the Keycloak username belongs to another account; the user stays invited without an account.")]
    private static partial void LogAccountTaken(ILogger logger, Guid userId);
}
