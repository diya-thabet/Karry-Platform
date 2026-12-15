using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Every site of the fake machines has the same name.</summary>
public sealed class FakeSites : ISiteDirectory
{
    public const string Name = "Carrière Nord";

    private HashSet<Guid> Known { get; } = [];

    public void Add(Guid site) => Known.Add(site);

    public Task<SiteSummary?> FindAsync(Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(Known.Contains(siteId) ? Summary(siteId) : null);

    public Task<IReadOnlyList<SiteSummary>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SiteSummary>>([.. Known.Select(Summary)]);

    private static SiteSummary Summary(Guid id) => new(id, "N", Name, "Africa/Tunis", Archived: false);
}
