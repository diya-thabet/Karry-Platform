using Karry.BuildingBlocks.Imports;
using Karry.Modules.Identity.Domain;

namespace Karry.Modules.Identity.Application;

/// <summary>A row's key: the e-mail (lower-cased), the phone or the employee ID as stored, its column and the user kind.</summary>
internal sealed record UserKey(string Key, string Column, UserKind Kind)
{
    /// <summary>The key of a row; null when the row gives none, both kinds, or one that does not read.</summary>
    public static UserKey? Of(ImportRow row)
    {
        var office = row["email"] is not null || row["phone"] is not null;
        if (office == (row["employeeId"] is not null))
        {
            return null;
        }

        return office ? OfContact(row) : OfEmployee(row);
    }

    /// <summary>This key is that user's.</summary>
    public bool Names(UserAccount user) => Column switch
    {
        "email" => user.Email == Key,
        "phone" => user.Phone == Key,
        _ => user.EmployeeId == Key,
    };

    /// <summary>A key on two rows is an error on each of them, on its own column (e-mail, phone or employee ID).</summary>
    public static IEnumerable<ImportIssue> Repeated(IReadOnlyList<ImportRow> rows, Dictionary<int, UserKey?> keys) =>
        rows.Where(r => keys[r.Number] is not null).GroupBy(r => keys[r.Number]!.Key, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(r => ImportIssue.Error(r, keys[r.Number]!.Column, ImportCodes.KeyDuplicate, new Dictionary<string, string>
            {
                ["key"] = g.Key,
                ["rows"] = string.Join(", ", g.Select(o => o.Number.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            })));

    private static UserKey? OfEmployee(ImportRow row) =>
        UserAccount.CheckEmployeeId(row["employeeId"]) is { IsSuccess: true } employee ? new UserKey(employee.Value, "employeeId", UserKind.Field) : null;

    private static UserKey? OfContact(ImportRow row)
    {
        if (UserContact.Of(row["email"], row["phone"]) is not { IsSuccess: true } contact)
        {
            return null;
        }

        return contact.Value.Email is { } email ? new UserKey(email, "email", UserKind.Office) : new UserKey(contact.Value.Phone!, "phone", UserKind.Office);
    }
}
