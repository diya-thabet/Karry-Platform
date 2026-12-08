namespace Karry.Modules.Weighbridge.Contracts;

/// <summary>A weighing as a document prints it: whole kg, when, and how (<c>manual</c> or <c>stored_tare</c>).</summary>
public sealed record TicketPassFacts(decimal Kg, DateTimeOffset At, string Source);

/// <summary>
/// A scale ticket as other modules read it (a PDF, ADR-0044): its number, the truck's plate, the parties, both passes,
/// the net and what derives from it, the frozen price and amount, and the weighmaster's signature envelope. Units are
/// explicit: masses in kg, <c>Tonnes</c>, <c>CubicMetresLoose</c>, money in <c>Currency</c> per <c>Basis</c>
/// (<c>t</c> or <c>m3-loose</c>).
/// </summary>
public sealed record TicketFacts
{
    public required Guid Id { get; init; }

    public required Guid SiteId { get; init; }

    public long? Number { get; init; }

    public string? ProvisionalNumber { get; init; }

    /// <summary><c>inbound</c> or <c>outbound</c>.</summary>
    public required string Direction { get; init; }

    public required string TruckPlate { get; init; }

    public string? Driver { get; init; }

    public Guid? CustomerId { get; init; }

    public required Guid ProductId { get; init; }

    public required TicketPassFacts FirstPass { get; init; }

    public required TicketPassFacts SecondPass { get; init; }

    public required decimal NetKg { get; init; }

    public required decimal Tonnes { get; init; }

    public decimal? CubicMetresLoose { get; init; }

    public required string Basis { get; init; }

    public required decimal UnitPrice { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid Weighmaster { get; init; }

    public required Guid EnvelopeId { get; init; }

    public required DateTimeOffset IssuedAt { get; init; }

    /// <summary>Whether the customer or driver signed at the desk too (ADR-0045 §14).</summary>
    public bool CustomerSigned { get; init; }

    /// <summary>
    /// The ticket's reversal (ADR-0051 §3): <c>pending</c> while a controller decides, <c>effective</c> once countersigned;
    /// null when the ticket is not reversed (a declined reversal leaves it standing).
    /// </summary>
    public string? Reversal { get; init; }
}

/// <summary>An order's day to read: the order, its site, and the day on the site's clock.</summary>
public sealed record OrderDay
{
    public required Guid OrderId { get; init; }

    public required Guid SiteId { get; init; }

    public required DateOnly Day { get; init; }
}

/// <summary>The company's scale tickets for other modules, read in the caller's unit of work (RLS: the current company).</summary>
public interface ITicketFacts
{
    /// <summary>The ticket, or null when this company has none with this ID. The caller checks its own site scope.</summary>
    Task<TicketFacts?> FindAsync(Guid ticketId, CancellationToken cancellationToken);

    /// <summary>
    /// The tickets of an order weighed (second pass) on that day at its site, oldest first; the same instants as a daily
    /// close. Empty for an unknown site. The caller checks its own site scope.
    /// </summary>
    Task<IReadOnlyList<TicketFacts>> OfOrderDayAsync(OrderDay query, CancellationToken cancellationToken);
}

/// <summary>One line of a closed day's totals: a product or a customer (null: walk-in sales), its tickets and their net in whole kg.</summary>
public sealed record CloseLineFacts(Guid? Id, int Tickets, long NetKg);

/// <summary>
/// A site's daily close as other modules read it (its PDF, ADR-0051 §6): the day, when and by whom it was signed, the
/// totals it signed (whole kg; effectively reversed tickets apart) with their hash, and the tickets of that day that
/// came after it (flagged <c>AFTER_CLOSE</c>), which are never in its totals.
/// </summary>
public sealed record DayCloseFacts
{
    public required Guid Id { get; init; }

    public required Guid SiteId { get; init; }

    public required DateOnly Day { get; init; }

    public required DateTimeOffset ClosedAt { get; init; }

    public required Guid Weighmaster { get; init; }

    public required int Tickets { get; init; }

    public required int Reversed { get; init; }

    public required long NetKg { get; init; }

    public required IReadOnlyList<CloseLineFacts> Products { get; init; }

    public required IReadOnlyList<CloseLineFacts> Customers { get; init; }

    public required string TotalsHash { get; init; }

    /// <summary>The tickets of the day issued after the close: kept and flagged for review, listed beside it.</summary>
    public required int AfterClose { get; init; }
}

/// <summary>The company's daily closes for other modules, read in the caller's unit of work (RLS: the current company).</summary>
public interface IDayCloseFacts
{
    /// <summary>The close, or null when this company has none with this ID. The caller checks its own site scope.</summary>
    Task<DayCloseFacts?> FindAsync(Guid closeId, CancellationToken cancellationToken);
}
