using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// The refuel record signed on the tablet (US-P3-FUEL-03, ADR-0046): the storage, the machine, the litres, the dispenser's
/// totalizer before and after with their photos, the machine's meter and its photo if taken. The receiver signs the same
/// record in the command's <c>coSignature</c> (ADR-0052); the record does not name them.
/// </summary>
public sealed partial record DispenseRecord
{
    /// <summary>The record type both envelopes name (version 1: a refuel is never changed).</summary>
    public const string Type = "fuel.dispense";

    /// <summary>The most litres one refuel holds.</summary>
    public const decimal MaxLitres = 50_000m;

    /// <summary>The highest totalizer or meter value accepted: beyond it is a typing mistake.</summary>
    public const decimal MaxReading = 999_999_999m;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public required Guid DispenseId { get; init; }

    public required Guid StorageId { get; init; }

    public required Guid AssetId { get; init; }

    public required decimal Litres { get; init; }

    public required decimal TotalizerBefore { get; init; }

    public required decimal TotalizerAfter { get; init; }

    public Guid? MeterId { get; init; }

    public decimal? MeterReading { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string TotalizerBeforePhoto { get; init; }

    public required string TotalizerAfterPhoto { get; init; }

    public string? MeterPhoto { get; init; }

    /// <summary>The record when it has exactly this shape (no other member, the types and ranges right), else null.</summary>
    public static DispenseRecord? Read(JsonElement json)
    {
        try
        {
            var record = json.ValueKind == JsonValueKind.Object ? json.Deserialize<DispenseRecord>(Strict) : null;
            return record?.IsWellFormed() == true ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DispenseMeasure Measure() => new() { StorageId = new StorageId(StorageId), AssetId = AssetId, At = At, Litres = Litres };

    public DispenseReadings Readings() => new() { TotalizerBefore = TotalizerBefore, TotalizerAfter = TotalizerAfter, MeterId = MeterId, MeterReading = MeterReading };

    public DispensePhotos Photos() => new() { TotalizerBefore = TotalizerBeforePhoto, TotalizerAfter = TotalizerAfterPhoto, Meter = MeterPhoto };

    private bool IsWellFormed() => HasQuantities() && HasMeter() && HasPhotos();

    private bool HasQuantities() => Litres is > 0 and <= MaxLitres && IsReading(Litres) && IsReading(TotalizerBefore) && IsReading(TotalizerAfter);

    private bool HasMeter() => (MeterId is null) == (MeterReading is null) && (MeterReading is not { } reading || IsReading(reading));

    private bool HasPhotos() => IsHash(TotalizerBeforePhoto) && IsHash(TotalizerAfterPhoto) && (MeterPhoto is null || IsHash(MeterPhoto));

    private static bool IsReading(decimal value) => value is >= 0 and <= MaxReading && decimal.Round(value, 2) == value;

    private static bool IsHash(string value) => EvidenceHash().IsMatch(value);

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceHash();
}

/// <summary>Persistence port of refuels (append-only), joined to the upload's transaction.</summary>
public interface IDispenseStore
{
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<FuelDispense?> FindAsync(DispenseId id, CancellationToken cancellationToken);

    /// <summary>The storage's refuels, newest first.</summary>
    Task<IReadOnlyList<FuelDispense>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken);

    /// <summary>The machine's refuels before the instant (of any storage), newest first.</summary>
    Task<IReadOnlyList<EarlierRefuel>> BeforeAsync(Guid assetId, DateTimeOffset until, int take, CancellationToken cancellationToken);

    /// <summary>Every machine's refuels from the instant on, oldest first.</summary>
    Task<IReadOnlyList<RecordedRefuel>> SinceAsync(DateTimeOffset since, CancellationToken cancellationToken);

    Task AddAsync(FuelDispense dispense, CancellationToken cancellationToken);
}

/// <summary>
/// <c>fuel.dispense.record.v1</c> (US-P3-FUEL-03, ADR-0046, ADR-0052): a refuel signed by the attendant and the receiver. Kept
/// whatever is off, with flags (a machine over its tank, unknown or on another site, a receiver not allowed or the
/// attendant themself); only a payload of the wrong shape, an envelope bound to another record, an envelope Trust
/// refuses, an unknown storage or an ID reused with other content is refused for good.
/// </summary>
public sealed class RecordDispense(IDispenseStore dispenses, IStorageStore storages, FuelEvidence evidence, IAssetDirectory assets, FuelRuleJudging judging, RefuelPatterns patterns, TimeProvider clock, ITenantContext tenant) : ISyncCommandHandler
{
    public const string Name = "fuel.dispense.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("fuel.dispense_invalid", Retryable: false);

    /// <summary>Another signed record already has this refuel's ID.</summary>
    public static readonly HandlerOutcome.Rejected DispenseExists = new("fuel.dispense_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (signed, problem) = Bind(command);
        if (signed is null)
        {
            return problem!;
        }

        await dispenses.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await ReplayAsync(signed, cancellationToken).ConfigureAwait(false) is { } replay)
        {
            return replay;
        }

        var storage = await storages.FindAsync(new StorageId(signed.Record.StorageId), cancellationToken).ConfigureAwait(false);
        if (storage is null)
        {
            return RecordDip.StorageUnknown;
        }

        var refused = await evidence.RecordBothAsync(command, transaction, (signed.First, signed.Second), cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        var outcome = await StoredAsync(signed, new FuelUpload(command, storage, transaction), cancellationToken).ConfigureAwait(false);
        await judging.JudgeTankAsync(storage, signed.Record.At, transaction, cancellationToken).ConfigureAwait(false);
        await judging.JudgeConsumptionAsync(new ArrivingRefuel(signed.Record.AssetId, signed.Record.At, command.SiteId), transaction, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>The record and both its envelopes, bound to each other; a final rejection when any is not right.</summary>
    private static (CoSigned? Signed, HandlerOutcome.Rejected? Problem) Bind(VerifiedCommand command)
    {
        if (!command.Payload.TryGetProperty("record", out var json) || DispenseRecord.Read(json) is not { } record)
        {
            return (null, Invalid);
        }

        var (first, second, problem) = SignedFuel.BindCo(command.Payload, new SignedRecordKey(DispenseRecord.Type, record.DispenseId, 1), Invalid);
        return first is null || second is null ? (null, problem) : (new CoSigned(record, first, second), null);
    }

    /// <summary>A refuel already stored: accepted again when it is the same envelope, refused when another record has the ID; null when new.</summary>
    private async Task<HandlerOutcome?> ReplayAsync(CoSigned signed, CancellationToken cancellationToken)
    {
        var stored = await dispenses.FindAsync(new DispenseId(signed.Record.DispenseId), cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return null;
        }

        return stored.EnvelopeId == signed.First.EnvelopeId ? new HandlerOutcome.Accepted(stored.Id.Value) : DispenseExists;
    }

    private async Task<HandlerOutcome> StoredAsync(CoSigned signed, FuelUpload upload, CancellationToken cancellationToken)
    {
        var (command, storage, transaction) = upload;
        var record = signed.Record;
        var circumstances = await evidence.CircumstanceFlagsAsync(new SignedAt(storage, command, signed.First), cancellationToken).ConfigureAwait(false);
        var flags = new List<string>(circumstances);
        flags.AddRange(await ReceiverFlagsAsync(signed, command, cancellationToken).ConfigureAwait(false));
        var margin = await judging.TankMarginAsync(cancellationToken).ConfigureAwait(false);
        var machine = await MachineAsync(record, command, margin, cancellationToken).ConfigureAwait(false);
        flags.AddRange(machine.Flags);
        var check = new RefuelCheck
        {
            DispenseId = record.DispenseId,
            SiteId = command.SiteId,
            AssetId = record.AssetId,
            At = record.At,
            Litres = record.Litres,
            MeterId = record.MeterId,
            MeterReading = record.MeterReading,
            TankLitres = machine.TankLitres,
        };
        var found = await patterns.JudgeAsync(check, cancellationToken).ConfigureAwait(false);
        flags.AddRange(found.Select(f => f.Flag));
        var entry = new DispenseEntry
        {
            Id = new DispenseId(record.DispenseId),
            Measure = record.Measure(),
            Readings = record.Readings(),
            Photos = record.Photos(),
            Provenance = signed.First.ProvenanceOf(command),
            Receiver = new DispenseReceiver { UserId = signed.Second.Signer, EnvelopeId = signed.Second.EnvelopeId },
            Flags = flags,
        };
        var dispense = FuelDispense.Record(clock, tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."), entry);
        await dispenses.AddAsync(dispense, cancellationToken).ConfigureAwait(false);
        await patterns.RaiseAsync(check, found, transaction, cancellationToken).ConfigureAwait(false);
        if (machine is { Over: { } over })
        {
            await judging.RaiseOverTankAsync(over with { DispenseId = dispense.Id.Value, SiteId = command.SiteId }, transaction, cancellationToken).ConfigureAwait(false);
        }

        return flags.Count == 0 ? new HandlerOutcome.Accepted(dispense.Id.Value) : new HandlerOutcome.Conflict(dispense.Id.Value, flags);
    }

    /// <summary>The receiver is a second person who may sign on the site.</summary>
    private async Task<IEnumerable<string>> ReceiverFlagsAsync(CoSigned signed, VerifiedCommand command, CancellationToken cancellationToken)
    {
        var flags = new List<string>();
        if (signed.Second.Signer == signed.First.Signer)
        {
            flags.Add(DispenseFlags.ReceiverIsAttendant);
        }

        if (await evidence.SignerRefusedAsync(signed.Second.Signer, command.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(DispenseFlags.ReceiverNotAllowed);
        }

        return flags;
    }

    /// <summary>The machine is known, was on this site, and was not given more than its tank holds, beyond the company's margin (RULE-FUEL-02; no margin: the rule is off).</summary>
    private async Task<MachineCheck> MachineAsync(DispenseRecord record, VerifiedCommand command, decimal? margin, CancellationToken cancellationToken)
    {
        if (await assets.FindAsync(record.AssetId, cancellationToken).ConfigureAwait(false) is not { } machine)
        {
            return new MachineCheck { Flags = [DispenseFlags.AssetUnknown] };
        }

        var flags = new List<string>();
        if (machine.SiteAt(record.At) != command.SiteId)
        {
            flags.Add(DispenseFlags.AssetNotOnSite);
        }

        if (margin is not { } allowed || machine.FuelTankLitres is not { } tank || !DispenseRules.IsOverTank(record.Litres, tank, allowed))
        {
            return new MachineCheck { Flags = flags, TankLitres = machine.FuelTankLitres };
        }

        flags.Add(DispenseFlags.OverTank);
        return new MachineCheck { Flags = flags, TankLitres = tank, Over = new OverTankFinding { DispenseId = record.DispenseId, SiteId = command.SiteId, Litres = record.Litres, TankLitres = tank, MarginPercent = allowed } };
    }

    /// <summary>What the machine's record says of a refuel: the flags, and the finding when it is over the tank.</summary>
    private sealed record MachineCheck
    {
        public required IReadOnlyList<string> Flags { get; init; }

        public decimal? TankLitres { get; init; }

        public OverTankFinding? Over { get; init; }
    }

    private sealed record CoSigned(DispenseRecord Record, SignedFuel First, SignedFuel Second);
}
