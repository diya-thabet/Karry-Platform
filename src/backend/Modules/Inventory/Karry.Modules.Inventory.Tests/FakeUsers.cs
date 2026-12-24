using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The company's people by user ID; only those added are known.</summary>
public sealed class FakeUsers : IUserNames, IUserRoster
{
    private readonly Dictionary<Guid, string> people = [];
    private readonly HashSet<Guid> gone = [];

    /// <summary>The person left the company: still known by name, no longer active.</summary>
    public void Leave(Guid id) => gone.Add(id);

    public Guid Add(string name)
    {
        var id = Guid.CreateVersion7();
        people[id] = name;
        return id;
    }

    public Task<IReadOnlyDictionary<Guid, string>> ActiveByIdAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(people.Where(one => !gone.Contains(one.Key)).ToDictionary());

    public Task<IReadOnlyDictionary<string, string>> EveryoneAsync(CancellationToken cancellationToken) =>
        BySubjectAsync([], cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> PlannableAsync(CancellationToken cancellationToken) =>
        BySubjectAsync([], cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(userIds.Where(people.ContainsKey).ToDictionary(id => id, id => people[id]));
}
