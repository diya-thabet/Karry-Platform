using Karry.BuildingBlocks.Imports;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

/// <summary>What every row is checked against: the company's roles, the sites the importer manages, each row's key, and the users the file names.</summary>
internal sealed record UserContext(TenantRoles Roles, Dictionary<string, Guid> Sites, Dictionary<int, UserKey?> Keys, IReadOnlyList<UserAccount> Existing);

/// <summary>A row read without issue: its key, the role it gives, and the user when the key is known.</summary>
internal sealed record UserRow(UserKey Key, RoleAssignment Assignment, UserAccount? User);

/// <summary>Reads and checks one row of the <c>users</c> import (<see cref="UserImport"/>).</summary>
internal sealed class UserRowReader(UserContext context, UserAdministration administration)
{
    public static readonly Error KindAmbiguous = Error.Validation(
        "identity.user_kind_ambiguous", "Give an e-mail or a phone for an office user, or an employee ID for a field user, not both.");

    public static readonly Error RolePrivileged = Error.Validation(
        "identity.role_privileged", "This role gives sensitive rights: give it on screen, where your identity is confirmed.");

    public static readonly Error SiteInvalid = Error.Validation("identity.site_invalid", "No active site you manage has this code.");

    public static readonly Dictionary<string, string> ColumnOfError = new(StringComparer.Ordinal)
    {
        ["identity.name_invalid"] = "firstName",
        ["identity.email_invalid"] = "email",
        ["identity.phone_invalid"] = "phone",
        ["identity.contact_required"] = "email",
        ["identity.employee_id_invalid"] = "employeeId",
    };

    /// <summary>The row read and checked: who it is (office or field), the role it gives, and the user it names; null when it has an issue.</summary>
    public UserRow? Read(RowReader reader, IReadOnlyList<ImportColumn> columns)
    {
        reader.Required(columns);
        var key = context.Keys[reader.Row.Number];
        var office = reader["email"] is not null || reader["phone"] is not null;
        CheckKind(reader, key, office);
        var assignment = Assignment(reader, office);
        var user = key is null ? null : context.Existing.FirstOrDefault(u => key.Names(u));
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
            var error = office ? UserContact.Of(reader["email"], reader["phone"]).Error! : UserAccount.CheckEmployeeId(reader["employeeId"]).Error!;
            reader.Add(ColumnOfError.GetValueOrDefault(error.Code, "email"), error);
        }
    }

    /// <summary>The role the row gives on its site, as the importer may grant it (not privileged; office roles to office users).</summary>
    private RoleAssignment? Assignment(RowReader reader, bool office)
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
}
