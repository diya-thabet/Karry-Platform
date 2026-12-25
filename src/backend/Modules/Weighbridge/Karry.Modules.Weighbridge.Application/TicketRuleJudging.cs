using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// Judges an issued ticket against the weighbridge rules (US-P3-WB-04, ADR-0036 §3) in the upload's transaction, so the
/// ticket and its flags commit together. The truck's registry is read as it is when the ticket arrives.
/// </summary>
public sealed class TicketRuleJudging(ITruckStore trucks, ITicketStore tickets, ISiteHours hours, IIntegrityFlags integrity)
{
    /// <summary>The rules the ticket was flagged by, for its review (US-P3-WB-04 AC2); a switched-off rule is none.</summary>
    public async Task<IReadOnlyList<string>> JudgeAsync(ScaleTicket ticket, JsonElement payload, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(transaction);
        var found = new List<(string Rule, Finding Finding)>();
        found.AddRange(UncapturedPhotos(ticket, payload));
        found.AddRange(Overridden(ticket));
        found.AddRange(await OutOfHoursAsync(ticket, cancellationToken).ConfigureAwait(false));
        if (await trucks.FindAsync(new TruckId(ticket.Parties.TruckId), cancellationToken).ConfigureAwait(false) is { } truck)
        {
            found.AddRange(await WeightFindingsAsync(ticket, truck, cancellationToken).ConfigureAwait(false));
        }

        var raised = new List<string>();
        // One call per rule: it gives everything the rule finds on the ticket now.
        foreach (var rule in found.GroupBy(f => f.Rule, f => f.Finding, StringComparer.Ordinal))
        {
            await integrity.SyncAsync(
                transaction.Connection, transaction.Transaction,
                new RuleFindings(new FlagSubject(WeighbridgeRules.TicketSubject, ticket.Id.Value), rule.Key, ticket.SiteId, [.. rule]), cancellationToken).ConfigureAwait(false);
            raised.Add(rule.Key);
        }

        if (await JudgeTurnaroundAsync(ticket, transaction, cancellationToken).ConfigureAwait(false))
        {
            raised.Add(IntegrityRules.QuickReturn);
        }

        return await RunningAsync(raised, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> RunningAsync(IReadOnlyList<string> rules, CancellationToken cancellationToken)
    {
        var running = new List<string>();
        foreach (var rule in rules)
        {
            if ((await integrity.SettingsAsync(rule, cancellationToken).ConfigureAwait(false)).Enabled)
            {
                running.Add(rule);
            }
        }

        return running;
    }

    /// <summary>
    /// RULE-WB-03 over the truck's departures around the ticket's: a ticket that arrives late is also the one before
    /// others already kept, so each of them is judged again.
    /// </summary>
    private async Task<bool> JudgeTurnaroundAsync(ScaleTicket ticket, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        if (ticket.Direction != TicketDirection.Outbound)
        {
            return false;
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.QuickReturn, cancellationToken).ConfigureAwait(false);
        var minimum = settings.Thresholds["minMinutes"];
        var within = TimeSpan.FromMinutes((double)minimum);
        var departures = await tickets.DeparturesAsync(ticket.Parties.TruckId, ticket.SecondPass.At, within, cancellationToken).ConfigureAwait(false);
        var late = false;
        foreach (var (before, after, minutes) in TicketDetection.QuickReturns(departures, minimum))
        {
            if (before.Id == ticket.Id || after.Id == ticket.Id)
            {
                var details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture),
                    ["minimum"] = minimum.ToString(CultureInfo.InvariantCulture),
                };
                var finding = new Finding(before.Id.Value.ToString(), [new FlagSubject(WeighbridgeRules.TicketSubject, before.Id.Value)], [], details);
                await integrity.SyncAsync(
                    transaction.Connection, transaction.Transaction,
                    new RuleFindings(new FlagSubject(WeighbridgeRules.TicketSubject, after.Id.Value), IntegrityRules.QuickReturn, after.SiteId, [finding]), cancellationToken).ConfigureAwait(false);
                late |= after.Id == ticket.Id;
            }
        }

        return late;
    }

    /// <summary>RULE-WB-05: a typed weight whose indicator photo has no capture record of the desk's camera.</summary>
    private static IEnumerable<(string, Finding)> UncapturedPhotos(ScaleTicket ticket, JsonElement payload)
    {
        foreach (var (part, pass) in new[] { ("first", ticket.FirstPass), ("second", ticket.SecondPass) })
        {
            if (pass is { Source: WeightSource.Manual, PhotoSha256: { } photo } && !SignedPayloads.HasCapture(payload, photo))
            {
                var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["part"] = part };
                yield return (IntegrityRules.WeightWithoutCapture, new Finding(part, [], [photo], details));
            }
        }
    }

    /// <summary>RULE-WB-04: the second pass, when the ticket is made, while the site was not working.</summary>
    private async Task<IReadOnlyList<(string Rule, Finding Finding)>> OutOfHoursAsync(ScaleTicket ticket, CancellationToken cancellationToken)
    {
        var settings = await integrity.SettingsAsync(IntegrityRules.OutOfHours, cancellationToken).ConfigureAwait(false);
        var margin = settings.Thresholds["hoursMarginMinutes"];
        var at = ticket.SecondPass.At;
        if (await hours.OpenAtAsync(ticket.SiteId, at, TimeSpan.FromMinutes((double)margin), cancellationToken).ConfigureAwait(false) is not false)
        {
            return [];
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["at"] = at.ToString("O", CultureInfo.InvariantCulture),
            ["margin"] = margin.ToString(CultureInfo.InvariantCulture),
        };
        return [(IntegrityRules.OutOfHours, new Finding("hours", [], [], details))];
    }

    /// <summary>RULE-WB-07: a blocked customer served on an override, with who allowed it and why.</summary>
    private static IEnumerable<(string, Finding)> Overridden(ScaleTicket ticket)
    {
        if (ticket is { Override: { } given, Parties.CustomerId: { } customer } && ticket.Flags.Contains(TicketFlags.BlockedCustomerOverride))
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["by"] = given.By, ["reason"] = given.Reason };
            yield return (IntegrityRules.BlockedCustomerOverride, new Finding("override", [new FlagSubject("customer", customer)], [], details));
        }
    }

    private async Task<IReadOnlyList<(string Rule, Finding Finding)>> WeightFindingsAsync(ScaleTicket ticket, Truck truck, CancellationToken cancellationToken)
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
