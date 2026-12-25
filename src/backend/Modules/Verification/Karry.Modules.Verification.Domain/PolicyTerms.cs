using Karry.SharedKernel.Results;

namespace Karry.Modules.Verification.Domain;

/// <summary>
/// The rules a company reviews one record type by (US-P2-VER-05, ADR-0037 §5): auto-approval of unflagged records, the
/// four-eyes thresholds of a correction, the SLA and who an overdue item escalates to.
/// </summary>
public sealed record PolicyTerms
{
    public required bool AutoApprove { get; init; }

    public required decimal FourEyesHours { get; init; }

    public required decimal FourEyesShare { get; init; }

    public required int SlaHours { get; init; }

    public required string EscalateTo { get; init; }

    /// <summary>What a company reviews by until it publishes its own version (version 0).</summary>
    public static PolicyTerms Defaults { get; } = new() { AutoApprove = false, FourEyesHours = 2m, FourEyesShare = 0.05m, SlaHours = 24, EscalateTo = "site-manager" };

    /// <summary>The roles an overdue item may escalate to.</summary>
    public static IReadOnlyList<string> EscalationRoles { get; } = ["site-manager", "tenant-admin", "executive"];

    /// <summary>The first thing wrong with the terms, or null.</summary>
    public Error? Check()
    {
        if (FourEyesHours is < 0m or > 24m || decimal.Round(FourEyesHours, 1) != FourEyesHours)
        {
            return ReviewPolicyRules.Invalid("fourEyesHours", "0 to 24 hours, one decimal");
        }

        if (FourEyesShare is < 0m or > 1m || decimal.Round(FourEyesShare, 2) != FourEyesShare)
        {
            return ReviewPolicyRules.Invalid("fourEyesShare", "0 to 1, two decimals");
        }

        if (SlaHours is < 1 or > 168)
        {
            return ReviewPolicyRules.Invalid("slaHours", "1 to 168 hours");
        }

        return EscalationRoles.Contains(EscalateTo) ? null : ReviewPolicyRules.Invalid("escalateTo", string.Join(", ", EscalationRoles));
    }
}

public static class ReviewPolicyRules
{
    public static readonly Error Backdated = Error.Validation("verification.policy_backdated", "A policy takes effect now or later, never in the past.");

    public static readonly Error UnknownRecordType = Error.NotFound("verification.record_type_unknown", "No such record type to review.");

    public static Error Invalid(string field, string expected) => Error.Validation("verification.policy_invalid", $"{field}: {expected}.");
}
