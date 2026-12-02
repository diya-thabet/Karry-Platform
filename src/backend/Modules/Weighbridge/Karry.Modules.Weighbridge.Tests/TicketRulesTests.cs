using CsCheck;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The rules of a scale ticket at issue (US-P3-WB-01, ADR-0044): the net from two passes (never negative), the
/// registered tare only where allowed and flagged, a blocked customer only on an override, the mass first and the
/// volume and amount derived from it with the frozen price.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class TicketRulesTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);

    private static readonly IssueContext Plain = new() { StoredTareAllowed = false, CustomerBlocked = false };

    private static readonly FrozenPrice Gravel = new(Guid.CreateVersion7(), 12.345m, "TND");

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public void Leaving_the_net_is_the_gross_less_the_tare_and_coming_in_the_first_less_the_second()
    {
        TicketRules.Net(Outbound(14_250m, 40_730m), Plain).Value.Should().Be(26_480m);
        TicketRules.Net(new TicketWeighing(TicketDirection.Inbound, Weighed(38_000m, 0), Weighed(15_000m, 20)), Plain).Value.Should().Be(23_000m);
    }

    [Fact]
    public void A_net_below_zero_passes_out_of_order_or_a_weight_out_of_range_are_refused()
    {
        TicketRules.Net(Outbound(40_000m, 14_000m), Plain).Error.Should().Be(TicketRules.NetNegative);
        TicketRules.Net(new TicketWeighing(TicketDirection.Outbound, Weighed(14_000m, 30), Weighed(40_000m, 10)), Plain).Error
            .Should().Be(TicketRules.PassesOutOfOrder);
        foreach (var kg in new[] { 0m, -5m, 14_000.5m, TicketRules.MaxKg + 1 })
        {
            TicketRules.Net(Outbound(kg, 40_000m), Plain).Error.Should().Be(TicketRules.WeightInvalid, $"{kg} kg");
        }
    }

    [Fact]
    public void A_weight_typed_by_hand_needs_the_photo_of_the_indicator()
    {
        var noPhoto = new Pass(40_000m, Morning.AddMinutes(20), WeightSource.Manual, null);

        TicketRules.Net(new TicketWeighing(TicketDirection.Outbound, Weighed(14_000m, 0), noPhoto), Plain).Error.Should().Be(TicketRules.PhotoMissing);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-019")]
    public void A_single_pass_on_the_registered_tare_only_where_the_company_allows_it_and_flagged()
    {
        var stored = new TicketWeighing(TicketDirection.Outbound, new Pass(14_250m, Morning, WeightSource.StoredTare, null), Weighed(40_000m, 5));
        var allowed = Plain with { StoredTareAllowed = true };

        TicketRules.Net(stored, Plain).Error.Should().Be(TicketRules.StoredTareNotAllowed);
        TicketRules.Net(stored, allowed).Value.Should().Be(25_750m);
        TicketRules.Flags(stored, allowed).Should().Equal(TicketFlags.StoredTare);
        TicketRules.Flags(Outbound(14_250m, 40_000m), allowed).Should().BeEmpty();
        var storedAsGross = new TicketWeighing(TicketDirection.Outbound, Weighed(14_000m, 0), new Pass(40_000m, Morning.AddMinutes(5), WeightSource.StoredTare, null));
        TicketRules.Net(storedAsGross, allowed).Error.Should().Be(TicketRules.StoredTareSecond, "a registered tare replaces the empty weighing only");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-015")]
    public void A_blocked_customer_is_served_only_on_an_override_naming_who_and_why_and_flagged()
    {
        var blocked = Plain with { CustomerBlocked = true };

        TicketRules.CustomerProblem(blocked).Should().Be(TicketRules.CustomerBlocked);
        TicketRules.CustomerProblem(blocked with { Override = new CustomerOverride("site-manager-1", "  ") }).Should().Be(TicketRules.CustomerBlocked);
        TicketRules.CustomerProblem(blocked with { Override = new CustomerOverride("site-manager-1", "Paid in cash at the desk") }).Should().BeNull();
        TicketRules.CustomerProblem(Plain).Should().BeNull();
        TicketRules.Flags(Outbound(14_000m, 40_000m), blocked).Should().Equal(TicketFlags.BlockedCustomerOverride);
    }

    [Fact]
    public void A_customer_invoiced_in_tonnes_pays_the_net_in_tonnes_at_the_frozen_price_rounded_to_the_currency()
    {
        var amounts = TicketRules.Amounts(26_480m, new TicketSale(TicketBasis.Tonnes, Gravel, null)).Value;

        (amounts.NetKg, amounts.Tonnes, amounts.CubicMetresLoose, amounts.PricedQuantity).Should().Be((26_480m, 26.48m, null, 26.48m));
        amounts.Amount.Should().Be(326.896m, "26.48 t × 12.345 TND = 326.8956, rounded to the millime");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-002")]
    public void A_customer_invoiced_in_loose_m3_pays_the_volume_derived_from_the_mass_with_the_density_version_in_force()
    {
        var density = new DensityVersion(Guid.CreateVersion7(), new DateOnly(2026, 11, 1), 1.6m, 0.05m);

        var amounts = TicketRules.Amounts(26_880m, new TicketSale(TicketBasis.CubicMetresLoose, Gravel, density)).Value;

        amounts.CubicMetresLoose.Should().Be(16m, "26.88 t / (1.6 t/m³ × 1.05) = 16 m³");
        amounts.PricedQuantity.Should().Be(16m);
        amounts.Amount.Should().Be(197.52m);
        TicketRules.Amounts(26_880m, new TicketSale(TicketBasis.CubicMetresLoose, Gravel, null)).Error.Should().Be(TicketRules.DensityMissing);
    }

    [Fact]
    public void Property_a_ticket_net_is_never_negative_and_is_the_difference_of_its_passes()
    {
        Gen.Select(Gen.Int[1, 100_000], Gen.Int[1, 100_000], Gen.Enum<TicketDirection>()).Sample((first, second, direction) =>
        {
            var net = TicketRules.Net(new TicketWeighing(direction, Weighed(first, 0), Weighed(second, 10)), Plain);
            var expected = direction == TicketDirection.Outbound ? second - first : first - second;
            if (expected < 0)
            {
                net.Error.Should().Be(TicketRules.NetNegative);
                return;
            }

            net.Value.Should().Be(expected);
        });
    }

    [Fact]
    public void Property_the_mass_is_never_derived_from_a_volume_whatever_the_basis_or_the_density()
    {
        Gen.Select(Gen.Int[1, 100_000], Gen.Int[1_000, 2_500], Gen.Int[0, 150]).Sample((netKg, densityMilli, moistureMilli) =>
        {
            var density = new DensityVersion(Guid.CreateVersion7(), new DateOnly(2026, 11, 1), densityMilli / 1000m, moistureMilli / 1000m);
            var byMass = TicketRules.Amounts(netKg, new TicketSale(TicketBasis.Tonnes, Gravel, density)).Value;
            var byVolume = TicketRules.Amounts(netKg, new TicketSale(TicketBasis.CubicMetresLoose, Gravel, density)).Value;

            (byVolume.NetKg, byVolume.Tonnes).Should().Be((byMass.NetKg, byMass.Tonnes), "the net mass is the scale's, the volume only follows from it");
            byMass.Tonnes.Should().Be(netKg / 1000m);
            byVolume.CubicMetresLoose.Should().BeGreaterThan(0m);
        });
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public void An_issued_ticket_keeps_its_passes_amounts_and_frozen_price_and_is_ledgered()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Morning.AddMinutes(30));

        var ticket = ScaleTicket.Issue(clock, new Karry.SharedKernel.Tenancy.TenantId(Guid.CreateVersion7()), Request(Outbound(14_250m, 40_730m), Plain)).Value;

        (ticket.Number, ticket.ProvisionalNumber, ticket.Direction).Should().Be((42L, null, TicketDirection.Outbound));
        (ticket.Amounts.NetKg, ticket.Amounts.Tonnes, ticket.Amounts.Amount).Should().Be((26_480m, 26.48m, 326.896m));
        ticket.Sale.Price.Should().Be(Gravel, "the price the ticket was issued at stays on it");
        ticket.FirstPass.Kg.Should().Be(14_250m);
        ticket.IssuedAt.Should().Be(Morning.AddMinutes(30));
        var issued = ticket.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<TicketIssued>().Which;
        (issued.Number, issued.NetKg, issued.Amount, issued.Currency).Should().Be((42L, 26_480m, 326.896m, "TND"));
    }

    [Fact]
    public void An_offline_ticket_keeps_its_provisional_number_and_a_refused_customer_is_refused_before_the_weights()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Morning);
        var tenant = new Karry.SharedKernel.Tenancy.TenantId(Guid.CreateVersion7());

        var offline = ScaleTicket.Issue(clock, tenant, Request(Outbound(14_000m, 40_000m), Plain) with { Number = new TicketNumber(null, "P-0A1B2C3D-7") }).Value;
        offline.ProvisionalNumber.Should().Be("P-0A1B2C3D-7");
        offline.Number.Should().BeNull("the final number comes on sync");

        ScaleTicket.Issue(clock, tenant, Request(Outbound(40_000m, 14_000m), Plain with { CustomerBlocked = true })).Error.Should().Be(TicketRules.CustomerBlocked);
        var overridden = Plain with { CustomerBlocked = true, Override = new CustomerOverride("site-manager-1", "Paid in cash") };
        var served = ScaleTicket.Issue(clock, tenant, Request(Outbound(14_000m, 40_000m), overridden)).Value;
        served.Override.Should().Be(overridden.Override);
        served.Flags.Should().Equal(TicketFlags.BlockedCustomerOverride);
    }

    private static IssueRequest Request(TicketWeighing weighing, IssueContext context) => new()
    {
        Origin = new TicketOrigin(new ScaleTicketId(Guid.CreateVersion7()), Guid.CreateVersion7(), Guid.CreateVersion7()),
        SiteId = Guid.CreateVersion7(),
        DeviceId = Guid.CreateVersion7(),
        Number = TicketNumber.Final(42),
        Weighmaster = Guid.CreateVersion7(),
        Parties = new TicketParties { TruckId = Guid.CreateVersion7(), Driver = "Karim", CustomerId = Guid.CreateVersion7(), ProductId = Guid.CreateVersion7() },
        Weighing = weighing,
        Sale = new TicketSale(TicketBasis.Tonnes, Gravel, null),
        Context = context,
    };

    private static TicketWeighing Outbound(decimal tare, decimal gross) => new(TicketDirection.Outbound, Weighed(tare, 0), Weighed(gross, 20));

    private static Pass Weighed(decimal kg, int minutes) => new(kg, Morning.AddMinutes(minutes), WeightSource.Manual, "sha256:" + new string('a', 64));
}
