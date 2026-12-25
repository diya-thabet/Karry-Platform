using Karry.SharedKernel.Domain;

namespace Karry.Modules.Integrity.Domain;

[EventType("integrity.flag_opened.v1")]
[AuditSubject("integrity_flag", nameof(FlagId))]
public sealed record FlagOpened(Guid FlagId, string Rule, string Severity, string SubjectType, Guid SubjectId, string Key, Guid? SiteId) : DomainEvent;

[EventType("integrity.flag_closed.v1")]
[AuditSubject("integrity_flag", nameof(FlagId))]
public sealed record FlagClosed(Guid FlagId, string Rule, string Reason, string? Actor) : DomainEvent;

[EventType("integrity.flag_settlement_proposed.v1")]
[AuditSubject("integrity_flag", nameof(FlagId))]
public sealed record FlagSettlementProposed(Guid FlagId, string Rule, string Reason, string? Comment, string? Actor) : DomainEvent;

[EventType("integrity.flag_settlement_declined.v1")]
[AuditSubject("integrity_flag", nameof(FlagId))]
public sealed record FlagSettlementDeclined(Guid FlagId, string Rule, string Reason, string? Comment, string? Actor) : DomainEvent;
