using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The generator's weighbridge days (P3.0, <c>tests/vectors/weighbridge-golden-days.json</c>) replayed against the server,
/// in ticket-number order, so the planted quick return arrives after the tickets around it. The flags must be exactly the
/// generator's (P3.7's "done when"). The days are moved to start tomorrow: shift patterns and prices are not back-dated.
/// A weight without any photo is refused at issue (ADR-0044 §2), so the planted missing photo is sent as a photo the
/// desk's camera did not take, which is what RULE-WB-05 flags.
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-04")]
    [Trait("TestCase", "TC-P3-WB-014")]
    public async Task The_generated_weighbridge_days_raise_exactly_the_planted_flags()
    {
        using var vector = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "weighbridge-golden-days.json"), Ct));
        var days = vector.RootElement;
        var quarry = await QuarryAsync(Basis.Tonnes);
        var start = DateOnly.Parse(days.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
        var shift = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).DayNumber - start.DayNumber;
        var ids = await GoldenReferencesAsync(quarry, days);
        var tickets = days.GetProperty("tickets").EnumerateArray().ToList();
        var block = await quarry.ReserveAsync(host, size: tickets.Count);
        var sent = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var ticket in tickets)
        {
            var record = GoldenRecord(ticket, ids, block.First + ticket.GetProperty("number").GetInt32() - 1, shift);
            var signed = Signed(quarry, record);
            if (ticket.GetProperty("second_pass").GetProperty("photo").ValueKind == JsonValueKind.Null)
            {
                signed.Remove("captures");
                record["secondPass"]!["photo"] = "sha256:" + new string('b', 64);
                signed = Signed(quarry, record);
                signed["captures"] = new JsonArray(new JsonObject { ["sha256"] = record["firstPass"]!["photo"]!.GetValue<string>()["sha256:".Length..] });
            }

            (await HandleAsync(quarry, signed)).Should().NotBeOfType<HandlerOutcome.Rejected>($"ticket {ticket.GetProperty("number")}");
            sent[ticket.GetProperty("id").GetString()!] = Guid.Parse(record["ticketId"]!.GetValue<string>());
        }

        foreach (var reversal in days.GetProperty("reversals").EnumerateArray())
        {
            await EffectiveAsync(quarry, await TicketAsync(quarry, new JsonObject { ["ticketId"] = sent[reversal.GetProperty("original_ticket_id").GetString()!].ToString() }));
        }

        var expected = days.GetProperty("golden").GetProperty("flags").EnumerateArray()
            .Select(f => $"{sent[f.GetProperty("ticket_id").GetString()!]} {f.GetProperty("rule").GetString()}");
        (await TicketFlagsAsync(quarry.Tenant)).Should().BeEquivalentTo(expected);
        (await SiteFlagsAsync(quarry.Tenant)).Should().BeEmpty("one reversal is no rate");
    }

    /// <summary>The generator's trucks, customers (the blocked one blocked), products at one price, and the site's 06:00–18:00 shift.</summary>
    private async Task<IReadOnlyDictionary<string, Guid>> GoldenReferencesAsync(Quarry quarry, JsonElement days)
    {
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var truck in days.GetProperty("trucks").EnumerateArray())
        {
            ids[truck.GetProperty("id").GetString()!] = await host.CreatedAsync(ApiCall.Post("/api/v1/weighbridge/trucks", new
            {
                plate = truck.GetProperty("plate").GetString(),
                tare = new { kg = truck.GetProperty("registered_tare_kg").GetDecimal(), on = Today, method = "weighed" },
                maxPayloadKg = truck.GetProperty("max_payload_kg").GetDecimal(),
            }) with
            { Token = quarry.Office.Token });
        }

        foreach (var customer in days.GetProperty("customers").EnumerateArray())
        {
            var legalName = customer.GetProperty("legal_name").GetString()!;
            var id = await host.CreatedAsync(ApiCall.Post("/api/v1/sales/customers", new { code = legalName[^2..].PadLeft(5, 'C'), legalName, basis = "t" }) with { Token = quarry.Office.Token });
            ids[customer.GetProperty("id").GetString()!] = id;
            if (customer.GetProperty("status").GetString() == "blocked")
            {
                (await host.SendAsync(ApiCall.Post($"/api/v1/sales/customers/{id}/block", new { reason = "Unpaid invoices" }) with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.OK);
            }
        }

        var lines = new List<object>();
        foreach (var product in days.GetProperty("products").EnumerateArray())
        {
            var id = await host.CreatedAsync(ApiCall.Post("/api/v1/sales/products", new
            {
                code = product.GetProperty("code").GetString(),
                name = product.GetProperty("name").GetString(),
                materialId = quarry.Material,
                saleUnit = "t",
            }) with
            { Token = quarry.Office.Token });
            ids[product.GetProperty("id").GetString()!] = id;
            lines.Add(new { productId = id, unitPrice = 30m });
        }

        var price = new { siteId = quarry.Site, currency = "tnd", effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), lines };
        (await host.SendAsync(ApiCall.Post("/api/v1/sales/price-lists", price) with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.Created);
        string[] week = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];
        var shifts = new[] { new { code = "DAY", name = "Jour", start = "06:00", end = "18:00", days = week } };
        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{quarry.Site}/shift-patterns/{Today}", new { shifts }) with { Token = quarry.Office.Token })).EnsureSuccessStatusCode();
        return ids;
    }

    private static JsonObject GoldenRecord(JsonElement ticket, IReadOnlyDictionary<string, Guid> ids, long number, int shift)
    {
        JsonObject Passed(string member)
        {
            var pass = ticket.GetProperty(member);
            var passed = Pass(pass.GetProperty("weight_kg").GetInt64(), pass.GetProperty("at").GetDateTimeOffset().AddDays(shift).ToUniversalTime());
            passed["photo"] = pass.GetProperty("photo").GetString() ?? passed["photo"]!.GetValue<string>();
            return passed;
        }

        var record = new JsonObject
        {
            ["ticketId"] = Guid.CreateVersion7().ToString(),
            ["number"] = number,
            ["direction"] = ticket.GetProperty("direction").GetString(),
            ["truckId"] = ids[ticket.GetProperty("truck_id").GetString()!].ToString(),
            ["driver"] = ticket.GetProperty("driver").GetString(),
            ["customerId"] = ids[ticket.GetProperty("customer_id").GetString()!].ToString(),
            ["productId"] = ids[ticket.GetProperty("product_id").GetString()!].ToString(),
            ["firstPass"] = Passed("first_pass"),
            ["secondPass"] = Passed("second_pass"),
        };
        if (ticket.TryGetProperty("override", out var given))
        {
            record["override"] = new JsonObject { ["by"] = given.GetProperty("by").GetString(), ["reason"] = given.GetProperty("reason").GetString() };
        }

        return record;
    }
}
