using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// The dip record an attendant signs on the tablet (ADR-0046): its ID, the storage, the dip in whole millimetres, when
/// it was read and the photo of the dipstick. No litres: the server reads them from the table in force that day.
/// </summary>
public sealed partial record DipRecord
{
    /// <summary>The record type the envelope names (version 1: a dip is never changed).</summary>
    public const string Type = "fuel.dip";

    /// <summary>The longest dipstick: 2000 cm, as a calibration table's.</summary>
    public const int MaxMm = 20_000;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid DipId { get; init; }

    public required Guid StorageId { get; init; }

    public required int DipMm { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Photo { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types right), else null.</summary>
    public static DipRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<DipRecord>(Strict) : null;
            return record is { DipMm: >= 0 and <= MaxMm } && EvidenceHash().IsMatch(record.Photo) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DipMeasure Measure() => new() { StorageId = new StorageId(StorageId), DipMm = DipMm, At = At, Photo = Photo };

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceHash();
}

/// <summary>A signed record on its way in: the storage it is about, the command that brought it and its signed envelope.</summary>
public sealed record SignedAt(FuelStorage Storage, VerifiedCommand Command, SignedFuel Fuel);

/// <summary>What a signed fuel record leaves beside itself in the upload's transaction: its envelope, checked and stored by Trust.</summary>
public sealed class FuelEvidence(IEnvelopeRecorder envelopes, IFieldSigners signers, ITenantContext tenant)
{
    /// <summary>Whether the signer may not sign on the tablet's site now (Identity: a field user with a role there).</summary>
    public async Task<bool> SignerRefusedAsync(Guid signer, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(signer, siteId, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>What is off about where and by whom a record came: a storage of another site, a signer no longer allowed there.</summary>
    public async Task<IReadOnlyList<string>> CircumstanceFlagsAsync(SignedAt call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var flags = new List<string>();
        if (call.Storage.SiteId != call.Command.SiteId)
        {
            flags.Add(DipFlags.NotOnSite);
        }

        if (await SignerRefusedAsync(call.Fuel.Signer, call.Command.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(DipFlags.SignerNotAllowed);
        }

        return flags;
    }

    /// <summary>Both envelopes of a co-signed record, the first signer's then the second's; a final rejection when Trust refuses either.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordBothAsync(VerifiedCommand command, ISyncTransaction transaction, (SignedFuel First, SignedFuel Second) both, CancellationToken cancellationToken) =>
        await RecordAsync(command, transaction, both.First.Payload, cancellationToken).ConfigureAwait(false)
        ?? await RecordAsync(command, transaction, both.Second.Payload, cancellationToken).ConfigureAwait(false);

    /// <summary>The envelope with the device's signature; a final rejection when Trust refuses it.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, SignedPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var submission = new EnvelopeSubmission(company.Value, command.DeviceId, command.CommandId, payload.Envelope, payload.DeviceSignature, command.ReceivedAt);
        var outcome = await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }
}

/// <summary>Persistence port of dips (append-only), joined to the upload's transaction.</summary>
public interface IDipStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<FuelDip?> FindAsync(DipId id, CancellationToken cancellationToken);

    /// <summary>The storage's dips, newest reading first.</summary>
    Task<IReadOnlyList<FuelDip>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken);

    Task AddAsync(FuelDip dip, CancellationToken cancellationToken);
}

/// <summary>Reads dips in litres with the table in force on the site's day of the reading; no table, or a dip outside it, is flagged.</summary>
public sealed class DipLitres(ICalibrationStore calibrations, Organization.Contracts.ISiteDirectory sites)
{
    public async Task<DipLitresRead> ReadAsync(DipMeasure measure, Guid siteId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measure);
        var version = await InForceAsync(measure.StorageId, measure.At, siteId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new DipLitresRead { Flags = [DipFlags.NoCalibration] };
        }

        var litres = LitresOf(version, measure.DipMm);
        return litres is null
            ? new DipLitresRead { CalibrationNumber = version.Number, Flags = [DipFlags.OutOfRange] }
            : new DipLitresRead { Litres = litres, CalibrationNumber = version.Number };
    }

    /// <summary>Both dips of a delivery, read with the one table in force when it was made.</summary>
    public async Task<DeliveryLitresRead> ReadAsync(DeliveryMeasure measure, Guid siteId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measure);
        var version = await InForceAsync(measure.StorageId, measure.At, siteId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new DeliveryLitresRead { Flags = [DipFlags.NoCalibration, DeliveryFlags.NotMeasurable] };
        }

        var (before, after) = (LitresOf(version, measure.DipBeforeMm), LitresOf(version, measure.DipAfterMm));
        var flags = before is null || after is null ? new[] { DipFlags.OutOfRange, DeliveryFlags.NotMeasurable } : [];
        return new DeliveryLitresRead { LitresBefore = before, LitresAfter = after, CalibrationNumber = version.Number, Flags = flags };
    }

    private async Task<CalibrationVersion?> InForceAsync(StorageId storage, DateTimeOffset at, Guid siteId, CancellationToken cancellationToken)
    {
        var versions = await calibrations.ListAsync(storage, cancellationToken).ConfigureAwait(false);
        var site = await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false);
        return CalibrationVersion.InForce(versions, SiteDay.Of(at, site?.TimeZone));
    }

    private static decimal? LitresOf(CalibrationVersion version, int dipMm)
    {
        var litres = CalibrationTable.From(version.Points).Value.LitresAt(dipMm / 10m);
        return litres.IsSuccess ? litres.Value : null;
    }
}

/// <summary>
/// <c>fuel.dip.record.v1</c> (US-P3-FUEL-04 AC1, ADR-0046): an attendant's signed dip. Its envelope is recorded by Trust
/// and the dip stored in the upload's transaction. A signed field fact is never refused for a business reason
/// (ADR-0031 §3): a dip with no table in force, outside it, on another site's storage or signed by someone no longer
/// allowed is stored with its flags for P3.10's rules and a person to judge.
/// </summary>
public sealed class RecordDip(IDipStore dips, IStorageStore storages, FuelEvidence evidence, DipLitres litres, FuelRuleJudging judging, TimeProvider clock, ITenantContext tenant) : ISyncCommandHandler
{
    public const string Name = "fuel.dip.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("fuel.dip_invalid", Retryable: false);

    /// <summary>Another signed record already has this dip's ID.</summary>
    public static readonly HandlerOutcome.Rejected DipExists = new("fuel.dip_exists", Retryable: false);

    /// <summary>No storage of the company has this ID: the record names nothing it can be kept against.</summary>
    public static readonly HandlerOutcome.Rejected StorageUnknown = new("fuel.storage_unknown", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (signed, problem) = Signed(command.Payload);
        if (signed is null)
        {
            return problem!;
        }

        await dips.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await dips.FindAsync(new DipId(signed.Record.DipId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == signed.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : DipExists;
        }

        var storage = await storages.FindAsync(new StorageId(signed.Record.StorageId), cancellationToken).ConfigureAwait(false);
        if (storage is null)
        {
            return StorageUnknown;
        }

        var refused = await evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        var outcome = await StoredAsync(signed, command, storage, cancellationToken).ConfigureAwait(false);
        await judging.JudgeTankAsync(storage, signed.Record.At, transaction, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>The dip record and its envelope, bound to each other; a final rejection when either is not right.</summary>
    private static (SignedDip? Signed, HandlerOutcome.Rejected? Problem) Signed(JsonElement payload)
    {
        if (!payload.TryGetProperty("record", out var json) || DipRecord.Read(json) is not { } record)
        {
            return (null, Invalid);
        }

        var (signed, problem) = SignedFuel.Bind(payload, new SignedRecordKey(DipRecord.Type, record.DipId, 1), Invalid);
        return signed is null ? (null, problem) : (new SignedDip(record, signed), null);
    }

    private async Task<HandlerOutcome> StoredAsync(SignedDip signed, VerifiedCommand command, FuelStorage storage, CancellationToken cancellationToken)
    {
        var measure = signed.Record.Measure();
        var read = await litres.ReadAsync(measure, command.SiteId, cancellationToken).ConfigureAwait(false);
        var flags = await evidence.CircumstanceFlagsAsync(new SignedAt(storage, command, signed.Fuel), cancellationToken).ConfigureAwait(false);
        var entry = new DipEntry
        {
            Id = new DipId(signed.Record.DipId),
            Measure = measure,
            Read = read with { Flags = [.. read.Flags, .. flags] },
            Provenance = signed.Fuel.ProvenanceOf(command),
        };
        var dip = FuelDip.Record(clock, tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."), entry);
        await dips.AddAsync(dip, cancellationToken).ConfigureAwait(false);
        return dip.Flags.Count == 0 ? new HandlerOutcome.Accepted(dip.Id.Value) : new HandlerOutcome.Conflict(dip.Id.Value, dip.Flags);
    }

    /// <summary>A dip record with the envelope it is bound to.</summary>
    private sealed record SignedDip(DipRecord Record, SignedFuel Fuel)
    {
        public SignedPayload Payload => Fuel.Payload;

        public Guid EnvelopeId => Fuel.EnvelopeId;

        public string PayloadHash => Fuel.PayloadHash;

        public Guid Signer => Fuel.Signer;
    }
}
