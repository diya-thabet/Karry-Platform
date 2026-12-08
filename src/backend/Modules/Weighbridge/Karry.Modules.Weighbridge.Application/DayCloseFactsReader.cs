using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// Daily closes for other modules (the close's PDF), in the caller's unit of work (RLS). A ticket is never removed, so the
/// tickets of the day that came after the close are those of the day now, less those the close counted (kept or reversed).
/// </summary>
public sealed class DayCloseFactsReader(IDailyCloseStore closes) : IDayCloseFacts
{
    public async Task<DayCloseFacts?> FindAsync(Guid closeId, CancellationToken cancellationToken)
    {
        if (await closes.FindAsync(new DailyCloseId(closeId), cancellationToken).ConfigureAwait(false) is not { } close)
        {
            return null;
        }

        var day = new SiteDay { SiteId = close.SiteId, Day = close.Day, From = close.From, To = close.To };
        var now = await closes.TicketsAsync(day, cancellationToken).ConfigureAwait(false);
        var totals = close.Totals;
        return new DayCloseFacts
        {
            Id = close.Id.Value,
            SiteId = close.SiteId,
            Day = close.Day,
            ClosedAt = close.ClosedAt,
            Weighmaster = close.Weighmaster,
            Tickets = totals.Tickets,
            Reversed = totals.Reversed,
            NetKg = totals.NetKg,
            Products = Lines(totals.Products),
            Customers = Lines(totals.Customers),
            TotalsHash = close.TotalsHash,
            AfterClose = Math.Max(0, now.Count - totals.Tickets - totals.Reversed),
        };
    }

    private static CloseLineFacts[] Lines(IReadOnlyList<TotalLine> lines) => [.. lines.Select(l => new CloseLineFacts(l.Id, l.Tickets, l.NetKg))];
}
