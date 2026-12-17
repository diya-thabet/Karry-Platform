namespace Karry.Modules.Identity.Contracts;

/// <summary>
/// Everyone of the current company who can sign in, for a screen that lets someone be picked (who handles a case).
/// The caller narrows the list by what the pick is allowed to do: being here grants nothing.
/// </summary>
public interface IUserRoster
{
    /// <summary>Full name by sign-in subject (<c>sub</c>).</summary>
    Task<IReadOnlyDictionary<string, string>> EveryoneAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Full name of everyone work may be planned for: <see cref="EveryoneAsync"/>, and the people who only sign on tablets
    /// (an employee ID and no sign-in), each under a planning subject of their own. That subject answers
    /// <see cref="INoticeAudiences.UserIdOfAsync"/> and the access lookup like a sign-in subject does.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> PlannableAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Full name by user ID of everyone still active, with a sign-in or only an employee ID: for records that name people
    /// by user ID, such as who keeps a store.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> ActiveByIdAsync(CancellationToken cancellationToken);
}
