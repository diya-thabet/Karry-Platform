using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>A refuel of more than the machine's tank holds, as the review queue explains it.</summary>
public sealed record OverTankFinding
{
    public required Guid DispenseId { get; init; }

    public required Guid SiteId { get; init; }

    public required decimal Litres { get; init; }

    public required decimal TankLitres { get; init; }

    public required decimal MarginPercent { get; init; }
}

/// <summary>A delivery's note and dips, to be compared with the company's tolerance.</summary>
public sealed record DeliveryCheck
{
    public required Guid DeliveryId { get; init; }

    public required Guid SiteId { get; init; }

    public required decimal Delivered { get; init; }

    public decimal? Measured { get; init; }
}

/// <summary>A delivery whose note and dips differ by more than the tolerance, as the review queue explains it.</summary>
public sealed record DeliveryVarianceFinding
{
    public required DeliveryCheck Check { get; init; }

    public required decimal ToleranceIs { get; init; }
}

/// <summary>
/// Judges signed fuel records against the fuel rules (ADR-0046, ADR-0036 §3) in the upload's transaction, so the record and
/// its integrity flags commit together. A switched-off rule judges nothing and opens no flag.
/// </summary>
public sealed class FuelRuleJudging(IIntegrityFlags integrity, TankVarianceJudging tank, ConsumptionJudging consumption)
{
    /// <summary>Judges again a machine's consumption from a refuel just stored (RULE-FUEL-05, see <see cref="ConsumptionJudging"/>).</summary>
    public Task JudgeConsumptionAsync(ArrivingRefuel arriving, ISyncTransaction transaction, CancellationToken cancellationToken) =>
        consumption.JudgeAsync(arriving, transaction, cancellationToken);

    /// <summary>Reconciles again the days a record just stored belongs to, and keeps RULE-FUEL-04's flags in step (see <see cref="TankVarianceJudging"/>).</summary>
    public Task JudgeTankAsync(FuelStorage storage, DateTimeOffset at, ISyncTransaction transaction, CancellationToken cancellationToken) =>
        tank.JudgeAsync(storage, at, transaction, cancellationToken);

    public const string DispenseSubject = "fuel_dispense";

    /// <summary>The margin over a machine's tank before a refuel is flagged (RULE-FUEL-02), or none when the company switched the rule off.</summary>
    public async Task<decimal?> TankMarginAsync(CancellationToken cancellationToken)
    {
        var settings = await integrity.SettingsAsync(IntegrityRules.DispenseOverTank, cancellationToken).ConfigureAwait(false);
        return settings.Enabled ? settings.Thresholds["marginPercent"] : null;
    }

    public Task RaiseOverTankAsync(OverTankFinding finding, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(transaction);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["litres"] = finding.Litres.ToString("0.##", CultureInfo.InvariantCulture),
            ["tank"] = finding.TankLitres.ToString("0.##", CultureInfo.InvariantCulture),
            ["margin"] = finding.MarginPercent.ToString("0.#", CultureInfo.InvariantCulture),
        };
        return integrity.SyncAsync(
            transaction.Connection, transaction.Transaction,
            new RuleFindings(new FlagSubject(DispenseSubject, finding.DispenseId), IntegrityRules.DispenseOverTank, finding.SiteId, [new Finding("over-tank", [], [], details)]), cancellationToken);
    }

    public const string DeliverySubject = "fuel_delivery";

    /// <summary>The finding when the dips could be read and differ from the note by more than the company's tolerance (RULE-FUEL-01); none when they agree, could not be read, or the rule is off.</summary>
    public async Task<DeliveryVarianceFinding?> JudgeDeliveryAsync(DeliveryCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Measured is not { } measured)
        {
            return null;
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.DeliveryVariance, cancellationToken).ConfigureAwait(false);
        var tolerance = settings.Thresholds["variancePercent"];
        return settings.Enabled && DeliveryRules.Exceeds(check.Delivered, measured, tolerance) ? new DeliveryVarianceFinding { Check = check, ToleranceIs = tolerance } : null;
    }

    public Task RaiseDeliveryVarianceAsync(DeliveryVarianceFinding finding, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(transaction);
        var (check, measured) = (finding.Check, finding.Check.Measured.GetValueOrDefault());
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["delivered"] = check.Delivered.ToString("0.##", CultureInfo.InvariantCulture),
            ["measured"] = measured.ToString("0.##", CultureInfo.InvariantCulture),
            ["percent"] = DeliveryRules.VariancePercent(check.Delivered, measured).ToString("0.###", CultureInfo.InvariantCulture),
            ["tolerance"] = finding.ToleranceIs.ToString("0.#", CultureInfo.InvariantCulture),
        };
        return integrity.SyncAsync(
            transaction.Connection, transaction.Transaction,
            new RuleFindings(new FlagSubject(DeliverySubject, check.DeliveryId), IntegrityRules.DeliveryVariance, check.SiteId, [new Finding("variance", [], [], details)]), cancellationToken);
    }
}
