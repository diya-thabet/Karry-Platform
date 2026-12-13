namespace Karry.Modules.Identity.Contracts;

/// <summary>
/// Everyone of the current company who can sign in, for a screen that lets someone be picked (who handles a case).
/// The caller narrows the list by what the pick is allowed to do: being here grants nothing.
/// </summary>
public interface IUserRoster
{
    /// <summary>Full name by sign-in subject (<c>sub</c>).</summary>
    Task<IReadOnlyDictionary<string, string>> EveryoneAsync(CancellationToken cancellationToken);
}
