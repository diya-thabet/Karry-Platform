using System.Data.Common;
using System.Globalization;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// RULE-WB-06 for a site, judged when a controller decides on a reversal there, in the decision's transaction: every
/// weighmaster's rate over the last days against the site's median.
/// </summary>
public sealed class ReversalRateJudging(ITicketReversalStore reversals, IUserNames names, IIntegrityFlags integrity, TimeProvider clock)
{
    public async Task JudgeAsync(Guid siteId, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        var settings = await integrity.SettingsAsync(IntegrityRules.ReversalRate, cancellationToken).ConfigureAwait(false);
        var (days, factor, least) = (settings.Thresholds["windowDays"], settings.Thresholds["medianFactor"], settings.Thresholds["minReversals"]);
        var weighmasters = await reversals.RatesAsync(siteId, clock.GetUtcNow().AddDays(-(double)days), cancellationToken).ConfigureAwait(false);
        var anomalies = ReversalRates.Anomalies(weighmasters, factor, least).ToList();
        var known = await names.ByIdAsync([.. anomalies.Select(a => a.Weighmaster)], cancellationToken).ConfigureAwait(false);
        var median = ReversalRates.Median(weighmasters);
        var findings = anomalies.Select(a => new Finding(a.Weighmaster.ToString(), [], [], new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = known.GetValueOrDefault(a.Weighmaster, "—"),
            ["reversed"] = a.Reversed.ToString(CultureInfo.InvariantCulture),
            ["tickets"] = a.Tickets.ToString(CultureInfo.InvariantCulture),
            ["median"] = Percent(median),
            ["days"] = days.ToString(CultureInfo.InvariantCulture),
        })).ToList();
        await integrity.SyncAsync(
            connection, transaction,
            new RuleFindings(new FlagSubject(WeighbridgeRules.SiteSubject, siteId), IntegrityRules.ReversalRate, siteId, findings), cancellationToken)
            .ConfigureAwait(false);
    }

    private static string Percent(decimal rate) => Math.Round(rate * 100, 1, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
}
