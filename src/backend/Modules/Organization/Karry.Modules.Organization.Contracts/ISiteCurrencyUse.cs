namespace Karry.Modules.Organization.Contracts;

/// <summary>
/// Asked of every module that keeps amounts in a site's currency, before that currency changes (ADR-0060 §14). None may
/// be loaded: then nothing is kept, and the change is free. Read as the current tenant (RLS).
/// </summary>
public interface ISiteCurrencyUse
{
    /// <summary>Whether something of the site is worth money in another currency than <paramref name="currency"/> (ISO 4217).</summary>
    Task<bool> IsValuedInAnotherAsync(Guid siteId, string currency, CancellationToken cancellationToken);
}
