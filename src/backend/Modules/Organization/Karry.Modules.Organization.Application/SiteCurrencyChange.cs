using Karry.Modules.Organization.Contracts;
using Karry.Modules.Organization.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Organization.Application;

/// <summary>
/// Whether a site may change to another currency (ADR-0060 §14): not while other modules keep something of it that is
/// worth money in the currency it has. A site without its own currency uses the company's.
/// </summary>
public sealed class SiteCurrencyChange(ITenantDirectory tenants, IEnumerable<ISiteCurrencyUse> uses)
{
    public static readonly Error InUse = Error.Conflict(
        "organization.site_currency_in_use", "This site has stock, or goods on the road, valued in its present currency. Empty its stores and finish its transfers before you change the currency.");

    /// <summary>Why <paramref name="site"/> may not get the currency <paramref name="next"/> (null: the company's); null when it may.</summary>
    public async Task<Error?> RefusalAsync(Site site, string? next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (site.Currency == next)
        {
            return null;
        }

        var company = await tenants.FindAsync(site.TenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The company of the site is not known.");
        var becomes = next ?? company.Currency;
        return becomes != (site.Currency ?? company.Currency) && await InUseAsync(site, becomes, cancellationToken).ConfigureAwait(false) ? InUse : null;
    }

    private async Task<bool> InUseAsync(Site site, string becomes, CancellationToken cancellationToken)
    {
        foreach (var use in uses)
        {
            if (await use.IsValuedInAnotherAsync(site.Id.Value, becomes, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }
}
