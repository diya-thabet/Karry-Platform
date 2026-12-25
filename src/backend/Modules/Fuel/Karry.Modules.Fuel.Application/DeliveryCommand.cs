using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// The delivery record an attendant or storekeeper signs on the tablet (US-P3-FUEL-02, ADR-0046): the supplier's note
/// (number, ordered and delivered litres), the dips before and after in whole millimetres, the temperature if taken, and
/// the photos of the note and of the supplier's meter. No litres of the dips: the server reads them from the table.
/// </summary>
public sealed partial record DeliveryRecord
{
    /// <summary>The record type the envelope names (version 1: a delivery is never changed).</summary>
    public const string Type = "fuel.delivery";

    /// <summary>The most litres one note holds (a road tanker is 40 000).</summary>
    public const decimal MaxLitres = 1_000_000m;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid DeliveryId { get; init; }

    public required Guid StorageId { get; init; }

    public required string Supplier { get; init; }

    public required string NoteNumber { get; init; }

    public required decimal OrderedLitres { get; init; }

    public required decimal DeliveredLitres { get; init; }

    public required int DipBeforeMm { get; init; }

    public required int DipAfterMm { get; init; }

    public decimal? TemperatureC { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string NotePhoto { get; init; }

    public string? MeterPhoto { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types and ranges right), else null.</summary>
    public static DeliveryRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<DeliveryRecord>(Strict) : null;
            return record?.IsWellFormed() == true ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DeliveryNote Note() => new() { Supplier = Supplier.Trim(), NoteNumber = NoteNumber.Trim(), OrderedLitres = OrderedLitres, DeliveredLitres = DeliveredLitres };

    public DeliveryMeasure Measure() => new()
    {
        StorageId = new StorageId(StorageId),
        At = At,
        DipBeforeMm = DipBeforeMm,
        DipAfterMm = DipAfterMm,
        TemperatureC = TemperatureC,
        NotePhoto = NotePhoto,
        MeterPhoto = MeterPhoto,
    };

    private bool IsWellFormed() => HasNote() && HasMeasure();

    private bool HasNote() => Text(Supplier, 100) && Text(NoteNumber, 40) && IsLitres(OrderedLitres, 0) && IsLitres(DeliveredLitres, 1);

    private bool HasMeasure() => HasDips() && HasTemperature() && HasPhotos();

    private bool HasTemperature() => TemperatureC is null or (>= -30m and <= 80m);

    private bool HasDips() => IsDip(DipBeforeMm) && IsDip(DipAfterMm);

    private bool HasPhotos() => IsHash(NotePhoto) && (MeterPhoto is null || IsHash(MeterPhoto));

    private static bool IsDip(int mm) => mm is >= 0 and <= DipRecord.MaxMm;

    private static bool IsHash(string value) => EvidenceHash().IsMatch(value);

    private static bool Text(string value, int max) => value.Trim().Length is > 0 && value.Trim().Length <= max;

    private static bool IsLitres(decimal litres, decimal min) => litres >= min && litres <= MaxLitres && decimal.Round(litres, 2) == litres;

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceHash();
}

/// <summary>Persistence port of deliveries (append-only), joined to the upload's transaction.</summary>
public interface IDeliveryStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<FuelDelivery?> FindAsync(DeliveryId id, CancellationToken cancellationToken);

    /// <summary>The storage's deliveries, newest first.</summary>
    Task<IReadOnlyList<FuelDelivery>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken);

    Task AddAsync(FuelDelivery delivery, CancellationToken cancellationToken);
}

/// <summary>
/// <c>fuel.delivery.record.v1</c> (US-P3-FUEL-02 AC1, ADR-0046): a signed delivery. Like a dip, it is kept whatever
/// is off (no table, a dip outside it, another site's storage, a signer no longer allowed), with flags; the variance
/// between the note and the dips is P3.10's rule (RULE-FUEL-01), computed from what is stored here.
/// </summary>
public sealed class RecordDelivery(IDeliveryStore deliveries, IStorageStore storages, FuelEvidence evidence, DipLitres litres, FuelRuleJudging judging, TimeProvider clock, ITenantContext tenant) : ISyncCommandHandler
{
    public const string Name = "fuel.delivery.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("fuel.delivery_invalid", Retryable: false);

    /// <summary>Another signed record already has this delivery's ID.</summary>
    public static readonly HandlerOutcome.Rejected DeliveryExists = new("fuel.delivery_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!command.Payload.TryGetProperty("record", out var json) || DeliveryRecord.Read(json) is not { } record)
        {
            return Invalid;
        }

        var (signed, problem) = SignedFuel.Bind(command.Payload, new SignedRecordKey(DeliveryRecord.Type, record.DeliveryId, 1), Invalid);
        if (signed is null)
        {
            return problem!;
        }

        await deliveries.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await deliveries.FindAsync(new DeliveryId(record.DeliveryId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == signed.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : DeliveryExists;
        }

        var storage = await storages.FindAsync(new StorageId(record.StorageId), cancellationToken).ConfigureAwait(false);
        if (storage is null)
        {
            return RecordDip.StorageUnknown;
        }

        var refused = await evidence.RecordAsync(command, transaction, signed.Payload, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        var outcome = await StoredAsync(new SignedDelivery(record, signed), new FuelUpload(command, storage, transaction), cancellationToken).ConfigureAwait(false);
        await judging.JudgeTankAsync(storage, record.At, transaction, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private async Task<HandlerOutcome> StoredAsync(SignedDelivery signed, FuelUpload upload, CancellationToken cancellationToken)
    {
        var (command, storage, transaction) = upload;
        var (record, fuel) = (signed.Record, signed.Fuel);
        var measure = record.Measure();
        var read = await litres.ReadAsync(measure, command.SiteId, cancellationToken).ConfigureAwait(false);
        var flags = (await evidence.CircumstanceFlagsAsync(new SignedAt(storage, command, fuel), cancellationToken).ConfigureAwait(false)).ToList();
        var variance = await judging.JudgeDeliveryAsync(
            new DeliveryCheck { DeliveryId = record.DeliveryId, SiteId = command.SiteId, Delivered = record.DeliveredLitres, Measured = read.Measured }, cancellationToken).ConfigureAwait(false);
        if (variance is not null)
        {
            flags.Add(DeliveryFlags.VarianceFromDips);
        }

        var entry = new DeliveryEntry
        {
            Id = new DeliveryId(record.DeliveryId),
            Note = record.Note(),
            Measure = measure,
            Read = read with { Flags = [.. read.Flags, .. flags] },
            Provenance = fuel.ProvenanceOf(command),
        };
        var delivery = FuelDelivery.Record(clock, tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."), entry);
        await deliveries.AddAsync(delivery, cancellationToken).ConfigureAwait(false);
        if (variance is not null)
        {
            await judging.RaiseDeliveryVarianceAsync(variance, transaction, cancellationToken).ConfigureAwait(false);
        }

        return delivery.Flags.Count == 0 ? new HandlerOutcome.Accepted(delivery.Id.Value) : new HandlerOutcome.Conflict(delivery.Id.Value, delivery.Flags);
    }

    private sealed record SignedDelivery(DeliveryRecord Record, SignedFuel Fuel);
}
