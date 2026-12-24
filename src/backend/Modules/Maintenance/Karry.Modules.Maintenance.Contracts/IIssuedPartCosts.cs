namespace Karry.Modules.Maintenance.Contracts;

/// <summary>
/// What Maintenance keeps of the cost of issued parts, for Inventory's nightly check that every issue and return reached
/// it (ADR-0058). The current tenant's only (RLS).
/// </summary>
public interface IIssuedPartCosts
{
    /// <summary>The amount kept for each of these issues and returns, by its id in Inventory; one never told of is left out.</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> OfIssuesAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken cancellationToken);
}
