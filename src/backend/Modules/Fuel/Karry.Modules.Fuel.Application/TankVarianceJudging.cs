using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// RULE-FUEL-04 kept in step with the records (US-P3-FUEL-04 AC3, ADR-0046 §3): when a dip, a delivery, a refuel or an
/// other use arrives, the site day it belongs to, and the next day with a dip (whose figures it may change, since that day
/// opens from the last measure before it), are reconciled again; the days between have no closing, so hold no flag.
/// One flag per storage and day is opened, or closed as re-evaluated, in the upload's transaction. A tablet that
/// syncs a day late therefore raises or clears the flag of that day. Nothing is judged for a day with no opening or no
/// closing measure.
/// </summary>
public sealed class TankVarianceJudging(ReconciliationOperations reconciliations, StockReadings readings, IIntegrityFlags integrity)
{
    /// <summary>What a flag of this rule is about: one storage on one site day.</summary>
    public const string Subject = "fuel_storage_day";

    /// <summary>The ID of the subject of a storage's day: the same for the same storage and day, whoever asks.</summary>
    public static Guid SubjectId(StorageId storage, DateOnly day) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{storage.Value:N}:{day:yyyy-MM-dd}"))[..16]);

    public async Task JudgeAsync(FuelStorage storage, DateTimeOffset at, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(transaction);
        var zone = await readings.ZoneOfAsync(storage, cancellationToken).ConfigureAwait(false);
        var day = SiteDay.Of(at, zone);
        var next = await readings.NextDippedDayAsync(storage.Id, zone, day, cancellationToken).ConfigureAwait(false);
        foreach (var judged in next is { } later ? new[] { day, later } : [day])
        {
            var report = await reconciliations.ForStorageAsync(storage, judged, judged, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<Finding> findings = report.IsSuccess && Finding(storage, report.Value) is { } found ? [found] : [];
            await integrity.SyncAsync(
                transaction.Connection, transaction.Transaction,
                new RuleFindings(new FlagSubject(Subject, SubjectId(storage.Id, judged)), IntegrityRules.TankVariance, storage.SiteId, findings), cancellationToken).ConfigureAwait(false);
        }
    }

    private static Finding? Finding(FuelStorage storage, ReconciliationReport report)
    {
        if (report is not { Status: "reconciled", RuleEnabled: true, Result: { Exceeds: true } result })
        {
            return null;
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["storage"] = storage.Code,
            ["storageId"] = storage.Id.Value.ToString("D"),
            ["day"] = report.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["variance"] = result.Variance.ToString("0.##", CultureInfo.InvariantCulture),
            ["percent"] = result.VariancePercent?.ToString("0.###", CultureInfo.InvariantCulture) ?? "0",
            ["tolerance"] = report.TolerancePercent.ToString("0.##", CultureInfo.InvariantCulture),
            ["uncertainty"] = report.DipUncertainty.ToString("0.##", CultureInfo.InvariantCulture),
        };
        return new Finding(details["day"], [], [], details);
    }
}
