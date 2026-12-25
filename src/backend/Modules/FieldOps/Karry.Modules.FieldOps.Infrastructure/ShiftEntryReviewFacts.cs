using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.FieldOps.Infrastructure;

/// <summary>
/// What Verification asks about shift entries (ADR-0037 §1, §4): whether a person drove a machine during the time an
/// entry covers (a segment runs as for OVERLAP, <see cref="ShiftEntryRules.RunsUntil"/>), and a controller's correction
/// applied as a new version. Row-level security keeps both in the company.
/// </summary>
internal sealed class ShiftEntryReviewFacts(
    FieldOpsDbContext db, IShiftEntryStore store, IMeterEvents meterEvents, IIntegrityFlags integrity, TimeProvider clock) : IReviewableRecords
{
    /// <summary>The fields a controller may correct (US-P2-VER-04 AC1): the meter values and the fuel levels.</summary>
    public static readonly IReadOnlyList<string> Correctable = ["startValue", "endValue", "fuelStartPercent", "fuelEndPercent"];

    public string RecordType => ReviewRecordTypes.ShiftEntry;

    public async Task<bool> OperatedAsync(Guid person, Guid assetId, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        // A segment that started more than a run before the window cannot reach into it; one starting after it cannot either.
        var earliest = from - ShiftEntryRules.MaxOpenRun - ShiftEntryRules.MaxOpenRun;
        var latest = to ?? from + ShiftEntryRules.MaxOpenRun;
        var versions = await db.ShiftEntries.AsNoTracking()
            .Where(e => e.OperatorId == person && e.AssetId == assetId && e.StartedAt >= earliest && e.StartedAt < latest)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return versions
            .GroupBy(e => e.RootId)
            .Select(g => g.MaxBy(e => e.Version)!)
            .Any(e => ShiftEntryRules.Overlaps(e.StartedAt, ShiftEntryRules.RunsUntil(e), from, to));
    }

    public async Task<CorrectionOutcome> CorrectAsync(DbConnection connection, DbTransaction transaction, CorrectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var joined = new Joined(connection, transaction);
        await store.JoinAsync(joined, cancellationToken).ConfigureAwait(false);
        var latest = await store.LatestAsync(request.RecordId, cancellationToken).ConfigureAwait(false);
        if (latest is null || latest.Version != request.Version)
        {
            return new CorrectionOutcome.Moved();
        }

        var values = CorrectedValues(latest, request.Fields);
        if (!values.IsSuccess)
        {
            return new CorrectionOutcome.Refused(values.Error.Code, values.Error.Message);
        }

        var changes = Changes(latest, values.Value);
        if (changes.Count == 0)
        {
            return new CorrectionOutcome.Refused("verification.nothing_corrected", "The values are the ones already signed.");
        }

        var corrected = Copy(latest, values.Value, request);
        store.Add(corrected);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        await ReevaluateAsync(joined, corrected, cancellationToken).ConfigureAwait(false);
        return new CorrectionOutcome.Corrected(corrected.Version, Hash(corrected), changes, Material(latest, corrected, request.Thresholds));
    }

    /// <summary>The values a correction may change: the readings and the fuel levels (an end's only once the entry has one).</summary>
    private sealed record Values(decimal StartValue, decimal? EndValue, int FuelStart, int? FuelEnd);

    /// <summary>The signed values with the corrected fields applied; a refusal for a field or value the entry cannot take.</summary>
    private static Result<Values> CorrectedValues(ShiftEntryVersion latest, IReadOnlyDictionary<string, string> fields)
    {
        if (fields.Count == 0 || fields.Keys.Any(f => !Correctable.Contains(f)))
        {
            return Error.Validation("verification.field_not_correctable", $"Only {string.Join(", ", Correctable)} are corrected.");
        }

        var values = new Values(latest.StartValue, latest.EndValue, latest.FuelStartPercent, latest.FuelEndPercent);
        foreach (var (field, text) in fields)
        {
            if (With(values, latest, field, text) is not { } next)
            {
                return Error.Validation("verification.value_invalid", $"{field}: {text} is not a value this entry can take.");
            }

            values = next;
        }

        return values;
    }

    /// <summary>One field's new value, or null when the entry cannot take it.</summary>
    private static Values? With(Values values, ShiftEntryVersion latest, string field, string text) => field switch
    {
        "startValue" => ShiftEntryRules.TryParseMeterValue(text, out var start) ? values with { StartValue = start } : null,
        "endValue" => latest.EndValue is not null && ShiftEntryRules.TryParseMeterValue(text, out var end) ? values with { EndValue = end } : null,
        "fuelStartPercent" => Percent(text) is { } fuelStart ? values with { FuelStart = fuelStart } : null,
        "fuelEndPercent" => latest.FuelEndPercent is not null && Percent(text) is { } fuelEnd ? values with { FuelEnd = fuelEnd } : null,
        _ => null,
    };

    /// <summary>A whole percentage from 0 to 100.</summary>
    private static int? Percent(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) && percent <= 100 ? percent : null;

    /// <summary>The fields whose value differs, each with its value before and after, as the records write them.</summary>
    private static List<FieldChange> Changes(ShiftEntryVersion latest, Values values)
    {
        (string Field, string? Before, string? After)[] pairs =
        [
            ("startValue", Meter(latest.StartValue), Meter(values.StartValue)),
            ("endValue", Meter(latest.EndValue), Meter(values.EndValue)),
            ("fuelStartPercent", Whole(latest.FuelStartPercent), Whole(values.FuelStart)),
            ("fuelEndPercent", Whole(latest.FuelEndPercent), Whole(values.FuelEnd)),
        ];
        return [.. pairs.Where(p => p.Before != p.After).Select(p => new FieldChange(p.Field, p.Before, p.After))];
    }

    /// <summary>
    /// The corrected values are what the meter's continuity and the entry's Δ are judged on from now (ADR-0036), in the
    /// correction's transaction.
    /// </summary>
    private async Task ReevaluateAsync(Joined joined, ShiftEntryVersion corrected, CancellationToken cancellationToken)
    {
        await IntegrityFindings.SyncContinuityAsync(
            new FindingsTarget(store, integrity, joined), meterEvents, new MeterAt(corrected.MeterId, corrected.MeterKind, corrected.SiteId), cancellationToken)
            .ConfigureAwait(false);
        if (corrected.EndValue is null)
        {
            return;
        }

        var tolerance = (await integrity.SettingsAsync(IntegrityRules.Delta, cancellationToken).ConfigureAwait(false)).Thresholds["toleranceHours"];
        await integrity.SyncAsync(
            joined.Connection, joined.Transaction,
            new RuleFindings(new FlagSubject(IntegrityFindings.ShiftEntry, corrected.RootId), IntegrityRules.Delta, corrected.SiteId, IntegrityFindings.Delta(corrected, tolerance)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Beyond the four-eyes thresholds of the item's policy (US-P2-VER-04 AC3): the entry's Δ moves by more than the
    /// hours on an hour meter, or by more than the share of the signed Δ on any meter.
    /// </summary>
    public static bool Material(ShiftEntryVersion signed, ShiftEntryVersion corrected, CorrectionThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(signed);
        ArgumentNullException.ThrowIfNull(corrected);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (signed.EndValue is not { } signedEnd || corrected.EndValue is not { } correctedEnd)
        {
            return signed.StartValue != corrected.StartValue && Math.Abs(signed.StartValue - corrected.StartValue) > (signed.MeterKind == "hours" ? thresholds.Hours : 0m);
        }

        var signedDelta = signedEnd - signed.StartValue;
        var moved = Math.Abs(correctedEnd - corrected.StartValue - signedDelta);
        return (signed.MeterKind == "hours" && moved > thresholds.Hours) || moved > Math.Abs(signedDelta) * thresholds.Share;
    }

    private ShiftEntryVersion Copy(ShiftEntryVersion v, Values values, CorrectionRequest request) => new()
    {
        TenantId = v.TenantId,
        RootId = v.RootId,
        Version = request.Version + 1,
        Status = v.Status,
        SiteId = v.SiteId,
        AssetId = v.AssetId,
        MeterId = v.MeterId,
        MeterKind = v.MeterKind,
        OperatorId = v.OperatorId,
        SegmentNo = v.SegmentNo,
        PreviousRootId = v.PreviousRootId,
        ShiftDate = v.ShiftDate,
        ShiftCode = v.ShiftCode,
        ShiftStartsAt = v.ShiftStartsAt,
        ShiftEndsAt = v.ShiftEndsAt,
        StartedAt = v.StartedAt,
        StartValue = values.StartValue,
        StartPosition = v.StartPosition,
        FuelStartPercent = values.FuelStart,
        StartPhoto = v.StartPhoto,
        EndedAt = v.EndedAt,
        EndValue = values.EndValue,
        EndPosition = v.EndPosition,
        FuelEndPercent = values.FuelEnd,
        EndPhoto = v.EndPhoto,
        Stoppages = v.Stoppages,
        Remarks = v.Remarks,
        Estimated = v.Estimated,
        Flags = v.Flags,
        EnvelopeId = Guid.Empty,
        CommandId = Guid.CreateVersion7(),
        DeviceId = Guid.Empty,
        ReceivedAt = clock.GetUtcNow(),
        CorrectedBy = request.Actor,
        CorrectionReason = request.Reason,
    };

    /// <summary>The corrected version's hash (no device signed it): RFC 8785 of its values, as the ledger keeps it.</summary>
    private static string Hash(ShiftEntryVersion v)
    {
        var record = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rootId"] = v.RootId.ToString("D"),
            ["version"] = v.Version,
            ["startedAt"] = v.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["startValue"] = Meter(v.StartValue),
            ["fuelStartPercent"] = v.FuelStartPercent,
            ["endedAt"] = v.EndedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["endValue"] = Meter(v.EndValue),
            ["fuelEndPercent"] = v.FuelEndPercent,
            ["correctedBy"] = v.CorrectedBy,
            ["correctionReason"] = v.CorrectionReason,
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(record));
        return SignatureEnvelopes.PayloadHash(document.RootElement);
    }

    private static string? Meter(decimal? value) => value?.ToString("0.0", CultureInfo.InvariantCulture);

    private static string? Whole(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}
