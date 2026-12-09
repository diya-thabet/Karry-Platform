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

/// <summary>What a signed fuel record leaves beside itself in the upload's transaction: its envelope, checked and stored by Trust.</summary>
public sealed class FuelEvidence(IEnvelopeRecorder envelopes, IFieldSigners signers, ITenantContext tenant)
{
    /// <summary>Whether the signer may not sign on the tablet's site now (Identity: a field user with a role there).</summary>
    public async Task<bool> SignerRefusedAsync(Guid signer, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(signer, siteId, cancellationToken).ConfigureAwait(false) is not null;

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

/// <summary>Reads a dip in litres with the table in force on the site's day of the reading; no table, or a dip outside it, is flagged.</summary>
public sealed class DipLitres(ICalibrationStore calibrations, Organization.Contracts.ISiteDirectory sites)
{
    public async Task<DipLitresRead> ReadAsync(DipMeasure measure, Guid siteId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measure);
        var versions = await calibrations.ListAsync(measure.StorageId, cancellationToken).ConfigureAwait(false);
        var site = await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false);
        var day = SiteDay.Of(measure.At, site?.TimeZone);
        if (CalibrationVersion.InForce(versions, day) is not { } version)
        {
            return new DipLitresRead { Flags = [DipFlags.NoCalibration] };
        }

        var litres = CalibrationTable.From(version.Points).Value.LitresAt(measure.DipMm / 10m);
        return litres.IsSuccess
            ? new DipLitresRead { Litres = litres.Value, CalibrationNumber = version.Number }
            : new DipLitresRead { CalibrationNumber = version.Number, Flags = [DipFlags.OutOfRange] };
    }
}

/// <summary>
/// <c>fuel.dip.record.v1</c> (US-P3-FUEL-04 AC1, ADR-0046): an attendant's signed dip. Its envelope is recorded by Trust
/// and the dip stored in the upload's transaction. A signed field fact is never refused for a business reason
/// (ADR-0031 §3): a dip with no table in force, outside it, on another site's storage or signed by someone no longer
/// allowed is stored with its flags for P3.10's rules and a person to judge.
/// </summary>
public sealed class RecordDip(IDipStore dips, IStorageStore storages, FuelEvidence evidence, DipLitres litres, TimeProvider clock, ITenantContext tenant) : ISyncCommandHandler
{
    public const string Name = "fuel.dip.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("fuel.dip_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("fuel.envelope_mismatch", Retryable: false);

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
        return refused ?? await StoredAsync(signed, command, storage, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The dip record and its envelope, bound to each other; a final rejection when either is not right.</summary>
    private static (SignedDip? Signed, HandlerOutcome.Rejected? Problem) Signed(JsonElement payload)
    {
        if (!payload.TryGetProperty("record", out var json) || DipRecord.Read(json) is not { } record)
        {
            return (null, Invalid);
        }

        var (signed, problem) = SignedPayloads.Read(payload, new SignedRecordKey(DipRecord.Type, record.DipId, 1));
        return problem switch
        {
            SignedPayloadProblem.None => (new SignedDip(record, signed!), null),
            SignedPayloadProblem.EnvelopeMismatch => (null, EnvelopeMismatch),
            _ => (null, Invalid),
        };
    }

    private async Task<HandlerOutcome> StoredAsync(SignedDip signed, VerifiedCommand command, FuelStorage storage, CancellationToken cancellationToken)
    {
        var measure = signed.Record.Measure();
        var read = await litres.ReadAsync(measure, command.SiteId, cancellationToken).ConfigureAwait(false);
        var flags = new List<string>(read.Flags);
        if (storage.SiteId != command.SiteId)
        {
            flags.Add(DipFlags.NotOnSite);
        }

        if (await evidence.SignerRefusedAsync(signed.Signer, command.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(DipFlags.SignerNotAllowed);
        }

        var provenance = new DipProvenance
        {
            SiteId = command.SiteId,
            SignerId = signed.Signer,
            DeviceId = command.DeviceId,
            EnvelopeId = signed.EnvelopeId,
            CommandId = command.CommandId,
            RecordHash = signed.PayloadHash,
        };
        var entry = new DipEntry { Id = new DipId(signed.Record.DipId), Measure = measure, Read = read with { Flags = flags }, Provenance = provenance };
        var dip = FuelDip.Record(clock, tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."), entry);
        await dips.AddAsync(dip, cancellationToken).ConfigureAwait(false);
        return flags.Count == 0 ? new HandlerOutcome.Accepted(dip.Id.Value) : new HandlerOutcome.Conflict(dip.Id.Value, flags);
    }

    /// <summary>A dip record with its signed payload; the envelope's members are read once Trust's rules are known to hold.</summary>
    private sealed record SignedDip(DipRecord Record, SignedPayload Payload)
    {
        public Guid EnvelopeId =>
            Payload.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

        public string PayloadHash => Payload.Envelope.GetProperty("payloadHash").GetString()!;

        public Guid Signer => Guid.Parse(Payload.Envelope.GetProperty("signer").GetProperty("userId").GetString()!);
    }
}
