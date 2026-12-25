using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Domain;

/// <summary>How a person explains a continuity gap: the reason code and what happened.</summary>
public sealed record GapExplanation(string Reason, string? Comment);

/// <summary>
/// Why a continuity gap is settled (US-P2-FO-08 AC1, ADR-0037 §7). A data-entry error is not settled by hand: the entry
/// is corrected (ADR-0037 §1), continuity runs again and the flag closes as re-evaluated.
/// </summary>
public static class SettlementReasons
{
    public const string DataEntryError = "data_entry_error";
    public const string MeterReplaced = "meter_replaced";
    public const string MeterReset = "meter_reset";
    public const string MaintenanceRun = "maintenance_run";
    public const string Towing = "towing";
    public const string Unexplained = "unexplained";

    public static IReadOnlyList<string> All { get; } = [DataEntryError, MeterReplaced, MeterReset, MaintenanceRun, Towing, Unexplained];

    /// <summary>The prefix of a settled flag's close reason (<c>settled:meter_replaced</c>): its key is never raised again.</summary>
    public const string ClosePrefix = "settled:";
}

/// <summary>Why a settlement is refused (ADR-0037 §7).</summary>
public static class SettlementErrors
{
    public const int CommentMax = 500;

    public static readonly Error NotSettleable = Error.BusinessRule("integrity.not_settleable", "Only an open continuity gap (RULE-FO-01) is settled with a reason.");

    public static readonly Error ReasonInvalid = Error.Validation(
        "integrity.settlement_reason_invalid", $"The reason is one of: {string.Join(", ", SettlementReasons.All)}.");

    public static readonly Error CorrectTheEntry = Error.BusinessRule(
        "integrity.correct_the_entry", "A data-entry error is settled by correcting the entry: the gap closes when continuity holds again.");

    public static readonly Error CommentRequired = Error.Validation("integrity.settlement_comment_required", "Say what happened, in at most 500 characters.");

    public static readonly Error AlreadyProposed = Error.Conflict("integrity.settlement_pending", "A settlement of this gap is already waiting for a second approval.");

    public static readonly Error NothingProposed = Error.Conflict("integrity.no_settlement_pending", "No settlement of this gap is waiting for approval.");

    public static readonly Error OwnProposal = Error.Forbidden("integrity.sod_own_settlement", "Another person approves the settlement you proposed.");

    public static readonly Error OwnGap = Error.Forbidden("integrity.sod_own_gap", "You signed one of the entries of this gap: another person settles it.");

    /// <summary>Why the explanation cannot settle a gap, or null when it can; <paramref name="said"/> is its comment, trimmed.</summary>
    public static Error? Refusal(GapExplanation explanation, out string said)
    {
        ArgumentNullException.ThrowIfNull(explanation);
        said = explanation.Comment?.Trim() ?? string.Empty;
        if (!SettlementReasons.All.Contains(explanation.Reason, StringComparer.Ordinal))
        {
            return ReasonInvalid;
        }

        if (explanation.Reason == SettlementReasons.DataEntryError)
        {
            return CorrectTheEntry;
        }

        return said.Length is 0 or > CommentMax ? CommentRequired : null;
    }
}
