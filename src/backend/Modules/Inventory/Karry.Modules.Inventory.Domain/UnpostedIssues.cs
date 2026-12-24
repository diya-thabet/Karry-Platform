using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public enum UnpostedIssueStatus
{
    Open = 1,

    /// <summary>The stock was put right and the issue posted.</summary>
    Posted = 2,

    /// <summary>Someone said why it will not be posted.</summary>
    Closed = 3,
}

/// <summary>Where the parts of one signed line really came from, when the person who settles it finds that out: its place in the issue, and the bin, lot or pieces.</summary>
public sealed record IssueCorrection
{
    /// <summary>The signed line's place in the issue, from 0.</summary>
    public int Line { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string>? Serials { get; init; }
}

[EventType("inventory.unposted_issue_opened.v1")]
[AuditSubject("signed_issue", nameof(SignedIssueId))]
public sealed record UnpostedIssueOpened(Guid SignedIssueId, Guid WarehouseId, string Code) : DomainEvent;

[EventType("inventory.unposted_issue_posted.v1")]
[AuditSubject("signed_issue", nameof(SignedIssueId))]
public sealed record UnpostedIssuePosted(Guid SignedIssueId, Guid WarehouseId, IReadOnlyList<IssueCorrection> Corrections, string? Actor) : DomainEvent;

[EventType("inventory.unposted_issue_closed.v1")]
[AuditSubject("signed_issue", nameof(SignedIssueId))]
public sealed record UnpostedIssueClosed(Guid SignedIssueId, Guid WarehouseId, string Reason, string? Actor) : DomainEvent;

/// <summary>
/// A signed issue the stock could not post (ADR-0059 §4, §5): settled once by a person, who posts it when the stock has
/// been put right, or closes it with a reason. Its identifier is the signed issue's. Tenant-owned (RLS).
/// </summary>
public sealed class UnpostedIssue : AggregateRoot<SignedIssueId>, ITenantOwned
{
    public const int CodeMaxLength = 80;

    public const int ReasonMaxLength = 500;

    public static readonly Error NotFound = Error.NotFound("inventory.unposted_issue_not_found", "No such unposted issue in this store.");

    public static readonly Error NotOpen = Error.Conflict("inventory.unposted_issue_not_open", "This unposted issue has already been settled.");

    public static readonly Error ClosedBySigner = Error.Forbidden("inventory.unposted_issue_signer", "An unposted issue is closed by someone who did not sign the issue.");

    public static readonly Error ReasonInvalid = Error.Validation("inventory.unposted_issue_reason_invalid", "Give the reason, in at most 500 characters.");

    public static readonly Error CorrectionInvalid = Error.Validation("inventory.unposted_issue_correction_invalid", "Correct lines of this issue, each once.");

    public static readonly Error Forbidden = Error.Forbidden("inventory.unposted_issue_forbidden", "You do not close the unposted issues of this store.");

    private UnpostedIssue(SignedIssueId id)
        : base(id)
    {
    }

    // EF Core
    private UnpostedIssue()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>Why it was not posted: the code the portal shows for the same refusal.</summary>
    public string Code { get; private set; } = null!;

    public UnpostedIssueStatus Status { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public string? SettledBy { get; private set; }

    /// <summary>What was found out of where the parts came from; the signed lines stay as they are.</summary>
    public IReadOnlyList<IssueCorrection> Corrections { get; private set; } = [];

    public string? ClosedFor { get; private set; }

    public static UnpostedIssue Open(SignedIssue issue, string code)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var unposted = new UnpostedIssue(issue.Id)
        {
            TenantId = issue.TenantId,
            WarehouseId = issue.WarehouseId,
            Code = code,
            Status = UnpostedIssueStatus.Open,
            OpenedAt = issue.ReceivedAt,
        };
        unposted.Raise(new UnpostedIssueOpened(issue.Id.Value, issue.WarehouseId.Value, code) { OccurredAt = issue.ReceivedAt });
        return unposted;
    }

    /// <summary>The signed lines with what was found out of where they came from.</summary>
    public static Result<IReadOnlyList<IssueLineInput>> Corrected(IReadOnlyList<IssueLineInput> asSigned, IReadOnlyList<IssueCorrection> corrections)
    {
        ArgumentNullException.ThrowIfNull(asSigned);
        ArgumentNullException.ThrowIfNull(corrections);
        // A list sent as JSON may hold null; a line given twice leaves fewer lines than corrections.
        var lines = corrections.Select(one => one?.Line ?? -1).Where(line => line >= 0 && line < asSigned.Count).Distinct().Count();
        if (lines != corrections.Count)
        {
            return CorrectionInvalid;
        }

        var byLine = corrections.ToDictionary(one => one.Line);
        return Result.Success<IReadOnlyList<IssueLineInput>>(
            [.. asSigned.Select((line, at) => byLine.TryGetValue(at, out var right) ? line with { BinId = right.BinId, Lot = right.Lot, Serials = right.Serials } : line)]);
    }

    /// <summary>The issue it is about is posted; the posting is the caller's.</summary>
    public Result<bool> Post(TimeProvider clock, IReadOnlyList<IssueCorrection> corrections, string? actor)
    {
        var settled = Settle(clock, UnpostedIssueStatus.Posted, actor);
        if (!settled.IsSuccess)
        {
            return settled.Error;
        }

        Corrections = corrections;
        Raise(new UnpostedIssuePosted(Id.Value, WarehouseId.Value, corrections, actor) { OccurredAt = settled.Value });
        return true;
    }

    public Result<bool> Close(TimeProvider clock, string? reason, string? actor)
    {
        if (reason?.Trim() is not { Length: > 0 and <= ReasonMaxLength } why)
        {
            return ReasonInvalid;
        }

        var settled = Settle(clock, UnpostedIssueStatus.Closed, actor);
        if (!settled.IsSuccess)
        {
            return settled.Error;
        }

        ClosedFor = why;
        Raise(new UnpostedIssueClosed(Id.Value, WarehouseId.Value, why, actor) { OccurredAt = settled.Value });
        return true;
    }

    private Result<DateTimeOffset> Settle(TimeProvider clock, UnpostedIssueStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != UnpostedIssueStatus.Open)
        {
            return NotOpen;
        }

        var at = clock.GetUtcNow();
        (Status, SettledAt, SettledBy) = (status, at, actor);
        return at;
    }
}
