using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Integrity.Domain;

public readonly record struct IntegrityCaseId(Guid Value) : IEntityId<IntegrityCaseId>
{
    public static IntegrityCaseId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("integrity.case_opened.v1")]
[AuditSubject("integrity_case", nameof(CaseId))]
public sealed record CaseOpened(Guid CaseId, Guid? SiteId, string Title, string? Actor) : DomainEvent
{
    /// <summary>What the case is about.</summary>
    public IReadOnlyList<Guid> FlagIds { get; init; } = [];
}

[EventType("integrity.case_assigned.v1")]
[AuditSubject("integrity_case", nameof(CaseId))]
public sealed record CaseAssigned(Guid CaseId, string? Assignee, string? Actor) : DomainEvent;

[EventType("integrity.case_commented.v1")]
[AuditSubject("integrity_case", nameof(CaseId))]
public sealed record CaseCommented(Guid CaseId, Guid CommentId, string Text, string? Actor) : DomainEvent;

[EventType("integrity.case_resolved.v1")]
[AuditSubject("integrity_case", nameof(CaseId))]
public sealed record CaseResolved(Guid CaseId, string Resolution, string Comment, string? Actor) : DomainEvent;

/// <summary>What a case concluded (US-P3-INT-01 AC3).</summary>
public static class CaseResolutions
{
    public const string ConfirmedLoss = "confirmed_loss";
    public const string Explained = "explained";
    public const string FalseAlarm = "false_alarm";
    public const string DataCorrected = "data_corrected";

    public static IReadOnlyList<string> All { get; } = [ConfirmedLoss, Explained, FalseAlarm, DataCorrected];

    /// <summary>The prefix of the close reason of a flag its case resolved: like a settled one, its key is never raised again.</summary>
    public const string ClosePrefix = "case:";

    /// <summary>
    /// The subjects that are one event each. Only on these is a resolved flag's key never raised again: on a truck or a
    /// site the same key stands for whatever happens next, so its rule may speak again.
    /// </summary>
    public static IReadOnlyList<string> OneEventSubjects { get; } =
        ["shift_entry", "signature_envelope", "sync_command", "scale_ticket", "fuel_dispense", "fuel_delivery", "fuel_storage_day"];
}

/// <summary>Why a step on a case is refused.</summary>
public static class CaseErrors
{
    public const int TitleMax = 200;
    public const int TextMax = 1000;
    public const int FlagsMax = 50;

    public static readonly Error NotFound = Error.NotFound("integrity.case_not_found", "No such case.");
    public static readonly Error TitleRequired = Error.Validation("integrity.case_title_required", $"Name the case in at most {TitleMax} characters.");
    public static readonly Error TextRequired = Error.Validation("integrity.case_text_required", $"Write at most {TextMax} characters.");
    public static readonly Error FlagsRequired = Error.Validation("integrity.case_flags_required", $"A case is about 1 to {FlagsMax} flags.");
    public static readonly Error MixedSites = Error.BusinessRule("integrity.case_mixed_sites", "The flags of a case are of one site.");
    public static readonly Error FlagTaken = Error.Conflict("integrity.case_flag_taken", "A flag is closed or already in a case.");
    public static readonly Error Resolved = Error.Conflict("integrity.case_resolved", "This case is resolved.");
    public static readonly Error ResolutionInvalid = Error.Validation(
        "integrity.case_resolution_invalid", $"The resolution is one of: {string.Join(", ", CaseResolutions.All)}.");

    public static readonly Error NeedsSettlement = Error.BusinessRule(
        "integrity.case_needs_settlement", "A continuity gap in this case is settled first, by two people.");

    public static readonly Error Security = Error.BusinessRule(
        "integrity.case_security_flag", "A case with an open security or fraud flag is not resolved: nobody dismisses it alone.");

    public static readonly Error NotCorrected = Error.BusinessRule(
        "integrity.case_not_corrected", "A flag of this case still holds: correct the record, and the flag closes by itself.");

    public static readonly Error UnknownAssignee = Error.Validation("integrity.case_assignee_unknown", "No such user.");

    public static readonly Error AssigneeNotAllowed = Error.Validation("integrity.case_assignee_not_allowed", "This person may not handle cases at this site.");

    public static readonly Error OwnRecord = Error.Forbidden("integrity.sod_own_record", "You signed one of the records of this case: another person resolves it.");
}

/// <summary>What a case is opened with.</summary>
public sealed record NewCase
{
    public required TenantId Tenant { get; init; }

    public Guid? SiteId { get; init; }

    public required string Title { get; init; }

    public string? Actor { get; init; }

    public IReadOnlyList<Guid> FlagIds { get; init; } = [];
}

/// <summary>Who takes a step on a case, and by whose clock.</summary>
public sealed record CaseStep(TimeProvider Clock, string? Actor)
{
    public DateTimeOffset Now() => Clock.GetUtcNow();
}

/// <summary>A resolution as a person gives it.</summary>
public sealed record Conclusion(string Resolution, string Comment);

/// <summary>
/// One or more flags somebody handles together (ADR-0048): named, assigned, commented and resolved. Every step is an
/// event in the ledger; a case is never deleted or reopened.
/// </summary>
public sealed class IntegrityCase : AggregateRoot<IntegrityCaseId>, ITenantOwned
{
    private IntegrityCase(IntegrityCaseId id)
        : base(id)
    {
    }

    // EF Core
    private IntegrityCase()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid? SiteId { get; private set; }

    public string Title { get; private set; } = null!;

    public string? Assignee { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public string? OpenedBy { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public string? ResolvedBy { get; private set; }

    public string? Resolution { get; private set; }

    public string? ResolutionComment { get; private set; }

    /// <summary>Row version (<c>xmin</c>) for <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public bool IsOpen => ResolvedAt is null;

    public static Result<IntegrityCase> Open(TimeProvider clock, NewCase opening)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(opening);
        if (Said(opening.Title, CaseErrors.TitleMax) is not { } title)
        {
            return CaseErrors.TitleRequired;
        }

        var at = clock.GetUtcNow();
        var opened = new IntegrityCase(EntityId.New<IntegrityCaseId>(clock))
        {
            TenantId = opening.Tenant,
            SiteId = opening.SiteId,
            Title = title,
            OpenedAt = at,
            OpenedBy = opening.Actor,
        };
        opened.Raise(new CaseOpened(opened.Id.Value, opening.SiteId, title, opening.Actor) { OccurredAt = at, FlagIds = opening.FlagIds });
        return opened;
    }

    public Error? Assign(CaseStep step, string? assignee)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!IsOpen)
        {
            return CaseErrors.Resolved;
        }

        Assignee = assignee;
        Raise(new CaseAssigned(Id.Value, assignee, step.Actor) { OccurredAt = step.Now() });
        return null;
    }

    public Result<CaseComment> Comment(CaseStep step, string? text)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!IsOpen)
        {
            return CaseErrors.Resolved;
        }

        if (Said(text, CaseErrors.TextMax) is not { } said)
        {
            return CaseErrors.TextRequired;
        }

        var at = step.Now();
        var comment = new CaseComment { Id = Guid.CreateVersion7(at), TenantId = TenantId, CaseId = Id, At = at, By = step.Actor, Text = said };
        Raise(new CaseCommented(Id.Value, comment.Id, said, step.Actor) { OccurredAt = at });
        return comment;
    }

    public Error? Resolve(CaseStep step, Conclusion conclusion)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(conclusion);
        if (!IsOpen)
        {
            return CaseErrors.Resolved;
        }

        if (!CaseResolutions.All.Contains(conclusion.Resolution, StringComparer.Ordinal))
        {
            return CaseErrors.ResolutionInvalid;
        }

        if (Said(conclusion.Comment, CaseErrors.TextMax) is not { } said)
        {
            return CaseErrors.TextRequired;
        }

        var at = step.Now();
        (ResolvedAt, ResolvedBy, Resolution, ResolutionComment) = (at, step.Actor, conclusion.Resolution, said);
        Raise(new CaseResolved(Id.Value, conclusion.Resolution, said, step.Actor) { OccurredAt = at });
        return null;
    }

    /// <summary>The trimmed text; none when it is blank or too long.</summary>
    private static string? Said(string? text, int max)
    {
        var said = text?.Trim();
        return said is { Length: > 0 } && said.Length <= max ? said : null;
    }
}

/// <summary>One thing somebody wrote on a case. Added, never changed.</summary>
public sealed class CaseComment : ITenantOwned
{
    public required Guid Id { get; init; }

    public required TenantId TenantId { get; init; }

    public required IntegrityCaseId CaseId { get; init; }

    public required DateTimeOffset At { get; init; }

    public string? By { get; init; }

    public required string Text { get; init; }
}
