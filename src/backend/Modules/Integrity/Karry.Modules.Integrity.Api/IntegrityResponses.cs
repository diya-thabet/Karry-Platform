using Karry.BuildingBlocks.Api;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Domain;

namespace Karry.Modules.Integrity.Api;

/// <summary>The rules of the catalogue, in its order.</summary>
public sealed record RuleListResponse(IReadOnlyList<RuleResponse> Items);

/// <summary>A threshold of a rule: the company's value, the catalogue's default, the range it may take and its unit.</summary>
public sealed record ThresholdResponse(string Name, decimal Value, decimal Default, decimal Min, decimal Max, int Decimals, string Unit);

/// <summary>
/// A rule as the company runs it (ADR-0036 §1): <c>security</c> rules are always on; <c>changedAt</c> null while the
/// company runs the catalogue's defaults; <c>version</c> for <c>If-Match</c>.
/// </summary>
public sealed record RuleResponse(
    string Rule, string Severity, bool Security, bool Enabled, IReadOnlyList<ThresholdResponse> Thresholds, DateTimeOffset? ChangedAt, string? ChangedBy, string Version)
{
    public static RuleResponse From(EffectiveRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var values = rule.Thresholds;
        return new(
            rule.Definition.Code, rule.Definition.Severity, rule.Definition.Security, rule.Enabled,
            [.. rule.Definition.Thresholds.Select(t => new ThresholdResponse(t.Name, values[t.Name], t.Default, t.Min, t.Max, t.Decimals, t.Unit))],
            rule.Setting?.ChangedAt, rule.Setting?.ChangedBy, RecordVersionHttp.ETag(rule.Version));
    }
}

/// <summary>A page of flags, newest first; <c>nextCursor</c> when more follow.</summary>
public sealed record IntegrityFlagListResponse(IReadOnlyList<IntegrityFlagResponse> Items, Guid? NextCursor);

/// <summary>An entity a flag is about or linked to.</summary>
public sealed record IntegrityFlagSubjectResponse(string Type, Guid Id);

/// <summary>A settlement waiting for another person's approval (ADR-0037 §7).</summary>
public sealed record IntegrityFlagSettlementResponse(string Reason, string Comment, string? ProposedBy, DateTimeOffset ProposedAt);

/// <summary>
/// A flag (ADR-0036 §2): the rule and its severity, what it is about and linked to, the evidence and the values its
/// explanation names; <c>closedAt</c>, <c>closeReason</c> (<c>settled:&lt;reason&gt;</c> when a person settled it) and
/// <c>closedBy</c> once it no longer holds or was settled; <c>settlement</c> while one waits for approval;
/// <c>fraudSuspectedAt</c> when RULE-FO-11 was raised about it; <c>version</c> for <c>If-Match</c>.
/// </summary>
public sealed record IntegrityFlagResponse(
    Guid Id, string Rule, string Severity, IntegrityFlagSubjectResponse Subject, string Key, Guid? SiteId, IReadOnlyList<IntegrityFlagSubjectResponse> Related,
    IReadOnlyList<string> Evidence, IReadOnlyDictionary<string, string> Details, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, string? CloseReason)
{
    public string? ClosedBy { get; init; }

    /// <summary>The case handling the flag, when one does (ADR-0048).</summary>
    public Guid? CaseId { get; init; }

    public IntegrityFlagSettlementResponse? Settlement { get; init; }

    public DateTimeOffset? FraudSuspectedAt { get; init; }

    public string Version { get; init; } = "";

    public static IntegrityFlagResponse From(IntegrityFlag f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return new(f.Id.Value, f.Rule, f.Severity, new(f.SubjectType, f.SubjectId), f.Key, f.SiteId, [.. f.Related.Select(r => new IntegrityFlagSubjectResponse(r.Type, r.Id))],
            f.Evidence, f.Details, f.OpenedAt, f.ClosedAt, f.CloseReason)
        {
            ClosedBy = f.ClosedBy,
            Settlement = f is { SettlementReason: { } reason, SettlementComment: { } comment, SettlementProposedAt: { } at }
                ? new(reason, comment, f.SettlementProposedBy, at)
                : null,
            FraudSuspectedAt = f.FraudSuspectedAt,
            CaseId = f.CaseId?.Value,
            Version = RecordVersionHttp.ETag(f.Version),
        };
    }
}
