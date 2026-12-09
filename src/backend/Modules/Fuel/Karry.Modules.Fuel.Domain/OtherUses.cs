using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct OtherUseId(Guid Value) : IEntityId<OtherUseId>
{
    public static OtherUseId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What the fuel went to that is not a registered machine (US-P3-FUEL-05).</summary>
public enum OtherUseKind
{
    Generator,
    ExternalVehicle,
    Sale,
}

public enum OtherUseVerdict
{
    Approved,
    Declined,
}

/// <summary>The rules of an other use and of its approval.</summary>
public static class OtherUseRules
{
    public const int MinReason = 10;
    public const int MaxReason = 500;
    public const int MaxCounterparty = 100;
    public const decimal MaxLitres = 50_000m;

    public static readonly Error ReasonInvalid = Error.Validation("fuel.other_use_reason_invalid", $"A reason is {MinReason} to {MaxReason} characters.");

    public static readonly Error VerdictInvalid = Error.Validation("fuel.other_use_verdict_invalid", "Decide approve or decline.");

    public static string? KindCode(OtherUseKind kind) => kind switch
    {
        OtherUseKind.Generator => "generator",
        OtherUseKind.ExternalVehicle => "external-vehicle",
        OtherUseKind.Sale => "sale",
        _ => null,
    };

    public static OtherUseKind? KindOf(string? code) => code switch
    {
        "generator" => OtherUseKind.Generator,
        "external-vehicle" => OtherUseKind.ExternalVehicle,
        "sale" => OtherUseKind.Sale,
        _ => null,
    };

    /// <summary>The note a decision gives; a decline needs one (a reason of 10 to 500 characters), an approval may have one.</summary>
    public static Result<string?> Note(OtherUseVerdict verdict, string? note)
    {
        var text = note?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return verdict == OtherUseVerdict.Declined ? ReasonInvalid : Result.Success<string?>(null);
        }

        return text.Length is >= MinReason and <= MaxReason ? text : ReasonInvalid;
    }

    public static Result<OtherUseVerdict> Verdict(string? decision) => decision switch
    {
        "approve" => OtherUseVerdict.Approved,
        "decline" => OtherUseVerdict.Declined,
        _ => VerdictInvalid,
    };
}

/// <summary>What was given out, to whom, why and when.</summary>
public sealed record OtherUseMeasure
{
    public required StorageId StorageId { get; init; }

    public required OtherUseKind Kind { get; init; }

    public required string Counterparty { get; init; }

    public required decimal Litres { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Reason { get; init; }
}

/// <summary>The dispenser's totalizer before and after, with the photos of both.</summary>
public sealed record OtherUseReadings
{
    public required decimal TotalizerBefore { get; init; }

    public required decimal TotalizerAfter { get; init; }

    public required string PhotoBefore { get; init; }

    public required string PhotoAfter { get; init; }
}

/// <summary>A new stored other use.</summary>
public sealed record OtherUseEntry
{
    public required OtherUseId Id { get; init; }

    public required OtherUseMeasure Measure { get; init; }

    public required OtherUseReadings Readings { get; init; }

    public required SignedProvenance Provenance { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];
}

[EventType("fuel.other_use_recorded.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record OtherUseRecorded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required Guid OtherUseId { get; init; }

    public required string Kind { get; init; }

    public required decimal Litres { get; init; }

    public required Guid Signer { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }
}

[EventType("fuel.other_use_decided.v1")]
[AuditSubject("fuel_storage", nameof(StorageId), Site = nameof(SiteId))]
public sealed record OtherUseDecided : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid OtherUseId { get; init; }

    public required string Verdict { get; init; }

    public string? Actor { get; init; }
}

/// <summary>
/// Fuel given out to something that is not a registered machine (a generator, an outside vehicle, a sale), signed on the
/// tablet with its reason (US-P3-FUEL-05, ADR-0046). It stands until a site manager decides on it. Never changed or deleted.
/// </summary>
public sealed class FuelOtherUse : AggregateRoot<OtherUseId>, ITenantOwned
{
    private FuelOtherUse(OtherUseId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private FuelOtherUse()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    public Guid SiteId { get; private set; }

    public OtherUseKind Kind { get; private set; }

    public string Counterparty { get; private set; } = null!;

    public decimal Litres { get; private set; }

    public string Reason { get; private set; } = null!;

    public decimal TotalizerBefore { get; private set; }

    public decimal TotalizerAfter { get; private set; }

    public string PhotoBefore { get; private set; } = null!;

    public string PhotoAfter { get; private set; } = null!;

    public DateTimeOffset At { get; private set; }

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public Guid SignerId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    public static FuelOtherUse Record(TimeProvider clock, TenantId tenant, OtherUseEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entry);
        var (measure, readings, from) = (entry.Measure, entry.Readings, entry.Provenance);
        var at = clock.GetUtcNow();
        var use = new FuelOtherUse(entry.Id, tenant)
        {
            StorageId = measure.StorageId,
            SiteId = from.SiteId,
            Kind = measure.Kind,
            Counterparty = measure.Counterparty,
            Litres = measure.Litres,
            Reason = measure.Reason,
            TotalizerBefore = readings.TotalizerBefore,
            TotalizerAfter = readings.TotalizerAfter,
            PhotoBefore = readings.PhotoBefore,
            PhotoAfter = readings.PhotoAfter,
            At = measure.At,
            Flags = entry.Flags,
            SignerId = from.SignerId,
            DeviceId = from.DeviceId,
            EnvelopeId = from.EnvelopeId,
            CommandId = from.CommandId,
            RecordHash = from.RecordHash,
            ReceivedAt = at,
        };
        use.Raise(new OtherUseRecorded
        {
            StorageId = measure.StorageId.Value,
            OtherUseId = entry.Id.Value,
            Kind = OtherUseRules.KindCode(measure.Kind)!,
            Litres = measure.Litres,
            Signer = from.SignerId,
            Flags = entry.Flags,
            OccurredAt = at,
        });
        return use;
    }
}

/// <summary>What a site manager decided on an other use, and the note they gave.</summary>
public sealed record DecisionDraft
{
    public required OtherUseVerdict Verdict { get; init; }

    public string? Note { get; init; }

    /// <summary>Who decided (the caller's subject).</summary>
    public string? Actor { get; init; }
}

/// <summary>A site manager's decision on one other use, made once (US-P3-FUEL-05 AC1): after a recent sign-in, under their name. Never changed or deleted.</summary>
public sealed class OtherUseDecision : AggregateRoot<OtherUseId>, ITenantOwned
{
    private OtherUseDecision(OtherUseId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private OtherUseDecision()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    public Guid SiteId { get; private set; }

    public OtherUseVerdict Verdict { get; private set; }

    public string? Note { get; private set; }

    public string? DecidedBy { get; private set; }

    public DateTimeOffset DecidedAt { get; private set; }

    public static Result<OtherUseDecision> Decide(TimeProvider clock, TenantId tenant, FuelOtherUse use, DecisionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(use);
        ArgumentNullException.ThrowIfNull(draft);
        var note = OtherUseRules.Note(draft.Verdict, draft.Note);
        if (!note.IsSuccess)
        {
            return note.Error;
        }

        var at = clock.GetUtcNow();
        var decision = new OtherUseDecision(use.Id, tenant)
        {
            StorageId = use.StorageId,
            SiteId = use.SiteId,
            Verdict = draft.Verdict,
            Note = note.Value,
            DecidedBy = draft.Actor,
            DecidedAt = at,
        };
        decision.Raise(new OtherUseDecided
        {
            StorageId = use.StorageId.Value,
            SiteId = use.SiteId,
            OtherUseId = use.Id.Value,
            Verdict = draft.Verdict == OtherUseVerdict.Approved ? "approved" : "declined",
            Actor = draft.Actor,
            OccurredAt = at,
        });
        return decision;
    }
}
