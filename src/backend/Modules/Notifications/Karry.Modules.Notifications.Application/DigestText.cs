using System.Globalization;
using System.Text;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.Notifications.Application;

/// <summary>What one person's digest of a site and day says: its review counts (null: none to show) and their notices, counted by kind.</summary>
public sealed record SiteDigest(SiteSummary Site, DateOnly Day, ReviewCounts? Counts, IReadOnlyList<(string Type, int Count)> Notices);

/// <summary>The words of a digest: counts and links, in French then English.</summary>
public static class DigestText
{
    /// <summary>The fixed words of one language, and its name for each notice type.</summary>
    private sealed record Words(
        string DigestOf, string For, string Pending, string Overdue, string Corrected, string OpenReview, string OpenCentre, IReadOnlyDictionary<string, string> Notices);

    private static readonly Dictionary<string, string> French = new(StringComparer.Ordinal)
    {
        ["review.escalated"] = "Contrôles en retard qui vous sont remontés",
        ["integrity.fraud_suspected"] = "Soupçons de fraude",
        ["integrity.missing_end"] = "Fins de poste manquantes",
        ["fuel.tank_variance"] = "Écarts de stock de carburant",
        ["maintenance.part_to_order"] = "Pièces à commander",
        ["maintenance.order_overdue"] = "Commandes de pièces en retard",
        ["maintenance.work_to_verify"] = "Travaux à vérifier",
        ["maintenance.service_due"] = "Entretiens à approuver",
        ["maintenance.breakdown_reported"] = "Pannes signalées",
    };

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["review.escalated"] = "Overdue reviews escalated to you",
        ["integrity.fraud_suspected"] = "Fraud suspicions",
        ["integrity.missing_end"] = "Missing shift ends",
        ["fuel.tank_variance"] = "Fuel stock variances",
        ["maintenance.part_to_order"] = "Parts to order",
        ["maintenance.order_overdue"] = "Overdue part orders",
        ["maintenance.work_to_verify"] = "Work to verify",
        ["maintenance.service_due"] = "Services to approve",
        ["maintenance.breakdown_reported"] = "Breakdowns reported",
    };

    private static readonly Words InFrench = new(
        "Résumé du", "pour", "Saisies à contrôler", "Dont en retard", "Corrigées depuis hier 07:00", "Ouvrir le contrôle", "Toutes vos notifications", French);

    private static readonly Words InEnglish = new(
        "Digest of", "for", "Entries to review", "Of which overdue", "Corrected since yesterday 07:00", "Open the review queue", "All your notifications", English);

    public static string Subject(SiteDigest digest)
    {
        ArgumentNullException.ThrowIfNull(digest);
        return $"Karry · {digest.Site.Code} · {Date(digest)}";
    }

    public static string Of(SiteDigest digest, Uri portal)
    {
        ArgumentNullException.ThrowIfNull(digest);
        var text = new StringBuilder();
        Section(text, digest, InFrench, portal);
        text.AppendLine().AppendLine("---").AppendLine();
        Section(text, digest, InEnglish, portal);
        return text.ToString().TrimEnd();
    }

    private static string Date(SiteDigest digest) => digest.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void Section(StringBuilder text, SiteDigest digest, Words words, Uri portal)
    {
        text.AppendLine(CultureInfo.InvariantCulture, $"{words.DigestOf} {Date(digest)} {words.For} {digest.Site.Code} · {digest.Site.Name}").AppendLine();
        if (digest.Counts is { } counts)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {words.Pending} : {counts.Pending}");
            text.AppendLine(CultureInfo.InvariantCulture, $"- {words.Overdue} : {counts.Overdue}");
            text.AppendLine(CultureInfo.InvariantCulture, $"- {words.Corrected} : {counts.Corrected}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{words.OpenReview} : {new Uri(portal, "/review")}").AppendLine();
        }

        if (digest.Notices.Count > 0)
        {
            foreach (var (type, count) in digest.Notices)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {words.Notices.GetValueOrDefault(type, type)} : {count}");
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"{words.OpenCentre} : {new Uri(portal, "/notifications")}");
        }
    }
}
