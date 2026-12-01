
namespace Karry.Modules.Sync.Domain;

public enum UploadOutcome
{
    /// <summary>Stored now.</summary>
    Accepted,

    /// <summary>Already stored (a batch sent again after a lost answer): the tablet marks it sent.</summary>
    Duplicate,

    /// <summary>
    /// Refused; <see cref="UploadDecision.Code"/> says why. A retryable rejection is not stored and the tablet sends the
    /// command again; a final one from its handler or the evidence check is kept with its code and takes its place in
    /// the sequence (<see cref="UploadDecision.Kept"/>), so the tablet's later commands are not blocked behind it.
    /// </summary>
    Rejected,

    /// <summary>Stored now and flagged for review (<see cref="UploadDecision.Flags"/>); final, the tablet marks it sent.</summary>
    Conflict,

    /// <summary>
    /// Kept, waiting for an earlier number (ADR-0031 §4): the server has it, so the tablet does not send it again, but
    /// keeps its evidence until the final answer comes through the status pull.
    /// </summary>
    Waiting,
}

/// <summary>
/// A command as far as the decision needs it. <see cref="Index"/> is its place in the batch, or -1 for a command that
/// was already waiting from an earlier upload.
/// </summary>
public sealed record UploadCandidate(CommandId Id, long Sequence, bool SignatureValid, int Index = -1);

/// <summary>
/// The decisions of a batch, in its order, and what follows from them: the device's last sequence, the numbers the
/// tablet must send again (<see cref="MissingSequences"/>), the batch's commands to keep as waiting
/// (<see cref="Held"/>), and the outcomes of earlier waiting commands handled now (<see cref="Promoted"/>).
/// </summary>
public sealed record UploadPlan(
    IReadOnlyList<UploadDecision> Decisions, long LastSequence, IReadOnlyList<long> MissingSequences, IReadOnlyList<UploadCandidate> Held,
    IReadOnlyList<UploadDecision> Promoted);

/// <summary>
/// What happened to one command. A rejection is <see cref="Retryable"/> when sending the same command later can
/// succeed (a missing earlier command, a type the server learns in an update, a handler failure).
/// </summary>
public sealed record UploadDecision(CommandId Id, UploadOutcome Outcome, string? Code, bool Retryable = false, IReadOnlyList<string>? Flags = null, bool Kept = false)
{
    public static UploadDecision Accepted(CommandId id) => new(id, UploadOutcome.Accepted, null);

    public static UploadDecision Rejected(CommandId id, string code, bool retryable) => new(id, UploadOutcome.Rejected, code, retryable);

    /// <summary>A final rejection kept with its code in the device's sequence (ADR-0031 §3).</summary>
    public static UploadDecision RejectedAndKept(CommandId id, string code) => new(id, UploadOutcome.Rejected, code, Kept: true);

    /// <summary>Stored in the device's sequence (accepted, flagged, or a kept final rejection): the next number is due.</summary>
    public bool Stored => Outcome is UploadOutcome.Accepted or UploadOutcome.Conflict || Kept;
}
