namespace Karry.SharedKernel.Entitlements;

/// <summary>
/// What usage meters count (US-P1-BIL-04): each module that owns a counted thing reports it (<c>IUsageSource</c>), a
/// daily snapshot keeps one value per tenant, metric and day. Field users are never counted (unlimited on every plan).
/// </summary>
public static class Metrics
{
    /// <summary>Office users who are invited or active (an open invitation holds a seat); not field users.</summary>
    public const string OfficeUsers = "office-users";

    public const string Sites = "sites";

    public const string Assets = "assets";

    public const string StorageBytes = "storage-bytes";

    /// <summary>SMS and WhatsApp messages sent this month.</summary>
    public const string Messages = "messages";

    public static IReadOnlyList<string> All { get; } = [OfficeUsers, Sites, Assets, StorageBytes, Messages];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);

    /// <summary>The plan limit a metric is held against (its tenant-wide total), or null when nothing limits it.</summary>
    public static string? LimitOf(string metric) => metric switch
    {
        OfficeUsers => Limits.OfficeUsers,
        Assets => Limits.AssetsPerSite,
        Messages => Limits.MessagesPerMonth,
        _ => null,
    };
}
