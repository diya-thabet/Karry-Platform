namespace Karry.Modules.Organization.Contracts;

/// <summary>The days a site works, for other modules: those with a shift in its pattern, non-working days left out.</summary>
public interface IWorkingDays
{
    /// <summary>How many of the dates from <paramref name="from"/> to <paramref name="to"/>, both included, have a shift.</summary>
    Task<int> CountAsync(Guid siteId, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}
