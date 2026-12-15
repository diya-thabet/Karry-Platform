using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Someone work may be planned for: their sign-in subject and their name.</summary>
public sealed record WorkPerson(string Subject, string Name);

/// <summary>
/// The company's people, by name, for planning a work order. Being listed grants nothing: the work order still refuses a
/// mechanic who may not work on its site.
/// </summary>
public sealed class WorkPeople(IUserRoster roster)
{
    public async Task<IReadOnlyList<WorkPerson>> EveryoneAsync(CancellationToken cancellationToken) =>
        [.. (await roster.EveryoneAsync(cancellationToken).ConfigureAwait(false))
            .Select(p => new WorkPerson(p.Key, p.Value))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
}
