namespace Karry.Modules.Verification.Domain;

/// <summary>Where a review item stands (ADR-0037 §2); escalation is a mark on a pending item, not a state.</summary>
public static class ReviewStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Corrected = "corrected";
    public const string AwaitingSecond = "awaiting_second";

    public static IReadOnlyList<string> All { get; } = [Pending, Approved, Rejected, Corrected, AwaitingSecond];
}

/// <summary>
/// How urgently an item needs a look (ADR-0038 §1): escalated for waiting past its due time, then flagged by a rule, then
/// the rest. The queue sorts by it, highest first, then oldest first.
/// </summary>
public static class ReviewRisk
{
    public const int None = 0;
    public const int Flagged = 1;
    public const int Overdue = 2;
}

/// <summary>What a reviewer did on an item (ADR-0037 §2).</summary>
public static class ReviewActionKinds
{
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Correct = "correct";
    public const string SecondApprove = "second_approve";
    public const string AutoApprove = "auto_approve";
    public const string Escalate = "escalate";

    public static IReadOnlyList<string> All { get; } = [Approve, Reject, Correct, SecondApprove, AutoApprove, Escalate];
}

/// <summary>Why an entry is rejected (US-P2-VER-03 AC1); the comment says the rest.</summary>
public static class RejectionReasons
{
    public const string WrongReading = "wrong_reading";
    public const string PhotoUnreadable = "photo_unreadable";
    public const string WrongMachine = "wrong_machine";
    public const string WrongShift = "wrong_shift";
    public const string Duplicate = "duplicate";
    public const string Other = "other";

    public static IReadOnlyList<string> All { get; } = [WrongReading, PhotoUnreadable, WrongMachine, WrongShift, Duplicate, Other];
}
