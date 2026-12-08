using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// Judges an issued ticket against the weighbridge rules (US-P3-WB-04, ADR-0036 §3) in the upload's transaction, so the
/// ticket and its flags commit together. The truck's registry is read as it is when the ticket arrives.
/// </summary>
public sealed class TicketRuleJudging(ITruckStore trucks, IIntegrityFlags integrity)
{
    public async Task JudgeAsync(ScaleTicket ticket, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(transaction);
        var truck = await trucks.FindAsync(new TruckId(ticket.Parties.TruckId), cancellationToken).ConfigureAwait(false);
        if (truck is null)
        {
            return;
        }

        foreach (var (rule, finding) in await FindingsAsync(ticket, truck, cancellationToken).ConfigureAwait(false))
        {
            await integrity.SyncAsync(transaction.Connection, transaction.Transaction, new FlagSubject(WeighbridgeRules.TicketSubject, ticket.Id.Value), rule,
                ticket.SiteId, [finding], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<(string Rule, Finding Finding)>> FindingsAsync(ScaleTicket ticket, Truck truck, CancellationToken cancellationToken)
    {
        var found = new List<(string, Finding)>();
        var settings = await integrity.SettingsAsync(IntegrityRules.TareDeviation, cancellationToken).ConfigureAwait(false);
        var tolerance = settings.Thresholds["tolerancePercent"];
        if (TicketDetection.TareDeviation(TicketDetection.EmptyPass(ticket), truck.TareKg, tolerance) is { } percent)
        {
            var empty = TicketDetection.EmptyPass(ticket);
            found.Add((IntegrityRules.TareDeviation, About(truck, "tare", empty.PhotoSha256,
                ("measured", empty.Kg), ("registered", truck.TareKg!.Value), ("percent", percent), ("tolerance", tolerance))));
        }

        if (TicketDetection.OverPayload(ticket.Amounts.NetKg, truck.MaxPayloadKg))
        {
            found.Add((IntegrityRules.OverPayload, About(truck, "payload", ticket.SecondPass.PhotoSha256,
                ("net", ticket.Amounts.NetKg), ("payload", truck.MaxPayloadKg!.Value))));
        }

        return found;
    }

    private static Finding About(Truck truck, string key, string? photo, params (string Name, decimal Value)[] values)
    {
        var details = values.ToDictionary(v => v.Name, v => v.Value.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
        details["plate"] = truck.Plate;
        return new Finding(key, [new FlagSubject(WeighbridgeRules.TruckSubject, truck.Id.Value)], photo is null ? [] : [photo], details);
    }
}
