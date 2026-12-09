using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Issuing a scale ticket (US-P3-WB-01, ADR-0044) on PostgreSQL with Sales, Materials and the numbering: the truck's
/// tare, the customer's basis and status, the price at the second pass frozen, the density in force, the desk's number
/// consumed with the ticket; the ticket then never changes, and the portal reads it on the caller's sites. Every ticket
/// comes as the desk sends it: a signed record in a sync command (<c>weighbridge.ticket.issue.v1</c>).
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed partial class TicketIssuingTests(WeighbridgeHost host) : IClassFixture<WeighbridgeHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Today => DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_signed_ticket_takes_the_desks_next_number_its_price_and_is_read_on_the_portal()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var record = Record(quarry, TicketNumber.Final(block.First));

        var outcome = await HandleAsync(quarry, Signed(quarry, record));

        var id = Guid.Parse(record["ticketId"]!.GetValue<string>());
        outcome.Should().Be(new HandlerOutcome.Accepted(id));
        var read = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets/{id}", quarry.Office));
        (read.GetProperty("number").GetInt64(), read.GetProperty("netKg").GetDecimal(), read.GetProperty("amount").GetDecimal()).Should().Be((block.First, 26_480m, 794.4m), "26.48 t × 30 TND");
        (read.GetProperty("unitPrice").GetDecimal(), read.GetProperty("currency").GetString()).Should().Be((30m, "TND"));
        (await Json(await SendAsync(HttpMethod.Get, "/api/v1/weighbridge/tickets", quarry.Office))).GetProperty("items").GetArrayLength().Should().Be(1);
        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.First))))).Should().Be(new HandlerOutcome.Rejected("weighbridge.number_out_of_order", false));
        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.First + 1))))).Should().BeOfType<HandlerOutcome.Accepted>();
        (await LedgerAsync(quarry.Tenant)).Should().Be("weighbridge.ticket_issued.v1,weighbridge.ticket_issued.v1");
    }

    [Fact]
    public async Task The_portal_lists_tickets_by_customer_product_and_issue_time()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));
        await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First + 1)));
        var now = DateTimeOffset.UtcNow;
        string Instant(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O", CultureInfo.InvariantCulture));

        async Task<int> CountAsync(string query) =>
            (await Json(await SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets?{query}", quarry.Office))).GetProperty("items").GetArrayLength();

        (await CountAsync($"siteId={quarry.Site}&customerId={quarry.Customer}&productId={quarry.Product}")).Should().Be(2);
        (await CountAsync($"customerId={Guid.CreateVersion7()}")).Should().Be(0);
        (await CountAsync($"productId={Guid.CreateVersion7()}")).Should().Be(0);
        (await CountAsync($"from={Instant(now.AddDays(-1))}&to={Instant(now.AddHours(1))}")).Should().Be(2);
        (await CountAsync($"from={Instant(now.AddHours(1))}")).Should().Be(0, "from is inclusive, and nothing was issued later");
        (await CountAsync($"to={Instant(now.AddDays(-1))}")).Should().Be(0, "to is exclusive");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-002")]
    public async Task A_customer_invoiced_in_loose_m3_is_priced_on_the_volume_with_the_density_in_force()
    {
        var quarry = await QuarryAsync(Basis.LooseCubicMetres);
        var block = await quarry.ReserveAsync(host);

        var ticket = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));

        ticket.Sale.Basis.Should().Be(TicketBasis.CubicMetresLoose);
        ticket.Sale.Density.Should().Be(new DensityVersion(quarry.Material, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30), 1.50m, 0.02m));
        ticket.Amounts.CubicMetresLoose.Should().Be(17.307m, "26.48 t / (1.5 × 1.02) = 17.3072 m³, to the litre");
        ticket.Amounts.Amount.Should().Be(519.21m, "17.307 m³ × 30 TND");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task Other_modules_read_an_issued_ticket_with_its_truck_plate_and_nothing_of_an_unknown_one()
    {
        var quarry = await QuarryAsync(Basis.LooseCubicMetres);
        var block = await quarry.ReserveAsync(host);
        var ticket = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        var facts = scope.ServiceProvider.GetRequiredService<Contracts.ITicketFacts>();
        var read = (await facts.FindAsync(ticket.Id.Value, Ct))!;

        (read.Number, read.Basis, read.Amount, read.CubicMetresLoose, read.EnvelopeId).Should().Be((block.First, "m3-loose", 519.21m, 17.307m, ticket.EnvelopeId));
        (read.FirstPass.Source, read.SecondPass.Kg, read.Weighmaster).Should().Be(("manual", ticket.SecondPass.Kg, quarry.Weighmaster));
        read.TruckPlate.Should().NotBeEmpty();
        (await facts.FindAsync(Guid.CreateVersion7(), Ct)).Should().BeNull();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-003")]
    public async Task The_ticket_keeps_the_price_it_was_issued_at_when_a_new_price_follows()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var ticket = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));

        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        (await SendAsync(HttpMethod.Post, "/api/v1/sales/price-lists", quarry.Office, PriceList(quarry, 45m, tomorrow))).StatusCode.Should().Be(HttpStatusCode.Created);

        var read = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets/{ticket.Id}", quarry.Office));
        (read.GetProperty("unitPrice").GetDecimal(), read.GetProperty("amount").GetDecimal()).Should().Be((30m, 794.4m));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-015")]
    public async Task A_blocked_customer_gets_a_ticket_only_on_an_override_which_the_ticket_carries_flagged()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{quarry.Customer}/block", quarry.Office, new { reason = "Factures impayées" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.First)))))
            .Should().Be(new HandlerOutcome.Rejected(TicketRules.CustomerBlocked.Code, false));
        var overridden = Record(quarry, TicketNumber.Final(block.First));
        overridden["override"] = new JsonObject { ["by"] = "site-manager-1", ["reason"] = "Paid in cash" };
        var outcome = await HandleAsync(quarry, Signed(quarry, overridden));

        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(Guid.Parse(overridden["ticketId"]!.GetValue<string>()), [TicketFlags.BlockedCustomerOverride]));
        (await TicketAsync(quarry, overridden)).Number.Should().Be(block.First, "a refused ticket consumed no number");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task A_ticket_signed_by_someone_who_may_not_sign_on_the_site_is_kept_flagged_for_review()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        host.Signers.TurnAway(quarry.Weighmaster);
        var record = Record(quarry, TicketNumber.Final(block.First));

        var outcome = await HandleAsync(quarry, Signed(quarry, record));

        var ticket = record["ticketId"]!.GetValue<string>();
        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(Guid.Parse(ticket), [TicketFlags.SignerNotAllowed]), "an offline desk could not know: kept, not lost");
        (await ScalarAsync($"SELECT flags::text FROM verification.review_items WHERE record_id = '{ticket}'")).Should().Contain(TicketFlags.SignerNotAllowed);
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task An_issued_ticket_is_put_up_for_review_once_with_its_signed_hash_weighmaster_passes_and_flags()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var record = Record(quarry, TicketNumber.Final(block.First));
        var signed = Signed(quarry, record);
        var ticket = record["ticketId"]!.GetValue<string>();

        await HandleAsync(quarry, signed);
        await HandleAsync(quarry, signed);

        var hash = signed["envelope"]!["payloadHash"]!.GetValue<string>();
        (await ScalarAsync(
            $"SELECT count(*) || '|' || min(record_version) || '|' || min(record_hash) || '|' || min(produced_by::text) || '|' || bool_and(asset_id IS NULL) || '|' || bool_and(covered_to > covered_from) " +
            $"FROM verification.review_items WHERE record_type = 'weighbridge.scale_ticket' AND record_id = '{ticket}'"))
            .Should().Be($"1|1|{hash}|{quarry.Weighmaster}|true|true");
        (await new TicketReviewRecords().CorrectAsync(null!, null!, null!, Ct))
            .Should().BeOfType<Karry.Modules.Verification.Contracts.CorrectionOutcome.Refused>().Which.Code.Should().Be(TicketReviewRecords.NotCorrectable);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-018")]
    public async Task A_number_the_desk_does_not_hold_or_a_provisional_number_under_online_only_is_refused()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);

        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.Last + 1)))))
            .Should().Be(new HandlerOutcome.Rejected(TicketIssuing.NumberNotHeld.Code, false));
        (await HandleAsync(quarry, Signed(quarry, Record(quarry, TicketNumber.Final(block.First + 1)))))
            .Should().Be(new HandlerOutcome.Rejected("weighbridge.number_out_of_order", false));
        (await HandleAsync(quarry, Signed(quarry, Record(quarry, new TicketNumber(null, NumberingRules.Provisional(quarry.Desk.Id, 1))))))
            .Should().Be(new HandlerOutcome.Rejected(NumberingRules.NoNumber.Code, false));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-018")]
    public async Task Offline_provisional_tickets_get_the_sites_next_numbers_in_the_desks_order_and_keep_their_provisional_number()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        await ExecuteAsync($"INSERT INTO weighbridge.numbering_settings (id, tenant_id, policy, changed_at) VALUES (gen_random_uuid(), '{quarry.Tenant}', 'ProvisionalAllowed', now())");
        var first = Record(quarry, new TicketNumber(null, NumberingRules.Provisional(quarry.Desk.Id, 1)));
        var second = Record(quarry, new TicketNumber(null, NumberingRules.Provisional(quarry.Desk.Id, 2)));

        await HandleAsync(quarry, Signed(quarry, first));
        await HandleAsync(quarry, Signed(quarry, second));

        var (one, two) = (await TicketAsync(quarry, first), await TicketAsync(quarry, second));
        (one.Number, one.ProvisionalNumber).Should().Be((block.Last + 1, first["provisionalNumber"]!.GetValue<string>()), "the site's next number after the desk's block");
        two.Number.Should().Be(block.Last + 2);
    }

    [Fact]
    public async Task A_command_sent_again_stores_nothing_new_and_another_record_with_the_same_ticket_is_refused()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var record = Record(quarry, TicketNumber.Final(block.First));
        var payload = Signed(quarry, record);
        var id = Guid.Parse(record["ticketId"]!.GetValue<string>());

        (await HandleAsync(quarry, payload)).Should().Be(new HandlerOutcome.Accepted(id));
        (await HandleAsync(quarry, payload)).Should().Be(new HandlerOutcome.Accepted(id), "the same signed record, sent again");
        (await HandleAsync(quarry, Signed(quarry, record))).Should().Be(IssueTicket.TicketExists, "the same ticket under another envelope");

        (await LedgerAsync(quarry.Tenant)).Should().Be("weighbridge.ticket_issued.v1");
    }

    [Fact]
    public async Task A_record_changed_after_signing_or_of_another_shape_is_refused_and_nothing_is_written()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var changed = Signed(quarry, Record(quarry, TicketNumber.Final(block.First)));
        changed["record"]!["secondPass"]!["kg"] = 50_000;
        var extra = Record(quarry, TicketNumber.Final(block.First));
        extra["unitPrice"] = 1;
        var bothNumbers = Record(quarry, TicketNumber.Final(block.First));
        bothNumbers["provisionalNumber"] = NumberingRules.Provisional(quarry.Desk.Id, 1);
        var badSignature = Record(quarry, TicketNumber.Final(block.First));
        badSignature["customerSignature"] = "signed.png";

        (await HandleAsync(quarry, changed)).Should().Be(IssueTicket.EnvelopeMismatch);
        (await HandleAsync(quarry, Signed(quarry, extra))).Should().Be(IssueTicket.Invalid);
        (await HandleAsync(quarry, Signed(quarry, bothNumbers))).Should().Be(IssueTicket.Invalid);
        (await HandleAsync(quarry, Signed(quarry, badSignature))).Should().Be(IssueTicket.Invalid, "a signature is named by its hash");

        (await LedgerAsync(quarry.Tenant)).Should().BeNull();
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task The_customers_signature_is_kept_with_the_ticket_by_its_hash_and_a_ticket_without_one_has_none()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var signed = Record(quarry, TicketNumber.Final(block.First));
        signed["customerSignature"] = "sha256:" + new string('c', 64);

        var withSignature = await IssuedAsync(quarry, signed);
        var without = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First + 1)));

        (withSignature.Parties.CustomerSignature, without.Parties.CustomerSignature).Should().Be(("sha256:" + new string('c', 64), (string?)null));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-004")]
    public async Task In_the_database_a_ticket_never_changes_or_goes()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var ticket = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));

        foreach (var sql in new[]
        {
            $"UPDATE weighbridge.scale_tickets SET net_kg = 1 WHERE id = '{ticket.Id}'",
            $"UPDATE weighbridge.scale_tickets SET number = 99 WHERE id = '{ticket.Id}'",
            $"DELETE FROM weighbridge.scale_tickets WHERE id = '{ticket.Id}'",
        })
        {
            var refused = async () => await ExecuteAsync(sql);
            await refused.Should().ThrowAsync<PostgresException>(sql);
        }
    }

    /// <summary>The ticket of an accepted record, as stored.</summary>
    private async Task<ScaleTicket> IssuedAsync(Quarry quarry, JsonObject record)
    {
        (await HandleAsync(quarry, Signed(quarry, record))).Should().BeOfType<HandlerOutcome.Accepted>();
        return await TicketAsync(quarry, record);
    }

    private async Task<ScaleTicket> TicketAsync(Quarry quarry, JsonObject record)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        var id = new ScaleTicketId(Guid.Parse(record["ticketId"]!.GetValue<string>()));
        return (await scope.ServiceProvider.GetRequiredService<ITicketStore>().FindAsync(id, Ct))!;
    }

    private static long sequence;

    /// <summary>Runs the handler as the Sync module does: in the tenant, joined to the upload's transaction, rolled back when rejected.</summary>
    private async Task<HandlerOutcome> HandleAsync(Quarry quarry, JsonObject payload, string type = IssueTicket.Name)
    {
        using var document = JsonDocument.Parse(payload.ToJsonString());
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        var handler = (ISyncCommandHandler)scope.ServiceProvider.GetRequiredService(scope.ServiceProvider.GetRequiredService<SyncCommandTypes>().HandlerOf(type)!);
        var now = DateTimeOffset.UtcNow;
        var command = new VerifiedCommand(
            Guid.CreateVersion7(), quarry.Desk.Id, quarry.Site, Interlocked.Increment(ref sequence), type, document.RootElement.Clone(), now, now, 0, payload.ToJsonString());

        var outcome = await handler.HandleAsync(command, new Joined(connection, transaction), Ct);
        await (outcome is HandlerOutcome.Rejected ? transaction.RollbackAsync(Ct) : transaction.CommitAsync(Ct));
        return outcome;
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;

    /// <summary>
    /// <paramref name="minutesAgo"/> before now, but never yesterday: the quarry's prices start today, so just after
    /// midnight UTC a weighing dated "a while ago" would have no price.
    /// </summary>
    private static DateTimeOffset EarlierToday(int minutesAgo)
    {
        var now = DateTimeOffset.UtcNow;
        var floor = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddMinutes(2);
        var wanted = now.AddMinutes(-minutesAgo);
        return wanted > floor ? wanted : floor;
    }

    /// <summary>A truck of the quarry, empty at 14 250 kg then full at 40 730 kg, as the weighmaster signs it.</summary>
    private static JsonObject Record(Quarry quarry, TicketNumber number)
    {
        var at = EarlierToday(30);
        var record = new JsonObject
        {
            ["ticketId"] = Guid.CreateVersion7().ToString(),
            ["direction"] = "outbound",
            ["truckId"] = quarry.Truck.ToString(),
            ["driver"] = "Karim",
            ["customerId"] = quarry.Customer.ToString(),
            ["productId"] = quarry.Product.ToString(),
            ["firstPass"] = Pass(14_250, at),
            ["secondPass"] = Pass(40_730, at.AddMinutes(20)),
        };
        if (number.Number is { } final)
        {
            record["number"] = final;
        }
        else
        {
            record["provisionalNumber"] = number.Provisional;
        }

        return record;
    }

    private static JsonObject Pass(long kg, DateTimeOffset at) => new()
    {
        ["kg"] = kg,
        ["at"] = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["source"] = "manual",
        ["photo"] = "sha256:" + new string('a', 64),
    };

    private static readonly string[] PassMembers = ["firstPass", "secondPass"];

    /// <summary>The camera's records of the passes' photos, as the desk sends them beside the signed record.</summary>
    private static JsonArray CapturesOf(JsonObject record) =>
        [.. PassMembers
            .Select(pass => record[pass]?["photo"]?.GetValue<string>())
            .OfType<string>()
            .Distinct()
            .Select(photo => (JsonNode)new JsonObject { ["sha256"] = photo["sha256:".Length..] })];

    /// <summary>The record with its envelope v1, signed with the desk's key, as the desk sends it.</summary>
    private static JsonObject Signed(Quarry quarry, JsonObject record, string type = TicketRecord.Type, string idMember = "ticketId")
    {
        using var recordDocument = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = type,
            ["recordId"] = record[idMember]!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(recordDocument.RootElement),
            ["signer"] = new JsonObject { ["userId"] = quarry.Weighmaster.ToString(), ["role"] = "weighmaster", ["deviceId"] = quarry.Desk.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture), ["appVersion"] = "1.0.0" },
        };
        var signed = new JsonObject { ["record"] = record.DeepClone(), ["envelope"] = envelope, ["deviceSignature"] = quarry.Desk.SignEnvelope(envelope) };
        signed["captures"] = CapturesOf(record);
        return signed;
    }

    private enum Basis
    {
        Tonnes,
        LooseCubicMetres,
    }

    /// <summary>A company with a site, a gravel fraction and its product, a customer, a site price of 30 TND, a truck and a desk.</summary>
    private sealed record Quarry(Guid Tenant, Office Office, Guid Site, TestTablet Desk)
    {
        public Guid Material { get; init; }

        public Guid Product { get; init; }

        public Guid Customer { get; init; }

        public Guid Truck { get; init; }

        public Guid Weighmaster { get; init; } = Guid.CreateVersion7();

        public async Task<(long First, long Last)> ReserveAsync(WeighbridgeHost on, int size = 5)
        {
            var response = await Desk.SendAsync(HttpMethod.Post, "/api/v1/weighbridge/number-blocks", new { size });
            var block = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            return (block.GetProperty("first").GetInt64(), block.GetProperty("last").GetInt64());
        }
    }

    private async Task<Quarry> QuarryAsync(Basis basis)
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var tenant = (await Json(await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", new Office(TestTokens.ForPlatformOperator()), new { slug, name = $"Carrière {slug}" })))
            .GetProperty("id").GetGuid();
        var office = new Office(TestTokens.ForTenant(tenant));
        var site = await CreatedAsync("/api/v1/organization/sites", office, Site());
        var unit = basis == Basis.Tonnes ? "t" : "m3-loose";
        var material = await CreatedAsync("/api/v1/materials", office, Material());
        var quarry = new Quarry(tenant, office, site, host.Desk(tenant, site))
        {
            Material = material,
            Product = await CreatedAsync("/api/v1/sales/products", office, new { code = "G-8/16", name = "Gravier 8/16", materialId = material, saleUnit = unit }),
            Customer = await CreatedAsync("/api/v1/sales/customers", office, new { code = "CLI-1", legalName = "Bâtisseurs du Cap", basis = unit }),
            Truck = await CreatedAsync("/api/v1/weighbridge/trucks", office, new { plate = "123 TU 4567", tare = new { kg = 14_250m, on = Today, method = "weighed" } }),
        };
        (await SendAsync(HttpMethod.Post, "/api/v1/sales/price-lists", office, PriceList(quarry, 30m, Today))).StatusCode.Should().Be(HttpStatusCode.Created);
        return quarry;
    }

    private static object PriceList(Quarry quarry, decimal price, string from) => new
    {
        siteId = quarry.Site,
        currency = "tnd",
        effectiveFrom = from,
        lines = new[] { new { productId = quarry.Product, unitPrice = price } },
    };

    private static object Material() => new
    {
        code = "G-8/16",
        name = "Gravier 8/16",
        kind = "product",
        densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
        effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private static object Site() => new
    {
        code = "NORD",
        name = "Carrière Nord",
        type = "quarry",
        address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
        location = new { latitude = 36.8045, longitude = 10.0056 },
        boundary = (object?)null,
        timeZone = "UTC",
        currency = (string?)null,
    };

    private async Task<Guid> CreatedAsync(string path, Office office, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, office, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<string?> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'weighbridge.ticket%'", connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Office who, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    /// <summary>A person of the company's office, by their bearer token.</summary>
    private readonly record struct Office(string Token);
}
