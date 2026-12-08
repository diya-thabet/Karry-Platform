namespace Karry.Modules.Organization.Contracts;

/// <summary>
/// Whether a site was working at an instant, from its shift patterns, non-working days and time zone (ADR-0034 §2), so
/// a record that arrives late is judged like one on time. Read in the caller's unit of work (RLS).
/// </summary>
public interface ISiteHours
{
    /// <summary>
    /// True when a shift runs at <paramref name="instant"/>, or starts or ends within <paramref name="margin"/> of it;
    /// null when nothing says: no such site, or no shift pattern in force.
    /// </summary>
    Task<bool?> OpenAtAsync(Guid siteId, DateTimeOffset instant, TimeSpan margin, CancellationToken cancellationToken);
}
