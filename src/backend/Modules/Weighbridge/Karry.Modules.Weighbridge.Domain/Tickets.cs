using System.Globalization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Monetary;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Karry.SharedKernel.Units;

namespace Karry.Modules.Weighbridge.Domain;

/// <summary>Which way the material goes (ADR-0044 §1): the first pass is the tare when it leaves, the gross when it comes in.</summary>
public enum TicketDirection
{
    /// <summary>Material comes in (a supply): weighed full first, then empty; net = first − second.</summary>
    Inbound = 1,

    /// <summary>Material leaves (a sale): weighed empty first, then full; net = second − first.</summary>
    Outbound = 2,
}

/// <summary>Where a weight comes from. Phase 3 reads the indicator by hand; the scale link comes later.</summary>
public enum WeightSource
{
    /// <summary>Typed by the weighmaster from the indicator display, with its photo (US-P3-WB-01 AC3).</summary>
    Manual = 1,

    /// <summary>The truck's registered tare instead of a weighing (single pass, when the company allows it; AC2).</summary>
    StoredTare = 2,
}

/// <summary>How the customer is invoiced: by mass, or by loose volume derived from the mass (never the other way).</summary>
public enum TicketBasis
{
    Tonnes = 1,

    CubicMetresLoose = 2,
}

/// <summary>One weighing: the weight in whole kg, when, how it was read, and the hash of the indicator photo.</summary>
public sealed record Pass(decimal Kg, DateTimeOffset At, WeightSource Source, string? PhotoSha256);

/// <summary>
/// The loose density version in force at the second pass, kept on the ticket: the material and the version (its first
/// day), the dry loose density in t/m³ and the moisture.
/// </summary>
public sealed record DensityVersion(Guid MaterialId, DateOnly EffectiveFrom, decimal LooseTonnesPerCubicMetre, decimal Moisture);

/// <summary>The price frozen at issue (ADR-0044): its price list, the unit price per the customer's basis, the currency.</summary>
public sealed record FrozenPrice(Guid PriceListId, decimal UnitPrice, string Currency);

/// <summary>A site manager's override of a blocked customer (RULE-WB-07): who and why, audited.</summary>
public sealed record CustomerOverride(string By, string Reason);

/// <summary>The weights a desk enters: the direction and both passes (the first may be the registered tare).</summary>
public sealed record TicketWeighing(TicketDirection Direction, Pass First, Pass Second);

/// <summary>
/// What a ticket is sold at: the customer's basis, the frozen price, and the density version in force (needed for a
/// customer invoiced in loose m³).
/// </summary>
public sealed record TicketSale(TicketBasis Basis, FrozenPrice Price, DensityVersion? Density);

/// <summary>
/// The sales order a ticket names, as its issue needs it (ADR-0051 §5): the order's unit, what its other tickets that
/// still count delivered in that unit, and its limit (the quantity and the company's tolerance).
/// </summary>
public sealed record OrderLimit
{
    public required TicketBasis Unit { get; init; }

    public required decimal Delivered { get; init; }

    public required decimal Limit { get; init; }

    /// <summary>
    /// Whether this ticket takes the order past its limit (TC-P3-SAL-005); exactly at it is not past it. A ticket without
    /// a volume adds nothing to an order in loose m³, as the order's progress counts it.
    /// </summary>
    public bool ExceededBy(TicketAmounts amounts)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        var quantity = Unit == TicketBasis.CubicMetresLoose ? amounts.CubicMetresLoose ?? 0m : amounts.Tonnes;
        return Delivered + quantity > Limit;
    }
}

/// <summary>What the company allows and what is known of the customer when a ticket is issued.</summary>
public sealed record IssueContext
{
    /// <summary>Whether a single pass on the truck's registered tare is allowed (US-P3-WB-01 AC2).</summary>
    public required bool StoredTareAllowed { get; init; }

    public required bool CustomerBlocked { get; init; }

    public CustomerOverride? Override { get; init; }

    /// <summary>
    /// The signer may not sign on the site now (unknown, not a field user, deactivated, or no role there). The ticket is
    /// kept, as an offline desk could not know, and flagged for review.
    /// </summary>
    public bool SignerRefused { get; init; }

    /// <summary>
    /// The second pass falls on a day the site closed already (ADR-0051 §6): an offline desk syncing late. The ticket is
    /// kept, since refusing it would lose a signed sale, and flagged for a controller.
    /// </summary>
    public bool AfterClose { get; init; }

    /// <summary>The order the ticket names, checked against its customer, site and product; null for none.</summary>
    public OrderLimit? Order { get; init; }
}

/// <summary>The amounts a ticket carries, all derived from the mass: net kg, tonnes, volume (if invoiced so), and the amount.</summary>
public sealed record TicketAmounts
{
    public required decimal NetKg { get; init; }

    public required decimal Tonnes { get; init; }

    /// <summary>Loose m³, for a customer invoiced so; derived from the mass with the density version on the ticket.</summary>
    public decimal? CubicMetresLoose { get; init; }

    /// <summary>The quantity the price applies to (tonnes, or loose m³), as invoiced.</summary>
    public required decimal PricedQuantity { get; init; }

    /// <summary>Price × quantity, rounded to the currency's minor units (the currency is the frozen price's).</summary>
    public required decimal Amount { get; init; }
}

/// <summary>The flags a ticket carries from issue (US-P3-WB-01 AC2, RULE-WB-07).</summary>
public static class TicketFlags
{
    /// <summary>Single pass on the registered tare.</summary>
    public const string StoredTare = "STORED_TARE";

    /// <summary>A blocked customer served on a site manager's override.</summary>
    public const string BlockedCustomerOverride = "RULE-WB-07";

    /// <summary>Signed by a person who may not sign on the site (ADR-0044 §7).</summary>
    public const string SignerNotAllowed = "SIGNER_NOT_ALLOWED";

    /// <summary>Its second pass falls on a closed day (ADR-0051 §6, TC-P3-WB-022): listed apart from the close until approved.</summary>
    public const string AfterClose = "AFTER_CLOSE";

    /// <summary>The ticket takes its order past the quantity and the company's tolerance (ADR-0051 §5): never a refusal.</summary>
    public const string OrderOverTolerance = "ORDER_OVER_TOLERANCE";
}

/// <summary>
/// The rules of a ticket at issue (ADR-0044 §1–§2): weights checked, net never negative, mass first and everything else
/// derived from it, the price frozen, a blocked customer only on an override, a stored tare only where allowed.
/// </summary>
public static class TicketRules
{
    /// <summary>The heaviest weighing accepted (a road truck and trailer stay well below), in kg.</summary>
    public const decimal MaxKg = 100_000m;

    public const int ReasonMaxLength = 200;

    public static readonly Error WeightInvalid = Error.Validation("weighbridge.weight_invalid", $"A weight is whole kg, more than 0 and at most {MaxKg} kg.");

    public static readonly Error PhotoMissing = Error.Validation(
        "weighbridge.indicator_photo_missing", "Take the photo of the indicator display for a weight typed by hand (RULE-WB-05).");

    public static readonly Error NetNegative = Error.Validation(
        "weighbridge.net_negative", "The net would be negative: check which pass is the tare and which the gross.");

    public static readonly Error PassesOutOfOrder = Error.Validation("weighbridge.passes_out_of_order", "The second pass cannot be before the first.");

    public static readonly Error StoredTareNotAllowed = Error.Forbidden(
        "weighbridge.stored_tare_not_allowed", "The company does not allow a single pass on the registered tare.");

    public static readonly Error StoredTareSecond = Error.Validation(
        "weighbridge.stored_tare_position", "The registered tare replaces the empty weighing: the first pass when it leaves, the second when it comes in.");

    public static readonly Error CustomerBlocked = Error.Forbidden(
        "weighbridge.customer_blocked", "This customer is blocked. A site manager can override it, with a reason.");

    public static readonly Error OverrideInvalid = Error.Validation(
        "weighbridge.override_invalid", $"An override names who allows it and why (1 to {ReasonMaxLength} characters).");

    public static readonly Error DensityMissing = Error.Validation(
        "weighbridge.density_missing", "The customer is invoiced in loose m³ and the product has no loose density in force.");

    /// <summary>The weights checked and the net in kg: second − first when it leaves, first − second when it comes in.</summary>
    public static Result<decimal> Net(TicketWeighing weighing, IssueContext context)
    {
        ArgumentNullException.ThrowIfNull(weighing);
        ArgumentNullException.ThrowIfNull(context);
        if ((PassProblem(weighing.First) ?? PassProblem(weighing.Second) ?? StoredTareProblem(weighing, context)) is { } problem)
        {
            return problem;
        }

        if (weighing.Second.At < weighing.First.At)
        {
            return PassesOutOfOrder;
        }

        var net = weighing.Direction == TicketDirection.Outbound ? weighing.Second.Kg - weighing.First.Kg : weighing.First.Kg - weighing.Second.Kg;
        return net < 0m ? NetNegative : net;
    }

    /// <summary>The flags the ticket carries: a stored tare, a blocked customer's override, a signer who may not sign there.</summary>
    public static IReadOnlyList<string> Flags(TicketWeighing weighing, IssueContext context)
    {
        ArgumentNullException.ThrowIfNull(weighing);
        ArgumentNullException.ThrowIfNull(context);
        var flags = new List<string>();
        if (UsesStoredTare(weighing))
        {
            flags.Add(TicketFlags.StoredTare);
        }

        if (context.CustomerBlocked)
        {
            flags.Add(TicketFlags.BlockedCustomerOverride);
        }

        if (context.SignerRefused)
        {
            flags.Add(TicketFlags.SignerNotAllowed);
        }

        if (context.AfterClose)
        {
            flags.Add(TicketFlags.AfterClose);
        }

        return flags;
    }

    /// <summary>The order's flag, when the ticket takes its order past the limit.</summary>
    public static IReadOnlyList<string> OrderFlags(OrderLimit? order, TicketAmounts amounts) =>
        order is not null && order.ExceededBy(amounts) ? [TicketFlags.OrderOverTolerance] : [];

    /// <summary>A blocked customer is served only on an override naming who and why (RULE-WB-07).</summary>
    public static Error? CustomerProblem(IssueContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.CustomerBlocked)
        {
            return null;
        }

        return context.Override is { } given && IsOverride(given) ? null : CustomerBlocked;
    }

    /// <summary>
    /// The amounts, all from the net mass (never a mass from a volume): tonnes; loose m³ through the units engine with
    /// the density version for a customer invoiced so; the amount at the frozen price, rounded to the currency.
    /// </summary>
    public static Result<TicketAmounts> Amounts(decimal netKg, TicketSale sale)
    {
        ArgumentNullException.ThrowIfNull(sale);
        var tonnes = netKg / 1000m;
        var volume = LooseVolume(netKg, sale);
        if (!volume.IsSuccess)
        {
            return volume.Error;
        }

        var priced = volume.Value ?? tonnes;
        return new TicketAmounts
        {
            NetKg = netKg,
            Tonnes = tonnes,
            CubicMetresLoose = volume.Value,
            PricedQuantity = priced,
            Amount = (Money.Of(sale.Price.UnitPrice, sale.Price.Currency) * priced).Round().Amount,
        };
    }

    /// <summary>Loose m³ from the mass (<c>V = M / (ρ_loose × (1 + w))</c>), only for a customer invoiced in loose m³.</summary>
    private static Result<decimal?> LooseVolume(decimal netKg, TicketSale sale)
    {
        if (sale.Basis != TicketBasis.CubicMetresLoose)
        {
            return (decimal?)null;
        }

        if (sale.Density is not { } density)
        {
            return DensityMissing;
        }

        var densities = new MaterialDensities(null, density.LooseTonnesPerCubicMetre, null) { Moisture = density.Moisture };
        var converted = MaterialConversion.Convert(new Quantity(netKg, Unit.Kilogram), Unit.CubicMetre, MaterialState.Loose, densities);
        // Rounded as the ticket prints it (to the litre), and priced as printed: quantity × price reproduces the amount.
        return converted.IsSuccess ? decimal.Round(converted.Value.Result.Value, 3, MidpointRounding.AwayFromZero) : converted.Error;
    }

    private static Error? PassProblem(Pass pass)
    {
        if (!IsWeight(pass.Kg))
        {
            return WeightInvalid;
        }

        return pass.Source == WeightSource.Manual && string.IsNullOrWhiteSpace(pass.PhotoSha256) ? PhotoMissing : null;
    }

    /// <summary>A registered tare only where allowed, and only in place of the empty weighing.</summary>
    private static Error? StoredTareProblem(TicketWeighing weighing, IssueContext context)
    {
        var stored = TareOf(weighing);
        if (Other(weighing, stored).Source == WeightSource.StoredTare)
        {
            return StoredTareSecond;
        }

        if (stored.Source != WeightSource.StoredTare)
        {
            return null;
        }

        return context.StoredTareAllowed ? null : StoredTareNotAllowed;
    }

    private static bool UsesStoredTare(TicketWeighing weighing) => TareOf(weighing).Source == WeightSource.StoredTare;

    /// <summary>The empty weighing: the first pass when the truck leaves, the second when it comes in.</summary>
    private static Pass TareOf(TicketWeighing weighing) => weighing.Direction == TicketDirection.Outbound ? weighing.First : weighing.Second;

    private static Pass Other(TicketWeighing weighing, Pass pass) => ReferenceEquals(pass, weighing.First) ? weighing.Second : weighing.First;

    private static bool IsWeight(decimal kg) => kg is > 0m and <= MaxKg && decimal.Truncate(kg) == kg;

    private static bool IsOverride(CustomerOverride given)
    {
        if (string.IsNullOrWhiteSpace(given.By))
        {
            return false;
        }

        var reason = given.Reason?.Trim() ?? string.Empty;
        return reason.Length is > 0 and <= ReasonMaxLength;
    }

    /// <summary>A kg amount as the ticket prints it (whole kg).</summary>
    public static string Kg(decimal kg) => kg.ToString("0", CultureInfo.InvariantCulture);
}

public readonly record struct ScaleTicketId(Guid Value) : IEntityId<ScaleTicketId>
{
    public static ScaleTicketId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A ticket's number: final (the site's sequence) or, offline under <c>provisional_allowed</c>, provisional.</summary>
public sealed record TicketNumber(long? Number, string? Provisional)
{
    public static TicketNumber Final(long number) => new(number, null);
}

/// <summary>Who and what a ticket is for: the truck and its driver, the customer, the product and the order (optional).</summary>
public sealed record TicketParties
{
    public required Guid TruckId { get; init; }

    public string? Driver { get; init; }

    public Guid? CustomerId { get; init; }

    public required Guid ProductId { get; init; }

    public Guid? OrderId { get; init; }

    /// <summary>
    /// The customer's or driver's signature at the desk (US-P3-WB-03 AC2, ADR-0045 §14), optional: the hash
    /// (<c>sha256:</c>) of its PNG, which the signed record names as evidence.
    /// </summary>
    public string? CustomerSignature { get; init; }
}

/// <summary>
/// Where a ticket comes from: the ID the desk gave it (the record the weighmaster signed), the signature envelope, and the
/// sync command that brought it. A command sent again names the same ticket, so it is stored once.
/// </summary>
public sealed record TicketOrigin(ScaleTicketId TicketId, Guid EnvelopeId, Guid CommandId);

/// <summary>Everything a desk issues a ticket with (ADR-0044): where, its number, who signs, the parties, the weighing and the sale.</summary>
public sealed record IssueRequest
{
    public required TicketOrigin Origin { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid DeviceId { get; init; }

    public required TicketNumber Number { get; init; }

    /// <summary>The weighmaster who signs (field user ID); the signature envelope covers the ticket.</summary>
    public required Guid Weighmaster { get; init; }

    public required TicketParties Parties { get; init; }

    public required TicketWeighing Weighing { get; init; }

    public required TicketSale Sale { get; init; }

    public required IssueContext Context { get; init; }

    /// <summary>The original and its effective reversal, when this ticket corrects one (checked before issue).</summary>
    public TicketCorrection? Corrects { get; init; }
}

[EventType("weighbridge.ticket_issued.v1")]
[AuditSubject("scale_ticket", nameof(TicketId))]
public sealed record TicketIssued : DomainEvent
{
    public required Guid TicketId { get; init; }

    public required Guid SiteId { get; init; }

    public long? Number { get; init; }

    public string? ProvisionalNumber { get; init; }

    public required decimal NetKg { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    /// <summary>The ticket this one corrects (its reversal is effective), if any.</summary>
    public Guid? Corrects { get; init; }
}

/// <summary>
/// A scale ticket (US-P3-WB-01, ADR-0044): two passes, the net and what derives from it, the frozen price and amount,
/// the weighmaster's signature. Append-only once issued: a correction is a reversal (P3.6).
/// </summary>
public sealed class ScaleTicket : AggregateRoot<ScaleTicketId>, ITenantOwned
{
    private ScaleTicket(ScaleTicketId id)
        : base(id)
    {
    }

    // EF Core
    private ScaleTicket()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid DeviceId { get; private set; }

    public long? Number { get; private set; }

    /// <summary>The provisional number of an offline ticket, kept (and printed on reprints) once a final number is given.</summary>
    public string? ProvisionalNumber { get; private set; }

    public Guid Weighmaster { get; private set; }

    public TicketDirection Direction { get; private set; }

    public TicketParties Parties { get; private set; } = null!;

    public Pass FirstPass { get; private set; } = null!;

    public Pass SecondPass { get; private set; } = null!;

    public TicketAmounts Amounts { get; private set; } = null!;

    public TicketSale Sale { get; private set; } = null!;

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public CustomerOverride? Override { get; private set; }

    /// <summary>The original ticket and its effective reversal, when this ticket corrects one (US-P3-WB-02 AC2).</summary>
    public TicketCorrection? Corrects { get; private set; }

    /// <summary>The weighmaster's signature envelope (Trust) over the ticket's record.</summary>
    public Guid EnvelopeId { get; private set; }

    /// <summary>The desk's sync command that brought the ticket.</summary>
    public Guid CommandId { get; private set; }

    public DateTimeOffset IssuedAt { get; private set; }

    /// <summary>A ticket from a desk's request: the customer, then the weighing, then the amounts, each refused as soon as it fails.</summary>
    public static Result<ScaleTicket> Issue(TimeProvider clock, TenantId tenant, IssueRequest request)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(request);
        if (TicketRules.CustomerProblem(request.Context) is { } refused)
        {
            return refused;
        }

        var net = TicketRules.Net(request.Weighing, request.Context);
        if (!net.IsSuccess)
        {
            return net.Error;
        }

        var amounts = TicketRules.Amounts(net.Value, request.Sale);
        return amounts.IsSuccess ? Issued(clock, tenant, request, amounts.Value) : amounts.Error;
    }

    private static ScaleTicket Issued(TimeProvider clock, TenantId tenant, IssueRequest request, TicketAmounts amounts)
    {
        var ticket = new ScaleTicket(request.Origin.TicketId)
        {
            TenantId = tenant,
            SiteId = request.SiteId,
            DeviceId = request.DeviceId,
            Number = request.Number.Number,
            ProvisionalNumber = request.Number.Provisional,
            Weighmaster = request.Weighmaster,
            Direction = request.Weighing.Direction,
            Parties = request.Parties,
            FirstPass = request.Weighing.First,
            SecondPass = request.Weighing.Second,
            Amounts = amounts,
            Sale = request.Sale,
            Flags = [.. TicketRules.Flags(request.Weighing, request.Context), .. TicketRules.OrderFlags(request.Context.Order, amounts)],
            Override = request.Context.CustomerBlocked ? request.Context.Override : null,
            Corrects = request.Corrects,
            EnvelopeId = request.Origin.EnvelopeId,
            CommandId = request.Origin.CommandId,
            IssuedAt = clock.GetUtcNow(),
        };
        ticket.Raise(new TicketIssued
        {
            TicketId = ticket.Id.Value,
            SiteId = ticket.SiteId,
            Number = ticket.Number,
            ProvisionalNumber = ticket.ProvisionalNumber,
            NetKg = amounts.NetKg,
            Amount = amounts.Amount,
            Currency = request.Sale.Price.Currency,
            Flags = ticket.Flags,
            Corrects = request.Corrects?.TicketId,
            OccurredAt = ticket.IssuedAt,
        });
        return ticket;
    }
}
