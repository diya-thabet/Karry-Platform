using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>An earlier refuel of the same machine, as the patterns see it.</summary>
public sealed record EarlierRefuel(DateTimeOffset At, decimal Litres, Guid? MeterId, decimal? MeterReading);

/// <summary>A refuel that has just been signed, to be judged against the machine's earlier ones and the site's hours.</summary>
public sealed record RefuelCheck
{
    public required Guid DispenseId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid AssetId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal Litres { get; init; }

    public Guid? MeterId { get; init; }

    public decimal? MeterReading { get; init; }

    public decimal? TankLitres { get; init; }
}

/// <summary>One rule's finding on a refuel: the rule, the flag the record carries, and what the review queue explains.</summary>
public sealed record RefuelFinding(string Rule, string Flag, Finding Finding);

/// <summary>
/// The rules of a refuel that look beyond the record (US-P3-FUEL-03, ADR-0036 §3): RULE-FUEL-03 (through <see cref="RefuelMeterJudging"/>), RULE-FUEL-07 (the site was not
/// working), RULE-FUEL-06 (the meter has barely moved since the machine's last refuel) and RULE-FUEL-08 (several small
/// refuels of one machine in a short time). Judged when the refuel arrives, against the refuels already kept; a refuel that
/// arrives later does not re-judge the ones after it. A switched-off rule judges nothing.
/// </summary>
public sealed class RefuelPatterns(IIntegrityFlags integrity, IDispenseStore dispenses, ISiteHours hours, RefuelMeterJudging meter)
{
    /// <summary>How many earlier refuels of the machine are looked at.</summary>
    private const int Lookback = 50;

    public async Task<IReadOnlyList<RefuelFinding>> JudgeAsync(RefuelCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        var earlier = await dispenses.BeforeAsync(check.AssetId, check.At, Lookback, cancellationToken).ConfigureAwait(false);
        var found = new List<RefuelFinding?>
        {
            await OutOfHoursAsync(check, cancellationToken).ConfigureAwait(false),
            await NoUsageAsync(check, earlier, cancellationToken).ConfigureAwait(false),
            await FrequentSmallAsync(check, earlier, cancellationToken).ConfigureAwait(false),
            await meter.JudgeAsync(check, cancellationToken).ConfigureAwait(false),
        };
        return [.. found.OfType<RefuelFinding>()];
    }

    /// <summary>Opens the integrity flags of the findings, in the upload's transaction.</summary>
    public async Task RaiseAsync(RefuelCheck check, IReadOnlyList<RefuelFinding> findings, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(transaction);
        foreach (var finding in findings)
        {
            await integrity.SyncAsync(
                transaction.Connection, transaction.Transaction,
                new RuleFindings(new FlagSubject(FuelRuleJudging.DispenseSubject, check.DispenseId), finding.Rule, check.SiteId, [finding.Finding]), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<RefuelFinding?> OutOfHoursAsync(RefuelCheck check, CancellationToken cancellationToken)
    {
        var settings = await integrity.SettingsAsync(IntegrityRules.RefuelOutOfHours, cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled)
        {
            return null;
        }

        var margin = settings.Thresholds["hoursMarginMinutes"];
        if (await hours.OpenAtAsync(check.SiteId, check.At, TimeSpan.FromMinutes((double)margin), cancellationToken).ConfigureAwait(false) is not false)
        {
            return null;
        }

        return Found(IntegrityRules.RefuelOutOfHours, DispenseFlags.OutOfHours, "hours", ("at", check.At.ToString("O", CultureInfo.InvariantCulture)), ("margin", Number(margin)));
    }

    private async Task<RefuelFinding?> NoUsageAsync(RefuelCheck check, IReadOnlyList<EarlierRefuel> earlier, CancellationToken cancellationToken)
    {
        if (check.MeterId is null || check.MeterReading is not { } current)
        {
            return null;
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.NoUsageSinceLastRefuel, cancellationToken).ConfigureAwait(false);
        var last = earlier.FirstOrDefault(e => e.MeterId == check.MeterId && e.MeterReading is not null);
        if (!settings.Enabled || last?.MeterReading is not { } previous)
        {
            return null;
        }

        var used = current - previous;
        var minimum = settings.Thresholds["minUsage"];
        return used >= 0 && used < minimum
            ? Found(IntegrityRules.NoUsageSinceLastRefuel, DispenseFlags.NoUsage, "usage", ("previous", Number(previous)), ("current", Number(current)), ("used", Number(used)), ("minimum", Number(minimum)))
            : null;
    }

    private async Task<RefuelFinding?> FrequentSmallAsync(RefuelCheck check, IReadOnlyList<EarlierRefuel> earlier, CancellationToken cancellationToken)
    {
        if (check.TankLitres is not { } tank)
        {
            return null;
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.FrequentSmallRefuels, cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled)
        {
            return null;
        }

        var (small, window, needed) = (tank * settings.Thresholds["smallPercent"] / 100m, TimeSpan.FromHours((double)settings.Thresholds["windowHours"]), settings.Thresholds["minRefuels"]);
        if (check.Litres >= small)
        {
            return null;
        }

        var count = 1 + earlier.Count(e => e.Litres < small && check.At - e.At <= window);
        return count >= needed
            ? Found(IntegrityRules.FrequentSmallRefuels, DispenseFlags.FrequentSmall, "small", ("count", Number(count)), ("hours", Number(settings.Thresholds["windowHours"])), ("small", Number(small)))
            : null;
    }

    private static RefuelFinding Found(string rule, string flag, string key, params (string Name, string Value)[] details) =>
        new(rule, flag, new Finding(key, [], [], details.ToDictionary(d => d.Name, d => d.Value, StringComparer.Ordinal)));

    private static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
