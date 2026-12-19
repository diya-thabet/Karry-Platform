using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Inventory.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-05: parts leave a store for a work order or a machine, costed at the average (ADR-0058 §1).</summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class StockIssueApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Company(Guid Id, string Token)
    {
        public Company As(string subject) => this with { Token = TestTokens.ForTenant(Id, subject) };
    }

    private readonly record struct Quantity(decimal Value);

    private sealed record World(Company Company, Guid Store, Guid Item, Guid Order);

    [Fact]
    public async Task Parts_issued_to_a_work_order_leave_the_stock_at_its_average_cost_and_the_last_one_clears_the_value()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (1, 1m), (2, 1.0001m));

        var first = await IssueAsync(world, new(1));
        var second = await IssueAsync(world, new(1));
        var third = await IssueAsync(world, new(1));

        var values = new[] { first, second, third }.Select(issue => issue.GetProperty("total").GetDecimal()).ToArray();
        values.Should().Equal(1.0001m, 1.0001m, 1m);
        var held = (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock"))).GetProperty("items")[0];
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((0m, 0m));
    }

    [Fact]
    public async Task What_an_issue_cost_is_handed_on_to_the_work_order_through_the_outbox()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (3, 4m));
        var issue = await IssueAsync(world, new(2));

        await host.Services.GetRequiredService<OutboxDispatcher<InventoryDbContext>>().DispatchPendingAsync(1000, Ct);

        var told = host.Targets.Told.Single(summary => summary.IssueId == issue.GetProperty("id").GetGuid());
        (told.WorkOrderId, told.Total, told.Currency).Should().Be((world.Order, 8m, "EUR"));
        told.Lines.Should().ContainSingle().Which.Should().BeEquivalentTo(new IssuedPartLine("HUILE", 2m, "l"));
    }

    [Fact]
    public async Task More_than_the_store_holds_is_refused_and_nothing_changes()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (2, 5m));

        var refused = await TryIssueAsync(world, new(3));

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("inventory.stock_short");
        (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock"))).GetProperty("items")[0].GetProperty("quantity").GetDecimal().Should().Be(2m);
    }

    [Fact]
    public async Task Two_issues_of_the_last_unit_at_once_let_one_through()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (1, 5m));

        var answers = await Task.WhenAll(TryIssueAsync(world, new(1)), TryIssueAsync(world, new(1)));

        answers.Select(answer => answer.StatusCode).Order().Should().Equal(HttpStatusCode.Created, HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("neither")]
    [InlineData("both")]
    [InlineData("machine-without-reason")]
    public async Task A_target_is_a_work_order_or_a_machine_with_a_reason(string wrong)
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (2, 5m));
        var machine = host.Targets.AddMachine();
        object body = wrong switch
        {
            "neither" => new { reason = "x", lines = Lines(new(1), world) },
            "both" => new { workOrderId = world.Order, assetId = machine, reason = "x", lines = Lines(new(1), world) },
            _ => new { assetId = machine, lines = Lines(new(1), world) },
        };

        var refused = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, body);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("inventory.issue_target_invalid");
    }

    [Fact]
    public async Task A_machine_in_service_takes_parts_with_a_reason_and_a_closed_work_order_does_not()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (4, 5m));
        var machine = host.Targets.AddMachine();
        var closed = host.Targets.AddWorkOrder(host.Targets.AddMachine(), open: false);

        var direct = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { assetId = machine, reason = "Dépannage sur site", lines = Lines(new(1), world) });
        var onClosed = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { workOrderId = closed, lines = Lines(new(1), world) });

        direct.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(direct)).GetProperty("assetId").GetGuid().Should().Be(machine);
        onClosed.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(onClosed)).GetProperty("code").GetString().Should().Be("inventory.issue_work_order_unusable");
    }

    [Fact]
    public async Task A_person_who_may_not_issue_is_refused()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, (2, 5m));

        var refused = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company.As(InventoryHost.Finance), new { workOrderId = world.Order, lines = Lines(new(1), world) });

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_item_followed_by_lot_is_issued_from_the_lot_named_and_never_more_than_it_holds()
    {
        var world = await WorldAsync();
        var grease = await CreatedAsync(At($"{Api}/items"), world.Company, new { code = "GRAISSE", name = "Graisse", category = "lubricant", unit = "kg", tracking = "lot" });
        await ReceiveBatchAsync(world, new { itemId = grease, quantity = 5, unitPrice = 2, lot = "L-1" }, new { itemId = grease, quantity = 3, unitPrice = 2, lot = "L-2" });

        var unnamed = await IssueBatchAsync(world, new { itemId = grease, quantity = 1 });
        var tooMuch = await IssueBatchAsync(world, new { itemId = grease, quantity = 6, lot = "l-1 " });
        var fine = await IssueBatchAsync(world, new { itemId = grease, quantity = 2, lot = "l-1 " });

        (await Json(unnamed)).GetProperty("code").GetString().Should().Be("inventory.issue_batch_invalid");
        (await Json(tooMuch)).GetProperty("code").GetString().Should().Be("inventory.stock_short_in_lot");
        fine.StatusCode.Should().Be(HttpStatusCode.Created);
        var held = (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("itemId").GetGuid() == grease);
        held.GetProperty("lots").EnumerateArray().Select(lot => (lot.GetProperty("lot").GetString(), lot.GetProperty("quantity").GetDecimal())).Should().BeEquivalentTo([("L-1", 3m), ("L-2", 3m)]);
    }

    [Fact]
    public async Task Pieces_followed_by_serial_number_leave_one_by_one_and_a_piece_leaves_once()
    {
        var world = await WorldAsync();
        var injector = await CreatedAsync(At($"{Api}/items"), world.Company, new { code = "INJ", name = "Injecteur", category = "spare-part", unit = "pcs", tracking = "serial" });
        await ReceiveBatchAsync(world, new { itemId = injector, quantity = 3, unitPrice = 450, serials = These("S-1", "S-2", "S-3") });

        var fewer = await IssueBatchAsync(world, new { itemId = injector, quantity = 2, serials = These("S-1") });
        var twice = await IssueBatchAsync(world, new { itemId = injector, quantity = 2, serials = These("S-1", "s-1") });
        var fine = await IssueBatchAsync(world, new { itemId = injector, quantity = 2, serials = These("s-1", " S-3") });
        var again = await IssueBatchAsync(world, new { itemId = injector, quantity = 1, serials = These("S-3") });

        (await Json(fewer)).GetProperty("code").GetString().Should().Be("inventory.issue_batch_invalid");
        (await Json(twice)).GetProperty("code").GetString().Should().Be("inventory.issue_batch_invalid");
        fine.StatusCode.Should().Be(HttpStatusCode.Created);
        var line = (await Json(fine)).GetProperty("lines")[0];
        line.GetProperty("serials").EnumerateArray().Select(s => s.GetString()).Should().Equal("S-1", "S-3");
        line.GetProperty("value").GetDecimal().Should().Be(900m);
        (await Json(again)).GetProperty("code").GetString().Should().Be("inventory.issue_serial_missing");
    }

    [Fact]
    public async Task A_store_with_bins_issues_from_a_bin_and_never_more_than_it_holds()
    {
        var world = await WorldAsync();
        var bin = await CreatedAsync(At($"{Api}/warehouses/{world.Store}/bins"), world.Company, new { code = "A-01" });
        var received = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/receipts"), world.Company, new
        {
            supplier = "Comptoir",
            reference = "BL-2",
            receivedOn = "2026-12-01",
            lines = new[] { new { itemId = world.Item, quantity = 3, unitPrice = 2, binId = bin } },
        });
        received.StatusCode.Should().Be(HttpStatusCode.Created);

        var without = await TryIssueAsync(world, new(1));
        var tooMuch = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { workOrderId = world.Order, lines = new[] { new { itemId = world.Item, quantity = 4, binId = bin } } });
        var fine = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { workOrderId = world.Order, lines = new[] { new { itemId = world.Item, quantity = 2, binId = bin } } });

        (await Json(without)).GetProperty("code").GetString().Should().Be("inventory.bin_required");
        (await Json(tooMuch)).GetProperty("code").GetString().Should().Be("inventory.stock_short");
        fine.StatusCode.Should().Be(HttpStatusCode.Created);
        var placed = (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock"))).GetProperty("items")[0].GetProperty("placed")[0];
        placed.GetProperty("quantity").GetDecimal().Should().Be(1m);
    }

    private Task<HttpResponseMessage> IssueBatchAsync(World world, object line) =>
        SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { workOrderId = world.Order, lines = new[] { line } });

    private async Task ReceiveBatchAsync(World world, params object[] lines)
    {
        var response = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/receipts"), world.Company, new { supplier = "Comptoir", reference = "BL-9", receivedOn = "2026-12-01", lines });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static string[] These(params string[] numbers) => numbers;

    private static Uri At(string path) => new(path, UriKind.Relative);

    private static object[] Lines(Quantity quantity, World world) => [new { itemId = world.Item, quantity = quantity.Value }];

    private Task<HttpResponseMessage> TryIssueAsync(World world, Quantity quantity) =>
        SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/issues"), world.Company, new { workOrderId = world.Order, lines = Lines(quantity, world) });

    private async Task<JsonElement> IssueAsync(World world, Quantity quantity)
    {
        var response = await TryIssueAsync(world, quantity);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await Json(response);
    }

    private async Task ReceiveAsync(World world, params (decimal Quantity, decimal Price)[] lines)
    {
        var response = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/receipts"), world.Company, new
        {
            supplier = "Comptoir",
            reference = "BL-1",
            receivedOn = "2026-12-01",
            lines = lines.Select(line => new { itemId = world.Item, quantity = line.Quantity, unitPrice = line.Price }).ToArray(),
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private async Task<JsonElement> GetAsync(World world, Uri path)
    {
        var response = await SendAsync(HttpMethod.Get, path, world.Company);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await Json(response);
    }

    private async Task<World> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = new Company(Guid.Empty, TestTokens.ForPlatformOperator());
        var id = await CreatedAsync(At("/api/v1/tenancy/tenants"), platform, new { slug, name = $"Carrière {slug}" });
        var company = new Company(id, TestTokens.ForTenant(id));
        var store = await CreatedAsync(At($"{Api}/warehouses"), company, new { siteId = host.Sites.Add(), name = "Magasin", kind = "site" });
        var item = await CreatedAsync(At($"{Api}/items"), company, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" });
        return new(company, store, item, host.Targets.AddWorkOrder(host.Targets.AddMachine()));
    }

    private async Task<Guid> CreatedAsync(Uri path, Company company, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, company, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Company company, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", company.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
