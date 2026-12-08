namespace Karry.Modules.Weighbridge.Domain;

/// <summary>What the weight rules find on a ticket (US-P3-WB-04 AC1), pure: the registry's values are given.</summary>
public static class TicketDetection
{
    /// <summary>
    /// RULE-WB-01: how far, in percent, the empty weighing is from the truck's registered tare, when beyond the
    /// tolerance; null within it, without a registered tare, or when the tare was the registered one (not weighed).
    /// </summary>
    public static decimal? TareDeviation(Pass empty, decimal? registeredKg, decimal tolerancePercent)
    {
        ArgumentNullException.ThrowIfNull(empty);
        if (registeredKg is not { } registered || empty.Source == WeightSource.StoredTare)
        {
            return null;
        }

        var percent = Math.Abs(empty.Kg - registered) / registered * 100m;
        return percent > tolerancePercent ? Math.Round(percent, 1, MidpointRounding.AwayFromZero) : null;
    }

    /// <summary>RULE-WB-02: the net is above the truck's legal payload; a truck without one is not judged.</summary>
    public static bool OverPayload(decimal netKg, decimal? maxPayloadKg) => netKg > maxPayloadKg;

    /// <summary>The empty weighing: before loading when the truck leaves with goods, after unloading when it brings them.</summary>
    public static Pass EmptyPass(ScaleTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return ticket.Direction == TicketDirection.Outbound ? ticket.FirstPass : ticket.SecondPass;
    }
}
