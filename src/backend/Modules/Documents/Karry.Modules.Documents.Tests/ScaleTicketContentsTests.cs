using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Api;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Documents.Tests;

/// <summary>
/// A scale ticket's printed content (ADR-0044, US-P3-WB-01 AC5): the lines in order with the site's local time, the
/// reference with a provisional number kept, the price only for a reader who may read prices, and another site's ticket
/// not found.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class ScaleTicketContentsTests
{
    private static readonly TenantId Company = new(Guid.CreateVersion7());

    private static readonly SiteSummary Site = new(Guid.CreateVersion7(), "NORD", "Carrière Nord", "Africa/Tunis", false);

    private readonly TicketWorld world = new();

    [Fact]
    public async Task A_ticket_prints_its_lines_in_order_in_the_sites_time_with_its_price_for_a_weighmaster()
    {
        var ticket = world.Add(Site.Id, 4201);

        var report = (await Contents(Reader(Roles.Weighmaster)).OfTicketAsync(ticket.Id, Ct)).Value;

        report.Content.Lines.Should().Equal(
            new TicketLine("issued_at", "2026-12-02 08:31"),
            new TicketLine("direction", "outbound"),
            new TicketLine("truck", "123 TU 4567"),
            new TicketLine("driver", "Karim"),
            new TicketLine("customer", "CLI-1 Bâtisseurs du Cap"),
            new TicketLine("product", "Gravier 8/16"),
            new TicketLine("first_pass", "14250 kg, 2026-12-02 08:10"),
            new TicketLine("second_pass", "40730 kg, 2026-12-02 08:30"),
            new TicketLine("net", "26480 kg"),
            new TicketLine("tonnes", "26.480 t"),
            new TicketLine("unit_price", "30.000 TND/t"),
            new TicketLine("amount", "794.400 TND"));
        (report.Content.Company, report.Content.Site, report.Content.Reference).Should().Be(("Carrière du Cap", new DocumentSite("NORD", "Carrière Nord"), "4201"));
        (report.Day, report.SiteId, report.TicketId).Should().Be((new DateOnly(2026, 12, 2), Site.Id, ticket.Id));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_reader_who_may_not_read_prices_prints_the_ticket_with_them_masked_and_so_another_content()
    {
        var ticket = world.Add(Site.Id, 4201);

        var manager = (await Contents(Reader(Roles.SiteManager)).OfTicketAsync(ticket.Id, Ct)).Value.Content;
        var weighmaster = (await Contents(Reader(Roles.Weighmaster)).OfTicketAsync(ticket.Id, Ct)).Value.Content;

        manager.Lines.Where(l => l.Code is "unit_price" or "amount").Select(l => l.Value)
            .Should().Equal([SensitiveExport.MaskedText, SensitiveExport.MaskedText], "Sales masks prices for a role it does not name");
        manager.Hash().Should().NotBe(weighmaster.Hash(), "each document is bound to what its reader saw");
    }

    [Fact]
    public async Task A_provisional_ticket_keeps_its_provisional_number_beside_its_final_one()
    {
        var renumbered = world.Add(Site.Id, 4207, "P-0192F0A1-3");

        ScaleTicketContents.Reference(renumbered).Should().Be("4207 (P-0192F0A1-3)");
        (await Contents(Reader(Roles.Weighmaster)).OfTicketAsync(renumbered.Id, Ct)).Value.Content.Reference.Should().Be("4207 (P-0192F0A1-3)");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_delivery_note_never_prints_a_price_gives_the_customers_unit_the_signatures_and_a_reversal()
    {
        var ticket = world.Add(Site.Id, 4201) with { CustomerSigned = true, Reversal = "effective" };
        world.Tickets[ticket.Id] = ticket;
        var byVolume = world.Add(Site.Id, 4202) with { Basis = "m3-loose", CubicMetresLoose = 16.55m };
        world.Tickets[byVolume.Id] = byVolume;
        var contents = Contents(Reader(Roles.Weighmaster));

        var note = (await contents.OfDocumentAsync(ticket.Id, DocumentEnvelope.DeliveryNote, Ct)).Value.Content;
        var volume = (await contents.OfDocumentAsync(byVolume.Id, DocumentEnvelope.DeliveryNote, Ct)).Value.Content;

        note.Lines.Should().Equal(
            new TicketLine("issued_at", "2026-12-02 08:31"),
            new TicketLine("truck", "123 TU 4567"),
            new TicketLine("driver", "Karim"),
            new TicketLine("customer", "CLI-1 Bâtisseurs du Cap"),
            new TicketLine("product", "Gravier 8/16"),
            new TicketLine("quantity", "26.480 t"),
            new TicketLine("net", "26480 kg"),
            new TicketLine("weighmaster_signature", "signed"),
            new TicketLine("customer_signature", "signed"),
            new TicketLine("reversal", "effective"));
        volume.Lines.Select(l => l.Code).Should().NotContain(["customer_signature", "reversal", "unit_price", "amount"]);
        volume.Lines.Should().Contain(new TicketLine("quantity", "16.550 m³"), "a customer invoiced by volume reads loose m³");
        var printed = (await contents.OfTicketAsync(ticket.Id, Ct)).Value.Content;
        (note.Type, printed.Type).Should().Be((DocumentEnvelope.DeliveryNote, DocumentEnvelope.ScaleTicket));
        note.Hash().Should().NotBe((note with { Type = DocumentEnvelope.ScaleTicket }).Hash(), "a note's hash is never a ticket's");
    }

    [Fact]
    public async Task A_ticket_of_another_site_is_not_found_like_an_unknown_one()
    {
        var ticket = world.Add(Site.Id, 4201);

        var elsewhere = await Contents(Reader(Roles.Weighmaster, Guid.CreateVersion7())).OfTicketAsync(ticket.Id, Ct);
        var unknown = await Contents(Reader(Roles.Weighmaster)).OfTicketAsync(Guid.CreateVersion7(), Ct);

        (elsewhere.Error, unknown.Error).Should().Be((ScaleTicketContents.NotFound, ScaleTicketContents.NotFound));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-05")]
    [Trait("TestCase", "TC-P3-WB-022")]
    public async Task A_daily_close_prints_the_signed_totals_per_product_and_customer_and_the_tickets_after_it_on_its_sites_only()
    {
        var close = world.AddClose(Site.Id, after: 1);

        var report = (await CloseContents(Reader(Roles.SiteManager)).OfCloseAsync(close.Id, Ct)).Value;
        var elsewhere = await CloseContents(Reader(Roles.SiteManager, Guid.CreateVersion7())).OfCloseAsync(close.Id, Ct);

        report.Content.Lines.Should().Equal(
            new TicketLine("closed_at", "2026-12-02 19:00"),
            new TicketLine("weighmaster_signature", "signed"),
            new TicketLine("tickets", "2"),
            new TicketLine("net", "36480 kg"),
            new TicketLine("tonnes", "36.480 t"),
            new TicketLine("reversed", "1"),
            new TicketLine("product_total", "Gravier 8/16 · 2 × 36480 kg"),
            new TicketLine("walk_in_total", "1 × 10000 kg"),
            new TicketLine("customer_total", "CLI-1 Bâtisseurs du Cap · 1 × 26480 kg"),
            new TicketLine("after_close", "1"),
            new TicketLine("totals_hash", close.TotalsHash));
        (report.Content.Type, report.Content.Reference, report.CloseId, report.Day).Should().Be((DocumentEnvelope.DailyClose, "2026-12-02", close.Id, close.Day));
        elsewhere.Error.Should().Be(DailyCloseContents.NotFound, "another site's close does not exist for this reader");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task An_orders_note_lists_the_days_loads_without_a_price_and_leaves_an_effectively_reversed_one_out_of_the_total()
    {
        var order = world.AddOrder(Site.Id);
        var asked = new OrderNoteRequest(order.Id, new DateOnly(2026, 12, 2));

        var note = (await Notes(Reader(Roles.Weighmaster)).OfOrderAsync(asked, Ct)).Value;

        note.Content.Lines.Should().Equal(
            new TicketLine("customer", "CLI-1 Bâtisseurs du Cap"),
            new TicketLine("product", "Gravier 8/16"),
            new TicketLine("load", "4301 · 08:30 · 123 TU 4567 · 26.480 t · ✓"),
            new TicketLine("load_reversed", "4302 · 08:30 · 123 TU 4567 · 20.000 t"),
            new TicketLine("load_pending", "4303 · 08:30 · 123 TU 4567 · 10.000 t"),
            new TicketLine("order_total", "36.480 t"),
            new TicketLine("weighmaster_signature", "signed"));
        (note.Content.Type, note.Content.Reference, note.SubjectId).Should().Be((DocumentEnvelope.OrderNote, "2026-12-02", order.Id));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task An_orders_note_is_not_found_from_another_site_or_for_a_day_without_a_load()
    {
        var order = world.AddOrder(Site.Id);
        var day = new DateOnly(2026, 12, 2);

        var elsewhere = await Notes(Reader(Roles.Weighmaster, Guid.CreateVersion7())).OfOrderAsync(new OrderNoteRequest(order.Id, day), Ct);
        var quiet = await Notes(Reader(Roles.Weighmaster)).OfOrderAsync(new OrderNoteRequest(order.Id, day.AddDays(1)), Ct);

        (elsewhere.Error, quiet.Error).Should().Be((OrderNoteContents.NotFound, OrderNoteContents.NoDelivery));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OrderNoteContents Notes(ICallerAccess reader)
    {
        var tenant = new TenantContext();
        tenant.Set(Company);
        var places = new Places();
        return new OrderNoteContents(new TicketDocumentSources(world, world, places, places), reader, tenant);
    }

    private DailyCloseContents CloseContents(ICallerAccess reader)
    {
        var tenant = new TenantContext();
        tenant.Set(Company);
        var places = new Places();
        return new DailyCloseContents(new CloseDocumentSources(world, world, places, places), reader, tenant);
    }

    private ScaleTicketContents Contents(ICallerAccess reader)
    {
        var tenant = new TenantContext();
        tenant.Set(Company);
        var places = new Places();
        return new ScaleTicketContents(new TicketDocumentSources(world, world, places, places), reader, tenant);
    }

    /// <summary>A reader holding <paramref name="role"/> on the site (or on <paramref name="site"/>), with the role's default field access.</summary>
    private static Holder Reader(string role, Guid? site = null)
    {
        var catalog = AuthorizationCatalog.From([new DocumentsModule(), new Prices()]);
        var permissions = catalog.Permissions.Where(p => p.DefaultRoles.Contains(role)).Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        var fields = catalog.SensitiveFields.ToDictionary(f => f.Code, f => f.Defaults.GetValueOrDefault(role, f.Fallback), StringComparer.Ordinal);
        return new Holder(CallerAccess.From(catalog, [new AccessAssignment(role, permissions, fields, site ?? Site.Id)]));
    }

    private sealed class Holder(CallerAccess access) : ICallerAccess
    {
        public CallerAccess Current { get; private set; } = access;

        public string? Subject => "reader-1";

        public DateTimeOffset? SignedInAt => null;

        public void Set(CallerAccess access, string? subject, DateTimeOffset? signedInAt) => Current = access;
    }

    /// <summary>Sales' price field as Sales declares it: read by a weighmaster, not by a site manager.</summary>
    private sealed class Prices : IModule
    {
        public string Name => "sales";

        public IReadOnlyList<PermissionDefinition> Permissions => [];

        public IReadOnlyList<SensitiveFieldDefinition> SensitiveFields =>
            [new(ScaleTicketContents.PriceField, new Dictionary<string, FieldAccess> { [Roles.Weighmaster] = FieldAccess.Read })];

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }

        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
        }
    }

    /// <summary>The company and its one site, as Tenancy and Organization answer.</summary>
    private sealed class Places : ITenantDirectory, ISiteDirectory
    {
        public Task<TenantSummary?> FindAsync(TenantId id, CancellationToken cancellationToken) =>
            Task.FromResult<TenantSummary?>(new TenantSummary(id, "cap", "Carrière du Cap", "Africa/Tunis"));

        public Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantId>>([Company]);

        public Task<SiteSummary?> FindAsync(Guid siteId, CancellationToken cancellationToken) => Task.FromResult(siteId == Site.Id ? Site : null);

        Task<IReadOnlyList<SiteSummary>> ISiteDirectory.ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SiteSummary>>([Site]);
    }
}
