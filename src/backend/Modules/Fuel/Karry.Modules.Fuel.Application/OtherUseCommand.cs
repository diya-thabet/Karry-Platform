using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// The other-use record the attendant signs (US-P3-FUEL-05, ADR-0046): fuel given to a generator, an outside vehicle or a
/// sale, with who it went to, the litres, the totalizer before and after with photos, and the reason.
/// </summary>
public sealed partial record OtherUseRecord
{
    /// <summary>The record type the envelope names (version 1: never changed).</summary>
    public const string Type = "fuel.other_use";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid OtherUseId { get; init; }

    public required Guid StorageId { get; init; }

    /// <summary><c>generator</c>, <c>external-vehicle</c> or <c>sale</c>.</summary>
    public required string Kind { get; init; }

    public required string Counterparty { get; init; }

    public required decimal Litres { get; init; }

    public required string Reason { get; init; }

    public required decimal TotalizerBefore { get; init; }

    public required decimal TotalizerAfter { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string PhotoBefore { get; init; }

    public required string PhotoAfter { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types and ranges right), else null.</summary>
    public static OtherUseRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<OtherUseRecord>(Strict) : null;
            return record?.IsWellFormed() == true ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public OtherUseMeasure Measure() => new()
    {
        StorageId = new StorageId(StorageId),
        Kind = OtherUseRules.KindOf(Kind)!.Value,
        Counterparty = Counterparty.Trim(),
        Litres = Litres,
        At = At,
        Reason = Reason.Trim(),
    };

    public OtherUseReadings Readings() => new() { TotalizerBefore = TotalizerBefore, TotalizerAfter = TotalizerAfter, PhotoBefore = PhotoBefore, PhotoAfter = PhotoAfter };

    private bool IsWellFormed() => HasText() && HasQuantities() && IsHash(PhotoBefore) && IsHash(PhotoAfter);

    private bool HasText() =>
        OtherUseRules.KindOf(Kind) is not null
        && Counterparty.Trim().Length is > 0 and <= OtherUseRules.MaxCounterparty
        && Reason.Trim().Length is >= OtherUseRules.MinReason and <= OtherUseRules.MaxReason;

    private bool HasQuantities() => Litres is > 0 and <= OtherUseRules.MaxLitres && IsReading(Litres) && IsReading(TotalizerBefore) && IsReading(TotalizerAfter);

    private static bool IsReading(decimal value) => value is >= 0 and <= DispenseRecord.MaxReading && decimal.Round(value, 2) == value;

    private static bool IsHash(string value) => EvidenceHash().IsMatch(value);

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceHash();
}

/// <summary>Persistence port of other uses and the decisions on them (both append-only), joined to the upload's transaction.</summary>
public interface IOtherUseStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<FuelOtherUse?> FindAsync(OtherUseId id, CancellationToken cancellationToken);

    /// <summary>The storage's other uses, newest first.</summary>
    Task<IReadOnlyList<FuelOtherUse>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken);

    Task AddAsync(FuelOtherUse use, CancellationToken cancellationToken);

    /// <summary>The decisions on these other uses (those decided).</summary>
    Task<IReadOnlyList<OtherUseDecision>> DecisionsAsync(IReadOnlyCollection<OtherUseId> ids, CancellationToken cancellationToken);

    /// <summary>Saves the decision with its event; false, with nothing saved, when another decision already stands.</summary>
    Task<bool> TryAddDecisionAsync(OtherUseDecision decision, CancellationToken cancellationToken);
}

/// <summary>
/// <c>fuel.other_use.record.v1</c> (US-P3-FUEL-05, ADR-0046): an attendant's signed other use with its reason. Kept with
/// flags (a storage of another site, a signer no longer allowed), never refused for a business reason; it stands until
/// a site manager decides on it in the portal.
/// </summary>
public sealed class RecordOtherUse(IOtherUseStore uses, IStorageStore storages, FuelEvidence evidence, FuelRuleJudging judging, TimeProvider clock, ITenantContext tenant) : ISyncCommandHandler
{
    public const string Name = "fuel.other_use.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("fuel.other_use_invalid", Retryable: false);

    /// <summary>Another signed record already has this other use's ID.</summary>
    public static readonly HandlerOutcome.Rejected OtherUseExists = new("fuel.other_use_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (record, fuel, problem) = Bind(command);
        if (record is null || fuel is null)
        {
            return problem!;
        }

        await uses.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await uses.FindAsync(new OtherUseId(record.OtherUseId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == fuel.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : OtherUseExists;
        }

        var storage = await storages.FindAsync(new StorageId(record.StorageId), cancellationToken).ConfigureAwait(false);
        if (storage is null)
        {
            return RecordDip.StorageUnknown;
        }

        var refused = await evidence.RecordAsync(command, transaction, fuel.Payload, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        var outcome = await StoredAsync(record, new SignedAt(storage, command, fuel), cancellationToken).ConfigureAwait(false);
        await judging.JudgeTankAsync(storage, record.At, transaction, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private static (OtherUseRecord? Record, SignedFuel? Fuel, HandlerOutcome.Rejected? Problem) Bind(VerifiedCommand command)
    {
        if (!command.Payload.TryGetProperty("record", out var json) || OtherUseRecord.Read(json) is not { } record)
        {
            return (null, null, Invalid);
        }

        var (fuel, problem) = SignedFuel.Bind(command.Payload, new SignedRecordKey(OtherUseRecord.Type, record.OtherUseId, 1), Invalid);
        return fuel is null ? (null, null, problem) : (record, fuel, null);
    }

    private async Task<HandlerOutcome> StoredAsync(OtherUseRecord record, SignedAt call, CancellationToken cancellationToken)
    {
        var flags = await evidence.CircumstanceFlagsAsync(call, cancellationToken).ConfigureAwait(false);
        var entry = new OtherUseEntry
        {
            Id = new OtherUseId(record.OtherUseId),
            Measure = record.Measure(),
            Readings = record.Readings(),
            Provenance = call.Fuel.ProvenanceOf(call.Command),
            Flags = flags,
        };
        var use = FuelOtherUse.Record(clock, tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."), entry);
        await uses.AddAsync(use, cancellationToken).ConfigureAwait(false);
        return flags.Count == 0 ? new HandlerOutcome.Accepted(use.Id.Value) : new HandlerOutcome.Conflict(use.Id.Value, flags);
    }
}
