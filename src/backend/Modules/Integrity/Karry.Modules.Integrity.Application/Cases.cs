using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Application;

/// <summary>Which cases to list; <c>Sites</c> null means every site of the company (and cases without a site).</summary>
public sealed record CaseQuery
{
    public IReadOnlySet<Guid>? Sites { get; init; }

    /// <summary>True: open ones; false: resolved ones; null: both.</summary>
    public bool? Open { get; init; }

    public int Take { get; init; }
}

/// <summary>The current company's cases (RLS).</summary>
public interface ICaseStore
{
    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<IntegrityCase>> ListAsync(CaseQuery query, CancellationToken cancellationToken);

    Task<IntegrityCase?> FindAsync(IntegrityCaseId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<IntegrityFlag>> FlagsAsync(IReadOnlyCollection<IntegrityFlagId> ids, CancellationToken cancellationToken);

    Task<IReadOnlyList<IntegrityFlag>> FlagsOfAsync(IntegrityCaseId id, CancellationToken cancellationToken);

    /// <summary>Oldest first.</summary>
    Task<IReadOnlyList<CaseComment>> CommentsAsync(IntegrityCaseId id, CancellationToken cancellationToken);

    void Add(IntegrityCase opened);

    void Add(CaseComment comment);

    /// <summary>False when someone else changed the case or one of the flags first (<c>xmin</c>): nothing is saved.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>A case with its flags and what was written on it.</summary>
public sealed record CaseFile(IntegrityCase Case, IReadOnlyList<IntegrityFlag> Flags, IReadOnlyList<CaseComment> Comments);

public sealed record NewCaseInput(string Title, IReadOnlyList<Guid> FlagIds, string? Assignee);

public sealed record AssignInput(string? Assignee);

public sealed record CommentInput(string Text);

public sealed record ResolveInput(string Resolution, string Comment);

/// <summary>What the caller wants to do with a case or its flags; each takes its own permission.</summary>
public enum CaseAct
{
    Read,
    Handle,
    Resolve,
}

/// <summary>A case to change, as the form that changes it saw it.</summary>
public sealed record CaseEdit(IntegrityCaseId Id, uint? ExpectedVersion);

/// <summary>What every step on a case needs: the store, who is asking, who exists and the time.</summary>
public sealed class CaseDesk(ICaseStore store, ICallerAccess caller, IUserNames users, TimeProvider clock)
{
    public ICaseStore Store => store;

    public ICallerAccess Caller => caller;

    public TimeProvider Clock => clock;

    /// <summary>The caller taking a step now.</summary>
    public CaseStep Step => new(clock, caller.Subject);

    /// <summary>Whether the caller may do it where the case or flag is; without a site, company-wide only.</summary>
    public bool Covers(CaseAct act, Guid? siteId)
    {
        var scope = caller.Current.ScopeOf(act switch
        {
            CaseAct.Read => IntegrityPermissions.FlagsRead,
            CaseAct.Handle => IntegrityPermissions.CasesManage,
            _ => IntegrityPermissions.FlagsSettle,
        });
        return siteId is { } site ? scope.CoversSite(site) : scope.TenantWide;
    }

    public async Task<bool> IsUserAsync(string subject, CancellationToken cancellationToken) =>
        (await users.BySubjectAsync([subject], cancellationToken).ConfigureAwait(false)).ContainsKey(subject);

    /// <summary>The file of a case the caller may handle; outside their sites (or company) it does not exist.</summary>
    public async Task<Result<CaseFile>> FileAsync(IntegrityCaseId id, CaseAct act, CancellationToken cancellationToken)
    {
        var found = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (found is null || !Covers(act, found.SiteId))
        {
            return CaseErrors.NotFound;
        }

        var flags = await store.FlagsOfAsync(id, cancellationToken).ConfigureAwait(false);
        return new CaseFile(found, flags, await store.CommentsAsync(id, cancellationToken).ConfigureAwait(false));
    }

    public async Task<Result<CaseFile>> SaveAsync(CaseFile file, CancellationToken cancellationToken) =>
        await store.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? file : RecordVersions.Conflict;
}

/// <summary>
/// Cases (US-P3-INT-01 AC3, ADR-0048): the one way flags are assigned, commented and resolved. Resolving closes the
/// case's open flags, which are then never raised again, so it takes what settling takes: the permission, a recent
/// sign-in and not having signed the records in question. A continuity gap is settled first (ADR-0037 §7).
/// </summary>
public sealed class CaseOperations(CaseDesk desk, FlagParticipation participation, ITenantContext tenant)
{
    public const int ListMax = 100;

    public static readonly Error StatusInvalid = Error.Validation("integrity.case_status_invalid", "The status is open, resolved or all.");

    public async Task<Result<IReadOnlyList<IntegrityCase>>> ListAsync(string? status, CancellationToken cancellationToken)
    {
        if (status is not (null or "open" or "resolved" or "all"))
        {
            return StatusInvalid;
        }

        var scope = desk.Caller.Current.ScopeOf(IntegrityPermissions.FlagsRead);
        bool? open = status switch { null or "open" => true, "resolved" => false, _ => null };
        var query = new CaseQuery { Sites = scope.TenantWide ? null : scope.Sites, Open = open, Take = ListMax };
        return Result.Success(await desk.Store.ListAsync(query, cancellationToken).ConfigureAwait(false));
    }

    public Task<Result<CaseFile>> ReadAsync(IntegrityCaseId id, CancellationToken cancellationToken) =>
        desk.FileAsync(id, CaseAct.Read, cancellationToken);

    public async Task<Result<CaseFile>> OpenAsync(NewCaseInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FlagsForAsync(input.FlagIds, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var flags = found.Value;
        var company = tenant.Current ?? throw new InvalidOperationException("Cases are opened in a tenant.");
        var opening = new NewCase
        {
            Tenant = company,
            SiteId = flags[0].SiteId,
            Title = input.Title,
            Actor = desk.Caller.Subject,
            FlagIds = [.. flags.Select(f => f.Id.Value)],
        };
        var opened = IntegrityCase.Open(desk.Clock, opening);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }

        if (await AssignToAsync(opened.Value, input.Assignee, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        foreach (var flag in flags)
        {
            if (flag.AttachTo(opened.Value.Id) is { } taken)
            {
                return taken;
            }
        }

        desk.Store.Add(opened.Value);
        return await desk.SaveAsync(new CaseFile(opened.Value, flags, []), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<CaseFile>> AssignAsync(CaseEdit edit, AssignInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var file = await CurrentAsync(edit, CaseAct.Handle, cancellationToken).ConfigureAwait(false);
        if (!file.IsSuccess)
        {
            return file.Error;
        }

        var refused = await AssignToAsync(file.Value.Case, input.Assignee, cancellationToken).ConfigureAwait(false);
        return refused is null ? await desk.SaveAsync(file.Value, cancellationToken).ConfigureAwait(false) : refused;
    }

    public async Task<Result<CaseFile>> CommentAsync(IntegrityCaseId id, CommentInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var file = await desk.FileAsync(id, CaseAct.Handle, cancellationToken).ConfigureAwait(false);
        if (!file.IsSuccess)
        {
            return file.Error;
        }

        var comment = file.Value.Case.Comment(desk.Step, input.Text);
        if (!comment.IsSuccess)
        {
            return comment.Error;
        }

        desk.Store.Add(comment.Value);
        var said = file.Value with { Comments = [.. file.Value.Comments, comment.Value] };
        return await desk.SaveAsync(said, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<CaseFile>> ResolveAsync(CaseEdit edit, ResolveInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var file = await CurrentAsync(edit, CaseAct.Resolve, cancellationToken).ConfigureAwait(false);
        if (!file.IsSuccess)
        {
            return file.Error;
        }

        if (NotResolvable(file.Value, input.Resolution) is { } kept)
        {
            return kept;
        }

        if (await RefusedToResolveAsync(file.Value, cancellationToken).ConfigureAwait(false) is { } barred)
        {
            return barred;
        }

        var conclusion = new Conclusion(input.Resolution, input.Comment);
        if (file.Value.Case.Resolve(desk.Step, conclusion) is { } refused)
        {
            return refused;
        }

        foreach (var flag in file.Value.Flags)
        {
            flag.Close(desk.Clock, CaseResolutions.ClosePrefix + conclusion.Resolution, desk.Caller.Subject);
        }

        return await desk.SaveAsync(file.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The flags named, when the caller may handle all of them and they are of one site.</summary>
    private async Task<Result<IReadOnlyList<IntegrityFlag>>> FlagsForAsync(IReadOnlyList<Guid>? named, CancellationToken cancellationToken)
    {
        var ids = (named ?? []).Distinct().Select(id => new IntegrityFlagId(id)).ToList();
        if (ids.Count is 0 or > CaseErrors.FlagsMax)
        {
            return CaseErrors.FlagsRequired;
        }

        var flags = await desk.Store.FlagsAsync(ids, cancellationToken).ConfigureAwait(false);
        if (flags.Count != ids.Count || !flags.All(f => desk.Covers(CaseAct.Handle, f.SiteId)))
        {
            return FlagSettlements.NotFound;
        }

        return flags.Select(f => f.SiteId).Distinct().Count() == 1 ? Result.Success(flags) : CaseErrors.MixedSites;
    }

    private async Task<Result<CaseFile>> CurrentAsync(CaseEdit edit, CaseAct act, CancellationToken cancellationToken)
    {
        var file = await desk.FileAsync(edit.Id, act, cancellationToken).ConfigureAwait(false);
        return file.IsSuccess && !RecordVersions.Matches(file.Value.Case.Version, edit.ExpectedVersion) ? RecordVersions.Conflict : file;
    }

    /// <summary>Assigns to a user of the company, or to nobody.</summary>
    private async Task<Error?> AssignToAsync(IntegrityCase handled, string? assignee, CancellationToken cancellationToken)
    {
        var subject = string.IsNullOrWhiteSpace(assignee) ? null : assignee.Trim();
        if (subject is not null && !await desk.IsUserAsync(subject, cancellationToken).ConfigureAwait(false))
        {
            return CaseErrors.UnknownAssignee;
        }

        return subject == handled.Assignee ? null : handled.Assign(desk.Step, subject);
    }

    /// <summary>What no resolution closes: a gap awaiting settlement, a security or fraud flag, a record still wrong.</summary>
    private static Error? NotResolvable(CaseFile file, string resolution)
    {
        var open = file.Flags.Where(f => f.IsOpen).ToList();
        if (open.Any(f => f.Rule == IntegrityFlag.ContinuityRule))
        {
            return CaseErrors.NeedsSettlement;
        }

        if (open.Any(f => RuleCatalog.Find(f.Rule) is { Security: true }))
        {
            return CaseErrors.Security;
        }

        return open.Count > 0 && resolution == CaseResolutions.DataCorrected ? CaseErrors.NotCorrected : null;
    }

    private async Task<Error?> RefusedToResolveAsync(CaseFile file, CancellationToken cancellationToken)
    {
        foreach (var flag in file.Flags)
        {
            if (await participation.TookPartAsync(flag, cancellationToken).ConfigureAwait(false))
            {
                return CaseErrors.OwnRecord;
            }
        }

        return StepUp.Check(desk.Caller, desk.Clock);
    }
}
