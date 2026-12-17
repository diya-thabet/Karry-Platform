using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The company's people by user ID; only those added are known.</summary>
public sealed class FakeUsers : IUserNames
{
    private readonly Dictionary<Guid, string> people = [];

    public Guid Add(string name)
    {
        var id = Guid.CreateVersion7();
        people[id] = name;
        return id;
    }

    public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(userIds.Where(people.ContainsKey).ToDictionary(id => id, id => people[id]));
}
