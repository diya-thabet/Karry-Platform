using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The sites the tests declare.</summary>
public sealed class FakeSites : ISiteDirectory
{
    private readonly Dictionary<Guid, bool> archived = [];

    public Guid Add(bool isArchived = false)
    {
        var id = Guid.NewGuid();
        archived[id] = isArchived;
        return id;
    }

    public Task<SiteSummary?> FindAsync(Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(archived.ContainsKey(siteId) ? Summary(siteId) : null);

    public Task<IReadOnlyList<SiteSummary>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SiteSummary>>([.. archived.Keys.Select(Summary)]);

    private SiteSummary Summary(Guid id) => new(id, "N", "Carrière Nord", "Africa/Tunis", archived[id]);
}
