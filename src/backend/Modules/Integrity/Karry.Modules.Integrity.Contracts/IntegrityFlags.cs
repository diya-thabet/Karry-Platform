using System.Data.Common;

namespace Karry.Modules.Integrity.Contracts;

/// <summary>What a flag is about, or is linked to: an entity of the owning module (<c>shift_entry</c>, <c>meter</c>, <c>device</c> …).</summary>
public sealed record FlagSubject(string Type, Guid Id);

/// <summary>
/// One thing a rule found about a subject (ADR-0036 §3). <see cref="Key"/> tells findings of the same rule and subject
/// apart (for continuity: the two segments of a gap); <see cref="Related"/> are the other entities involved;
/// <see cref="Evidence"/> are links to what shows it (photos as <c>sha256:</c> references); <see cref="Details"/> are the
/// values the explanation names (the two meter values, the skew in minutes …).
/// </summary>
public sealed record Finding(string Key, IReadOnlyList<FlagSubject> Related, IReadOnlyList<string> Evidence, IReadOnlyDictionary<string, string> Details)
{
    /// <summary>The site the finding belongs to, when it is not the subject's (a meter that moved between its two segments).</summary>
    public Guid? SiteId { get; init; }
}

/// <summary>
/// Everything one rule finds now about one subject; <see cref="SiteId"/> is the subject's site (null: the company's), for
/// the findings that name none.
/// </summary>
public sealed record RuleFindings(FlagSubject Subject, string Rule, Guid? SiteId, IReadOnlyList<Finding> Findings);

/// <summary>A rule's settings in the current company: switched on, and its thresholds by name (ADR-0036 §1).</summary>
public sealed record RuleSettings(string Rule, bool Enabled, IReadOnlyDictionary<string, decimal> Thresholds);

/// <summary>
/// How modules raise and close integrity flags (ADR-0036 §3), in their own transaction so a fact and its flags commit
/// together. <c>SyncAsync</c> gives every finding that holds now for a subject and rule: missing flags are opened, open
/// flags no longer found are closed with the reason <c>re-evaluated</c>; a key a person settled is never raised again
/// (ADR-0037 §7). A switched-off rule opens nothing.
/// </summary>
public interface IIntegrityFlags
{
    Task<RuleSettings> SettingsAsync(string rule, CancellationToken cancellationToken);

    Task SyncAsync(DbConnection connection, DbTransaction transaction, RuleFindings found, CancellationToken cancellationToken);
}

/// <summary>
/// Who took part in what a flag is linked to (ADR-0037 §7): the owning module answers whether a person produced one of
/// the related entities (for a continuity gap: signed one of its two segments). A person never settles
/// a gap they took part in.
/// </summary>
public interface IFlagParticipants
{
    Task<bool> TookPartAsync(Guid person, IReadOnlyList<FlagSubject> related, CancellationToken cancellationToken);
}

/// <summary>The rule codes of the detection catalogue that P2.7 implements (detection-rules.md).</summary>
public static class IntegrityRules
{
    public const string Continuity = "RULE-FO-01";
    public const string Delta = "RULE-FO-02";
    public const string ClockSkew = "RULE-FO-03";
    public const string Geofence = "RULE-FO-04";
    public const string PhotoWithoutCapture = "RULE-FO-05";
    public const string PhotoReused = "RULE-FO-06";
    public const string RevokedDevice = "RULE-FO-07";

    /// <summary>A segment still open some time after its shift ended (US-P2-VER-08 AC2, ADR-0038 §5).</summary>
    public const string MissingEnd = "RULE-FO-08";

    /// <summary>A ticket's empty weighing far from the truck's registered tare (US-P3-WB-04).</summary>
    public const string TareDeviation = "RULE-WB-01";

    /// <summary>A ticket's net above the truck's legal payload (US-P3-WB-04).</summary>
    public const string OverPayload = "RULE-WB-02";

    /// <summary>The same truck leaves with goods again sooner than it can turn around (US-P3-WB-04).</summary>
    public const string QuickReturn = "RULE-WB-03";

    /// <summary>A ticket made while the site was not working (US-P3-WB-04).</summary>
    public const string OutOfHours = "RULE-WB-04";

    /// <summary>A typed weight whose indicator photo was not taken with the desk's camera (US-P3-WB-04).</summary>
    public const string WeightWithoutCapture = "RULE-WB-05";

    /// <summary>A weighmaster whose reversal rate is far above the site's usual (US-P3-WB-02 AC3, US-P3-WB-04).</summary>
    public const string ReversalRate = "RULE-WB-06";

    /// <summary>A blocked customer served on an override (US-P3-WB-04).</summary>
    public const string BlockedCustomerOverride = "RULE-WB-07";

    /// <summary>A truck created at the desk for an unknown plate, open until someone verifies it (US-P3-SAL-04 AC2, P3.2).</summary>
    public const string UnverifiedTruck = "RULE-WB-09";

    /// <summary>A delivery whose note differs from what the dips measure by more than the tolerance (US-P3-FUEL-02).</summary>
    public const string DeliveryVariance = "RULE-FUEL-01";

    /// <summary>A refuel of more litres than the machine's own tank holds, beyond the margin (US-P3-FUEL-03).</summary>
    public const string DispenseOverTank = "RULE-FUEL-02";

    /// <summary>A refuel whose meter reading does not fit the machine's shift entries (US-P3-FUEL-03).</summary>
    public const string RefuelMeterMismatch = "RULE-FUEL-03";

    /// <summary>A refuel of a machine whose meter has barely moved since its last refuel (US-P3-FUEL-03).</summary>
    public const string NoUsageSinceLastRefuel = "RULE-FUEL-06";

    /// <summary>A refuel made while the site was not working (US-P3-FUEL-03).</summary>
    public const string RefuelOutOfHours = "RULE-FUEL-07";

    /// <summary>Several small refuels of the same machine in a short time (US-P3-FUEL-03).</summary>
    public const string FrequentSmallRefuels = "RULE-FUEL-08";

    /// <summary>A storage whose opening + deliveries − dispenses − closing dip is off by more than the tolerance and the dipstick (US-P3-FUEL-04 AC3).</summary>
    public const string TankVariance = "RULE-FUEL-04";

    /// <summary>A refuel that makes the machine burn far above its usual rate (US-P3-FUEL-07 AC2).</summary>
    public const string FuelConsumption = "RULE-FUEL-05";

    /// <summary>A fact signed by someone who may not sign on the site's tablets (threat R-13).</summary>
    public const string UnknownSigner = "RULE-FO-09";

    /// <summary>A start without a recent pre-start checklist where the machine type requires one (threat R-14).</summary>
    public const string MissingChecklist = "RULE-FO-10";

    /// <summary>A continuity gap settled as unexplained, or left unsettled beyond 48 h (US-P2-FO-08 AC2, ADR-0037 §7).</summary>
    public const string FraudSuspected = "RULE-FO-11";
}
