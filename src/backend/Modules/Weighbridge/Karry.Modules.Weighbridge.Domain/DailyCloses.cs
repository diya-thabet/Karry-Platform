using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Domain;

public readonly record struct DailyCloseId(Guid Value) : IEntityId<DailyCloseId>
{
    public static DailyCloseId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A ticket of a site's day as a total reads it: its product, its customer (none for a walk-in sale), its net, and whether its reversal is effective.</summary>
public sealed record DayTicket
{
    public required Guid ProductId { get; init; }

    public Guid? CustomerId { get; init; }

    public required long NetKg { get; init; }

    public bool Reversed { get; init; }
}

/// <summary>One line of a day's totals: a product or a customer (null: walk-in sales), its tickets and their net in whole kg.</summary>
public sealed record TotalLine
{
    public Guid? Id { get; init; }

    public required int Tickets { get; init; }

    public required long NetKg { get; init; }
}

/// <summary>
/// A site's day as the close signs it (ADR-0051 §6): the tickets that count and their net in whole kg (integers, so the
/// signed JSON reads the same on every side), the tickets taken out by an effective reversal, and the lines per product
/// and per customer, sorted so the totals hash the same wherever they are built.
/// </summary>
public sealed record DayTotals
{
    public required int Tickets { get; init; }

    /// <summary>The day's tickets whose reversal is effective: they and their reversal weigh zero together.</summary>
    public required int Reversed { get; init; }

    public required long NetKg { get; init; }

    public required IReadOnlyList<TotalLine> Products { get; init; }

    public required IReadOnlyList<TotalLine> Customers { get; init; }

    /// <summary>The totals of these tickets; an effectively reversed one counts only in <see cref="Reversed"/>.</summary>
    public static DayTotals Of(IReadOnlyCollection<DayTicket> tickets)
    {
        ArgumentNullException.ThrowIfNull(tickets);
        var counted = tickets.Where(t => !t.Reversed).ToList();
        return new DayTotals
        {
            Tickets = counted.Count,
            Reversed = tickets.Count - counted.Count,
            NetKg = counted.Sum(t => t.NetKg),
            Products = Lines(counted, t => t.ProductId),
            Customers = Lines(counted, t => t.CustomerId),
        };
    }

    private static List<TotalLine> Lines(List<DayTicket> tickets, Func<DayTicket, Guid?> key) =>
        [.. tickets.GroupBy(key)
            .Select(g => new TotalLine { Id = g.Key, Tickets = g.Count(), NetKg = g.Sum(t => t.NetKg) })
            .OrderBy(l => l.Id?.ToString("D") ?? string.Empty, StringComparer.Ordinal)];
}

/// <summary>A site's day on the site's clock, and the instants it covers: from its start, up to the next day's.</summary>
public sealed record SiteDay
{
    public required Guid SiteId { get; init; }

    public required DateOnly Day { get; init; }

    public required DateTimeOffset From { get; init; }

    public required DateTimeOffset To { get; init; }
}

/// <summary>
/// A close as the weighmaster signed it at the desk (ADR-0051 §6): its ID, the site's day, the totals and their hash, who
/// signed on which desk, the envelope and its record hash, and the sync command that brought it.
/// </summary>
public sealed record CloseRequest
{
    public required DailyCloseId Id { get; init; }

    public required SiteDay Day { get; init; }

    public required DayTotals Totals { get; init; }

    public required string TotalsHash { get; init; }

    public required Guid Weighmaster { get; init; }

    public required Guid DeviceId { get; init; }

    public required Guid EnvelopeId { get; init; }

    public required Guid CommandId { get; init; }

    public required string RecordHash { get; init; }
}

[EventType("weighbridge.day_closed.v1")]
[AuditSubject("daily_close", nameof(CloseId))]
public sealed record DayClosed : DomainEvent
{
    public required Guid CloseId { get; init; }

    public required Guid SiteId { get; init; }

    public required DateOnly Day { get; init; }

    public required int Tickets { get; init; }

    public required long NetKg { get; init; }

    public required string TotalsHash { get; init; }

    public required Guid Weighmaster { get; init; }
}

/// <summary>The rules of a daily close (ADR-0051 §6).</summary>
public static class DailyCloseRules
{
    public static readonly Error DayClosed = Error.Conflict("weighbridge.day_closed", "This site's day is closed already.");

    public static readonly Error DayNotOver = Error.Validation("weighbridge.close_day_future", "A day is closed on that day or later, never before it.");

    public static readonly Error TotalsChanged = Error.Conflict(
        "weighbridge.close_totals_changed", "The day's tickets changed since the totals were read: read them again and sign again.");

    /// <summary>The day may be closed on <paramref name="today"/> (the site's): not before it starts.</summary>
    public static Error? DayProblem(SiteDay day, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(day);
        return day.Day > today ? DayNotOver : null;
    }
}

/// <summary>
/// A site's day, closed once at the desk (ADR-0051 §6): the totals the weighmaster signed, which were the server's at
/// that moment. Immutable once stored; a ticket of that day arriving later is flagged <c>AFTER_CLOSE</c>.
/// </summary>
public sealed class DailyClose : AggregateRoot<DailyCloseId>, ITenantOwned
{
    private DailyClose(DailyCloseId id)
        : base(id)
    {
    }

    // EF Core
    private DailyClose()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public DateOnly Day { get; private set; }

    /// <summary>The instants the day covers on the site's clock, kept so a later ticket is placed without the time zone.</summary>
    public DateTimeOffset From { get; private set; }

    public DateTimeOffset To { get; private set; }

    public DayTotals Totals { get; private set; } = null!;

    public string TotalsHash { get; private set; } = string.Empty;

    public Guid Weighmaster { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = string.Empty;

    public DateTimeOffset ClosedAt { get; private set; }

    public static DailyClose Close(TimeProvider clock, TenantId tenant, CloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(request);
        var close = new DailyClose(request.Id)
        {
            TenantId = tenant,
            SiteId = request.Day.SiteId,
            Day = request.Day.Day,
            From = request.Day.From,
            To = request.Day.To,
            Totals = request.Totals,
            TotalsHash = request.TotalsHash,
            Weighmaster = request.Weighmaster,
            DeviceId = request.DeviceId,
            EnvelopeId = request.EnvelopeId,
            CommandId = request.CommandId,
            RecordHash = request.RecordHash,
            ClosedAt = clock.GetUtcNow(),
        };
        close.Raise(new DayClosed
        {
            CloseId = close.Id.Value,
            SiteId = close.SiteId,
            Day = close.Day,
            Tickets = close.Totals.Tickets,
            NetKg = close.Totals.NetKg,
            TotalsHash = close.TotalsHash,
            Weighmaster = close.Weighmaster,
            OccurredAt = close.ClosedAt,
        });
        return close;
    }
}
