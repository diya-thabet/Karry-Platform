namespace Karry.Modules.Identity.Contracts;

/// <summary>
/// Who receives a notice (ADR-0039 §2), resolved at delivery time so a person who left a site no longer hears of it:
/// the active users holding one of some roles on a site (or across the company), and the user behind a signed-in
/// account.
/// </summary>
public interface INoticeAudiences
{
    /// <summary>
    /// Active users holding one of <paramref name="roles"/> on <paramref name="siteId"/> (an assignment to that site or
    /// to every site); with no site, holders of the roles across the company only.
    /// </summary>
    Task<IReadOnlyList<Guid>> HoldersAsync(IReadOnlyCollection<string> roles, Guid? siteId, CancellationToken cancellationToken);

    /// <summary>The user of a signed-in account (the token's subject), or null.</summary>
    Task<Guid?> UserIdOfAsync(string subject, CancellationToken cancellationToken);

    /// <summary>
    /// Where to e-mail an active user (ADR-0039 §4), looked up when the e-mail is sent, never stored with it: null for a
    /// user who left or has no e-mail address (a phone-only operator).
    /// </summary>
    Task<NoticeContact?> ContactOfAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>An active user's phone number, looked up when a message is sent: null for a user who left or has none.</summary>
    Task<string?> PhoneOfAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>An active user's e-mail address and name.</summary>
public sealed record NoticeContact(string Email, string Name);
