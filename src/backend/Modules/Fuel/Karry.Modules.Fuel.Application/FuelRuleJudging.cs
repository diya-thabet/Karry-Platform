using Karry.BuildingBlocks.Sync;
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

/// <summary>
/// Judges signed fuel records against the fuel rules (ADR-0046, ADR-0036 §3) in the upload's transaction, so the record and
/// its integrity flags commit together. A switched-off rule judges nothing and opens no flag.
/// </summary>
public sealed class FuelRuleJudging(IIntegrityFlags integrity)
{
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
            ["litres"] = finding.Litres.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            ["tank"] = finding.TankLitres.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            ["margin"] = finding.MarginPercent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
        };
        return integrity.SyncAsync(
            transaction.Connection, transaction.Transaction, new FlagSubject(DispenseSubject, finding.DispenseId), IntegrityRules.DispenseOverTank,
            finding.SiteId, [new Finding("over-tank", [], [], details)], cancellationToken);
    }
}
