using Karry.SharedKernel.Results;

namespace Karry.Modules.Verification.Domain;

/// <summary>What a decision may not do (ADR-0037 §2, §4).</summary>
public static class ReviewRules
{
    /// <summary>What was written, trimmed, when it has <see cref="CommentMinLength"/> to <see cref="CommentMaxLength"/> characters.</summary>
    public static Result<string> Comment(string? written)
    {
        var text = written?.Trim() ?? string.Empty;
        return text.Length is < CommentMinLength or > CommentMaxLength ? CommentInvalid : text;
    }

    public static readonly Error NotCorrectable = Error.Validation("verification.not_correctable", "This kind of record is not corrected here.");

    public static readonly Error NoSecondApproval = Error.Conflict("verification.no_second_approval", "This entry is not waiting for a second approval.");

    /// <summary>The person who corrected an entry does not approve their own correction (US-P2-VER-04 AC3, TC-P2-VER-003).</summary>
    public static readonly Error OwnCorrection = Error.Forbidden("verification.sod_own_correction", "Another person approves your correction.");

    /// <summary>How many entries one bulk approval may hold.</summary>
    public const int BulkMax = 100;

    public static readonly Error BulkSize = Error.Validation("verification.bulk_size", $"Approve 1 to {BulkMax} different entries at once.");

    /// <summary>A bulk approval takes entries without flags only (US-P2-VER-02 AC1, TC-P2-VER-002).</summary>
    public static Error BulkFlagged(IEnumerable<Guid> items) =>
        Error.Validation("verification.bulk_flagged", $"Entries with flags are approved one by one: {string.Join(", ", items)}.");

    public const int CommentMinLength = 10;
    public const int CommentMaxLength = 500;

    public static readonly Error NotPending = Error.Conflict("verification.item_decided", "This entry was already decided.");

    public static readonly Error ReasonInvalid = Error.Validation("verification.reason_invalid", "Choose why the entry is rejected.");

    public static readonly Error CommentInvalid =
        Error.Validation("verification.comment_invalid", $"Write {CommentMinLength} to {CommentMaxLength} characters about what is wrong.");

    /// <summary>Approving or rejecting one's own entry (US-P2-VER-02 AC3).</summary>
    public static readonly Error OwnRecord = Error.Forbidden("verification.sod_own_record", "You cannot decide on an entry you made.");

    /// <summary>Deciding on a machine one operated in the time the entry covers (US-P2-VER-02 AC3).</summary>
    public static readonly Error OperatedAsset = Error.Forbidden("verification.sod_operated_asset", "You operated this machine during this entry: another controller decides.");
}
