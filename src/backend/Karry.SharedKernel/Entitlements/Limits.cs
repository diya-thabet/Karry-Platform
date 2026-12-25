namespace Karry.SharedKernel.Entitlements;

/// <summary>
/// Codes of the limits a plan sets (ADR-0023). A limit missing from a plan means unlimited. Usage metrics with the
/// same code are counted daily and checked when an item is created (soft limits with a 10 % grace margin).
/// </summary>
public static class Limits
{
    /// <summary>Active office users of the tenant (field users are unlimited on every plan).</summary>
    public const string OfficeUsers = "office-users";

    /// <summary>Assets included per site; the plan price is per site, so the tenant's limit is this × its sites.</summary>
    public const string AssetsPerSite = "assets-per-site";

    /// <summary>Edge agents included per site.</summary>
    public const string EdgeAgentsPerSite = "edge-agents-per-site";

    /// <summary>Years of data retention.</summary>
    public const string RetentionYears = "retention-years";

    /// <summary>SMS and WhatsApp messages sent for the company in a month (ADR-0049); beyond it, alerts go by e-mail.</summary>
    public const string MessagesPerMonth = "messages-per-month";

    public static IReadOnlyList<string> All { get; } = [OfficeUsers, AssetsPerSite, EdgeAgentsPerSite, RetentionYears, MessagesPerMonth];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);
}
