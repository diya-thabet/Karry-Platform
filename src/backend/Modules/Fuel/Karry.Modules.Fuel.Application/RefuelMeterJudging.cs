using System.Globalization;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>
/// RULE-FUEL-03 (US-P3-FUEL-03): the meter reading given at a refuel must fit what the machine's shift entries say, on either
/// side: not below the last value an entry showed before, not above the next one an entry showed after, within the company's
/// tolerance in the meter's own unit. A refuel with no reading, an unknown meter, or no entry to compare with judges nothing.
/// </summary>
public sealed class RefuelMeterJudging(IIntegrityFlags integrity, IShiftMeterReadings readings, IMeterDirectory meters)
{
    public async Task<RefuelFinding?> JudgeAsync(RefuelCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.MeterId is not { } meterId || check.MeterReading is not { } reading)
        {
            return null;
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.RefuelMeterMismatch, cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled || await meters.FindAsync(meterId, cancellationToken).ConfigureAwait(false) is not { } meter)
        {
            return null;
        }

        var tolerance = settings.Thresholds["meterTolerance"];
        var around = await readings.AroundAsync(check.AssetId, meter.Kind, check.At, cancellationToken).ConfigureAwait(false);
        return Mismatch(around, reading, tolerance) is { } expected
            ? new RefuelFinding(IntegrityRules.RefuelMeterMismatch, DispenseFlags.MeterMismatch, new Finding("meter", [], [], Details(reading, expected, tolerance)))
            : null;
    }

    /// <summary>The value the reading should not be below (or above), when it is off by more than the tolerance.</summary>
    private static decimal? Mismatch(MeterBracket around, decimal reading, decimal tolerance)
    {
        if (around.Before is { } before && reading < before.Value - tolerance)
        {
            return before.Value;
        }

        return around.After is { } after && reading > after.Value + tolerance ? after.Value : null;
    }

    private static Dictionary<string, string> Details(decimal reading, decimal expected, decimal tolerance) => new(StringComparer.Ordinal)
    {
        ["reading"] = reading.ToString("0.###", CultureInfo.InvariantCulture),
        ["expected"] = expected.ToString("0.###", CultureInfo.InvariantCulture),
        ["tolerance"] = tolerance.ToString("0.###", CultureInfo.InvariantCulture),
    };
}
