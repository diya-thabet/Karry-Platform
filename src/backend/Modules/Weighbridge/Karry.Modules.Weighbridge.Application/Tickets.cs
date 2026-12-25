using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Materials.Contracts;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>The company's scale tickets (RLS: the current company only); a ticket is only ever added.</summary>
public interface ITicketStore
{
    /// <summary>
    /// Works in a sync upload's transaction (ADR-0031 §2): the tickets, trucks and numbering of this module then commit
    /// or roll back with the upload.
    /// </summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<ScaleTicket?> FindAsync(ScaleTicketId id, CancellationToken cancellationToken);

    /// <summary>Tickets of a site (or every site), newest first.</summary>
    Task<IReadOnlyList<ScaleTicket>> SearchAsync(TicketQuery query, CancellationToken cancellationToken);

    /// <summary>The site's tickets whose second pass falls in <c>[from, to)</c>, oldest first.</summary>
    Task<IReadOnlyList<ScaleTicket>> OfPeriodAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>The order's tickets whose second pass falls in the day, oldest first.</summary>
    Task<IReadOnlyList<ScaleTicket>> OfOrderAsync(Guid orderId, SiteDay day, CancellationToken cancellationToken);

    /// <summary>
    /// The truck's departures with goods (outbound, by second pass) no farther than <paramref name="within"/> from
    /// <paramref name="at"/>, oldest first; a ticket whose reversal is effective was no trip.
    /// </summary>
    Task<IReadOnlyList<ScaleTicket>> DeparturesAsync(Guid truckId, DateTimeOffset at, TimeSpan within, CancellationToken cancellationToken);

    /// <summary>The desk's open block holding <paramref name="number"/>, tracked so the ticket's save consumes it.</summary>
    Task<NumberBlock?> BlockOfAsync(Guid deviceId, long number, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the ticket and saves it with the block it consumed, in one transaction; false when its number (or a desk's
    /// provisional number) is already on a ticket.
    /// </summary>
    Task<bool> TryAddAsync(ScaleTicket ticket, CancellationToken cancellationToken);

    /// <summary>Whether a ticket already corrects the reversal <paramref name="reversalId"/>.</summary>
    Task<bool> CorrectedAsync(Guid reversalId, CancellationToken cancellationToken);
}

/// <summary>
/// Which tickets: of one site, customer or product (null: any), issued from <c>From</c> (inclusive) to <c>To</c>
/// (exclusive), at most <c>Take</c>.
/// </summary>
public sealed record TicketQuery
{
    public Guid? SiteId { get; init; }

    public Guid? CustomerId { get; init; }

    public Guid? ProductId { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public required int Take { get; init; }
}

/// <summary>Tickets for the portal (US-P3-WB-01): only of the caller's sites; another site's ticket does not exist for them (404).</summary>
public sealed class TicketReading(ITicketStore store, Karry.BuildingBlocks.Authorization.ICallerAccess caller)
{
    public const int MaxTake = 200;

    public static readonly Error NotFound = Error.NotFound("weighbridge.ticket_not_found", "No such ticket on your sites.");

    public async Task<Result<ScaleTicket>> GetAsync(ScaleTicketId id, CancellationToken cancellationToken)
    {
        var ticket = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return ticket is not null && Sees(ticket.SiteId) ? ticket : NotFound;
    }

    /// <summary>The newest tickets the query asks for, of the sites the caller sees, at most <see cref="MaxTake"/>.</summary>
    public async Task<IReadOnlyList<ScaleTicket>> SearchAsync(TicketQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var found = await store.SearchAsync(query with { Take = Math.Clamp(query.Take, 1, MaxTake) }, cancellationToken).ConfigureAwait(false);
        return [.. found.Where(t => Sees(t.SiteId))];
    }

    private bool Sees(Guid siteId) => caller.Current.ScopeOf(WeighbridgePermissions.TicketsRead).CoversSite(siteId);
}

/// <summary>What a desk issues (from the weighmaster's signed record): the number, the signer, the parties, the weighing, an override.</summary>
public sealed record TicketDraft
{
    public required TicketOrigin Origin { get; init; }

    /// <summary>The command's place in the desk's sequence: the issue order its provisional tickets are renumbered in.</summary>
    public long CommandSequence { get; init; }

    public required TicketNumber Number { get; init; }

    public required Guid Weighmaster { get; init; }

    public required TicketParties Parties { get; init; }

    /// <summary>The passes; a pass of source <c>StoredTare</c> takes the truck's registered tare, whatever weight it says.</summary>
    public required TicketWeighing Weighing { get; init; }

    public CustomerOverride? Override { get; init; }

    /// <summary>The weighmaster may not sign on the desk's site now (Identity's answer when the command is handled).</summary>
    public bool SignerRefused { get; init; }

    /// <summary>The original and its effective reversal, when the ticket corrects one (checked by <see cref="TicketCorrections"/>).</summary>
    public TicketCorrection? Corrects { get; init; }

    /// <summary>The order the ticket names, checked by <see cref="TicketOrders"/>; null for none.</summary>
    public OrderLimit? Order { get; init; }
}

/// <summary>Where a ticket's facts come from in this module: its tickets, the trucks, the numbering (blocks, settings), and the closed days.</summary>
public sealed record TicketStores(ITicketStore Tickets, ITruckStore Trucks, INumberingStore Numbering, IDailyCloseStore Closes);

/// <summary>What a ticket reads from other modules: customers and products, prices, densities, the company's time zone.</summary>
public sealed record TicketSources(ISalesDirectory Sales, IPriceBook Prices, IDensityBook Densities, ITenantDirectory Tenants);

/// <summary>
/// Issues a scale ticket (US-P3-WB-01, ADR-0044) from a desk's draft: the truck and its registered tare, the customer
/// (blocked or not, its basis), the product's price frozen at the second pass, the loose density in force that day for a
/// customer invoiced in m³, and the desk's number consumed (or a provisional one where the company allows it), saved with
/// the ticket in one transaction.
/// </summary>
public sealed class TicketIssuing(TicketStores stores, TicketSources sources, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error TruckUnknown = Error.Validation("weighbridge.truck_unknown", "No such truck in this company.");

    public static readonly Error ProductUnknown = Error.Validation("weighbridge.product_unknown", "No such product in this company.");

    public static readonly Error CustomerUnknown = Error.Validation("weighbridge.customer_unknown", "No such customer in this company.");

    public static readonly Error NoPrice = Error.Validation("weighbridge.no_price", "No price list prices this product for this customer at this site.");

    public static readonly Error PriceUnit = Error.Validation(
        "weighbridge.price_unit_mismatch", "The price is per another unit than the customer is invoiced in.");

    public static readonly Error StoredTareMissing = Error.Validation(
        "weighbridge.stored_tare_missing", "The truck has no registered tare: weigh it empty.");

    public static readonly Error NumberNotHeld = Error.Conflict(
        "weighbridge.number_not_held", "This desk holds no open block with this number.");

    public static readonly Error NumberTaken = Error.Conflict("weighbridge.ticket_number_taken", "A ticket already has this number.");

    private const string ByVolume = "m3-loose";

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Weighbridge needs a tenant.");

    public async Task<Result<ScaleTicket>> IssueAsync(DeviceCaller desk, TicketDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var weighing = await WeighingAsync(draft, cancellationToken).ConfigureAwait(false);
        if (!weighing.IsSuccess)
        {
            return weighing.Error;
        }

        var sale = await SaleAsync(desk.SiteId, draft, cancellationToken).ConfigureAwait(false);
        if (!sale.IsSuccess)
        {
            return sale.Error;
        }

        var context = await ContextAsync(desk, draft, sale.Value.Blocked, cancellationToken).ConfigureAwait(false);
        var numbered = await NumberAsync(desk, draft, context.Policy, cancellationToken).ConfigureAwait(false);
        if (!numbered.IsSuccess)
        {
            return numbered.Error;
        }

        var issued = ScaleTicket.Issue(clock, Tenant, new IssueRequest
        {
            Origin = draft.Origin,
            SiteId = desk.SiteId,
            DeviceId = desk.DeviceId,
            Number = numbered.Value,
            Weighmaster = draft.Weighmaster,
            Parties = draft.Parties,
            Weighing = weighing.Value,
            Sale = sale.Value.Sale,
            Context = context.Issue,
            Corrects = draft.Corrects,
        });
        return await SavedAsync(issued, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ScaleTicket>> SavedAsync(Result<ScaleTicket> issued, CancellationToken cancellationToken)
    {
        if (!issued.IsSuccess)
        {
            return issued;
        }

        return await stores.Tickets.TryAddAsync(issued.Value, cancellationToken).ConfigureAwait(false) ? issued : NumberTaken;
    }

    /// <summary>The passes, with the truck's registered tare in place of a stored-tare pass.</summary>
    private async Task<Result<TicketWeighing>> WeighingAsync(TicketDraft draft, CancellationToken cancellationToken)
    {
        if (await stores.Trucks.FindAsync(new TruckId(draft.Parties.TruckId), cancellationToken).ConfigureAwait(false) is not { } truck)
        {
            return TruckUnknown;
        }

        var weighing = draft.Weighing;
        if (!UsesStoredTare(weighing))
        {
            return weighing;
        }

        return truck.Tare is { } tare ? WithTare(weighing, tare.Kg) : StoredTareMissing;
    }

    private static bool UsesStoredTare(TicketWeighing weighing) =>
        weighing.First.Source == WeightSource.StoredTare || weighing.Second.Source == WeightSource.StoredTare;

    private static TicketWeighing WithTare(TicketWeighing weighing, decimal kg) => weighing with
    {
        First = weighing.First.Source == WeightSource.StoredTare ? weighing.First with { Kg = kg } : weighing.First,
        Second = weighing.Second.Source == WeightSource.StoredTare ? weighing.Second with { Kg = kg } : weighing.Second,
    };

    /// <summary>What the ticket sells: the customer's basis, the price at the second pass, the density for a customer invoiced by volume.</summary>
    private async Task<Result<(TicketSale Sale, bool Blocked)>> SaleAsync(Guid siteId, TicketDraft draft, CancellationToken cancellationToken)
    {
        var known = await KnownAsync(draft.Parties, cancellationToken).ConfigureAwait(false);
        if (!known.IsSuccess)
        {
            return known.Error;
        }

        var (customer, product) = known.Value;
        var at = draft.Weighing.Second.At;
        if (await sources.Prices.PriceAtAsync(new PriceQuery(siteId, customer?.Id, product.Id, at), cancellationToken).ConfigureAwait(false) is not { } quote)
        {
            return NoPrice;
        }

        var basis = customer?.Basis ?? quote.SaleUnit;
        if (quote.SaleUnit != basis)
        {
            return PriceUnit;
        }

        var density = basis == ByVolume ? await DensityAsync(product.MaterialId, at, cancellationToken).ConfigureAwait(false) : null;
        return (new TicketSale(BasisOf(basis), Frozen(quote), density), customer?.Blocked ?? false);
    }

    /// <summary>The customer (when the ticket names one) and the product, both of this company.</summary>
    private async Task<Result<(CustomerSummary? Customer, ProductSummary Product)>> KnownAsync(TicketParties parties, CancellationToken cancellationToken)
    {
        var customer = parties.CustomerId is { } id ? await sources.Sales.CustomerAsync(id, cancellationToken).ConfigureAwait(false) : null;
        if (parties.CustomerId is not null && customer is null)
        {
            return CustomerUnknown;
        }

        return await sources.Sales.ProductAsync(parties.ProductId, cancellationToken).ConfigureAwait(false) is { } product ? (customer, product) : ProductUnknown;
    }

    private static TicketBasis BasisOf(string basis) => basis == ByVolume ? TicketBasis.CubicMetresLoose : TicketBasis.Tonnes;

    private static FrozenPrice Frozen(PriceQuote quote) => new(quote.PriceListId, quote.UnitPrice, quote.Currency);

    /// <summary>The loose density in force on the company's day of the second pass.</summary>
    private async Task<DensityVersion?> DensityAsync(Guid materialId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var day = await CompanyDay.DayOfAsync(sources.Tenants, Tenant, at, cancellationToken).ConfigureAwait(false);
        return await sources.Densities.LooseOnAsync(materialId, day, cancellationToken).ConfigureAwait(false) is { } loose
            ? new DensityVersion(loose.MaterialId, loose.EffectiveFrom, loose.TonnesPerCubicMetre, loose.Moisture)
            : null;
    }

    /// <summary>What the company allows, what is known of the customer, and whether the second pass falls on a closed day.</summary>
    private async Task<(IssueContext Issue, NumberingPolicy Policy)> ContextAsync(DeviceCaller desk, TicketDraft draft, bool blocked, CancellationToken cancellationToken)
    {
        var settings = await stores.Numbering.SettingsAsync(cancellationToken).ConfigureAwait(false);
        var afterClose = await stores.Closes.ClosedAtAsync(desk.SiteId, draft.Weighing.Second.At, cancellationToken).ConfigureAwait(false);
        var issue = new IssueContext
        {
            StoredTareAllowed = settings?.StoredTareAllowed ?? false,
            CustomerBlocked = blocked,
            Override = draft.Override,
            SignerRefused = draft.SignerRefused,
            AfterClose = afterClose,
            Order = draft.Order,
        };
        return (issue, settings?.Policy ?? NumberingPolicy.OnlineOnly);
    }

    /// <summary>
    /// A final number is consumed from the desk's own block, in order (ADR-0043); the block is saved with the ticket. A
    /// provisional one, only where the company allows it, gets the site's next number now (renumbered on sync), and keeps
    /// its provisional number. Commands are handled in the desk's order, so its provisional tickets are numbered in it.
    /// </summary>
    private async Task<Result<TicketNumber>> NumberAsync(DeviceCaller desk, TicketDraft draft, NumberingPolicy policy, CancellationToken cancellationToken)
    {
        if (draft.Number.Number is not { } final)
        {
            return policy == NumberingPolicy.ProvisionalAllowed ? await RenumberedAsync(desk, draft, cancellationToken).ConfigureAwait(false) : NumberingRules.NoNumber;
        }

        if (await stores.Tickets.BlockOfAsync(desk.DeviceId, final, cancellationToken).ConfigureAwait(false) is not { } block)
        {
            return NumberNotHeld;
        }

        var consumed = block.Consume(clock, desk.DeviceId, final);
        return consumed.IsSuccess ? draft.Number : consumed.Error;
    }

    /// <summary>The provisional ticket's final number: a block of one on the site's counter, consumed at once.</summary>
    private async Task<Result<TicketNumber>> RenumberedAsync(DeviceCaller desk, TicketDraft draft, CancellationToken cancellationToken)
    {
        var provisional = draft.Number.Provisional ?? throw new InvalidOperationException("A ticket without a number has a provisional one.");
        var ticket = new ProvisionalTicket(desk.DeviceId, draft.CommandSequence, provisional);
        long number = 0;
        var reserved = await stores.Numbering.ReserveAsync(desk.SiteId, counter => Renumber(counter, ticket, out number), cancellationToken).ConfigureAwait(false);
        return reserved.IsSuccess ? new TicketNumber(number, provisional) : reserved.Error;
    }

    private Result<NumberBlock> Renumber(SiteTicketCounter counter, ProvisionalTicket ticket, out long number)
    {
        var renumbered = NumberingRules.Renumber(clock, counter, [ticket]);
        number = renumbered.IsSuccess ? renumbered.Value.Numbers[0].Number : 0;
        return renumbered.IsSuccess ? renumbered.Value.Block : renumbered.Error;
    }
}
