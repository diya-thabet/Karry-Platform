namespace Karry.Modules.Notifications.Domain;

/// <summary>How a notice reaches a person (ADR-0039 §2): in the apps, in the daily e-mail digest, by Web Push.</summary>
public static class NoticeChannels
{
    /// <summary>The notification centre and the tablet: always on, it is where every notice is kept.</summary>
    public const string InApp = "in_app";

    public const string Digest = "digest";

    public const string Push = "push";

    /// <summary>A message to the person's phone, for critical alerts (ADR-0049).</summary>
    public const string WhatsApp = "whatsapp";

    public const string Sms = "sms";

    /// <summary>The channels a person may turn off for themselves; the in-app centre is never off.</summary>
    public static IReadOnlyList<string> Optional { get; } = [Digest, Push, WhatsApp, Sms];
}

/// <summary>
/// Who hears of a notice type (ADR-0039 §2): the person it names, holders of roles on its site, or across the company;
/// by which channels; and the only parameters its notices may carry (§6): identifiers and codes every reader of the
/// audience may see, never a value, a price, a note or a person's data.
/// </summary>
public sealed record AudienceRule(bool Person, bool NoticeRole, IReadOnlyList<string> SiteRoles, IReadOnlyList<string> CompanyRoles)
{
    public IReadOnlyList<string> Channels { get; init; } = [NoticeChannels.InApp];

    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>Shown on the site's tablets (the pull's <c>notices</c>): its push goes to the site's tablets, not a browser.</summary>
    public bool Tablet { get; init; }

    /// <summary>E-mailed on its own as the notice is made, for a company-wide notice no site's digest would carry.</summary>
    public bool Mailed { get; init; }
}

/// <summary>The default rules of Phase 2 (ADR-0039 §2), reviewed as code; a company may switch one off.</summary>
public static partial class NoticeRules
{
    /// <summary>The longest parameter value kept (an identifier, a code, a timestamp or a short list of codes).</summary>
    public const int MaxParameterLength = 200;

    private static readonly Dictionary<string, AudienceRule> Rules = new(StringComparer.Ordinal)
    {
        ["review.rejected"] = new(Person: true, NoticeRole: false, [], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push],
            Parameters = ["reasonCode", "entryId"],
            Tablet = true,
        },
        ["review.escalated"] = new(Person: false, NoticeRole: true, [], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Digest],
            Parameters = ["dueAt", "entryId"],
        },
        ["asset.unsafe"] = new(Person: false, NoticeRole: false, ["site-manager", "maintenance-planner"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.WhatsApp, NoticeChannels.Sms],
            Parameters = ["assetId", "items"],
        },
        ["integrity.fraud_suspected"] = new(Person: false, NoticeRole: false, [], ["executive", "tenant-admin"])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Digest, NoticeChannels.WhatsApp, NoticeChannels.Sms],
            Parameters = ["flagId", "subjectType", "subjectId"],
        },
        ["integrity.missing_end"] = new(Person: false, NoticeRole: false, ["site-manager"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Digest],
            Parameters = ["flagId", "subjectType", "subjectId"],
        },
        ["fuel.tank_variance"] = new(Person: false, NoticeRole: false, ["site-manager"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Digest, NoticeChannels.WhatsApp, NoticeChannels.Sms],
            Parameters = ["flagId", "subjectType", "subjectId"],
        },
        ["maintenance.part_to_order"] = new(Person: false, NoticeRole: false, ["maintenance-planner", "storekeeper"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.Digest],
            Parameters = ["alertId", "assetCode", "orderBy"],
        },
        ["maintenance.order_overdue"] = new(Person: false, NoticeRole: false, ["site-manager"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.Digest],
            Parameters = ["alertId", "assetCode", "orderBy"],
        },
        ["maintenance.work_scheduled"] = new(Person: true, NoticeRole: false, [], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push],
            Parameters = ["workOrderId", "number", "assetCode"],
        },
        ["maintenance.breakdown_reported"] = new(Person: false, NoticeRole: false, ["site-manager", "maintenance-planner"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.Digest],
            Parameters = ["workOrderId", "number", "assetCode"],
        },
        ["maintenance.service_due"] = new(Person: false, NoticeRole: false, ["maintenance-planner"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.Digest],
            Parameters = ["workOrderId", "number", "assetCode"],
        },
        ["maintenance.work_to_verify"] = new(Person: false, NoticeRole: false, ["maintenance-planner", "site-manager"], [])
        {
            Channels = [NoticeChannels.InApp, NoticeChannels.Push, NoticeChannels.Digest],
            Parameters = ["workOrderId", "number", "assetCode"],
        },
        ["notifications.messages_blocked"] = new(Person: false, NoticeRole: false, [], ["tenant-admin"])
        {
            Parameters = ["reason"],
        },
        ["report.monthly"] = new(Person: false, NoticeRole: false, [], ["executive", "tenant-admin"])
        {
            Parameters = ["month"],
            Mailed = true,
        },
    };

    /// <summary>Every notice type with a rule, in a stable order.</summary>
    public static IReadOnlyList<string> Types { get; } = [.. Rules.Keys];

    /// <summary>The rule of a notice type, or null for a type nobody hears of.</summary>
    public static AudienceRule? For(string type) => Rules.GetValueOrDefault(type);

    /// <summary>
    /// What a notice may carry (ADR-0039 §6, TC-P2-NOT-004): only the parameters its rule names, and only when the
    /// value is an identifier or a code (letters, digits and <c>_ . : , + -</c>, at most 200 characters). Anything
    /// else (a reading, a price, a note, a name) is dropped before the notice is stored, whatever the producer sent.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Mask(AudienceRule rule, IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(parameters);
        return parameters
            .Where(p => rule.Parameters.Contains(p.Key, StringComparer.Ordinal) && p.Value.Length <= MaxParameterLength && SafeValue().IsMatch(p.Value))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9_.:,+\-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SafeValue();
}
