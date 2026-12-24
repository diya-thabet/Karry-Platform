using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Maintenance.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What parts issued from a store cost a work order (US-P5-INV-05 AC3).</summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class PartIssueApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly string[] Excavators = ["excavator"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Yard(Guid Tenant, string Token, Guid Machine, Guid Order);

    /// <summary>An issue as Inventory tells of it: to a work order, or (none) to the machine, for so much.</summary>
    private sealed record Told(Guid Issue, Guid? Order, decimal Total)
    {
        public string Currency { get; init; } = "TND";
    }

    [Fact]
    public async Task What_parts_issued_to_a_work_order_cost_is_kept_on_it_once_for_each_issue()
    {
        var yard = await YardAsync();
        var first = new Told(Guid.CreateVersion7(), yard.Order, 30.5m);

        await TellAsync(yard, first);
        await TellAsync(yard, first);
        await TellAsync(yard, new Told(Guid.CreateVersion7(), yard.Order, 10m));
        await TellAsync(yard, new Told(Guid.CreateVersion7(), null, 999m));

        var order = await GetAsync(yard);
        (order.GetProperty("issuedPartsCost").GetDecimal(), order.GetProperty("issuedPartsCurrency").GetString()).Should().Be((40.5m, "TND"));
    }

    [Fact]
    public async Task A_work_order_nothing_was_issued_to_shows_no_issued_cost()
    {
        var yard = await YardAsync();

        var order = await GetAsync(yard);

        order.GetProperty("issuedPartsCost").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task What_stores_of_two_currencies_issued_is_shown_in_each_and_never_added_together()
    {
        var yard = await YardAsync();
        await TellAsync(yard, new Told(Guid.CreateVersion7(), yard.Order, 30m));
        await TellAsync(yard, new Told(Guid.CreateVersion7(), yard.Order, 7m) { Currency = "EUR" });
        await TellAsync(yard, new Told(Guid.CreateVersion7(), yard.Order, -10m));

        var order = await GetAsync(yard);

        order.GetProperty("issuedParts").EnumerateArray().Select(one => (one.GetProperty("currency").GetString(), one.GetProperty("amount").GetDecimal()))
            .Should().Equal(("TND", 20m), ("EUR", 7m));
        order.GetProperty("issuedPartsCost").GetDecimal().Should().Be(20m, "those who read the first amount still find it");
    }

    [Fact]
    public async Task A_replacement_is_offered_the_pieces_issued_to_it_that_are_not_on_the_machine_yet()
    {
        var yard = await YardAsync();
        var part = await SendAsync(HttpMethod.Post, "/api/v1/maintenance/component-types", yard.Token, new
        {
            name = "Injecteur",
            category = "wear-part",
            assetTypes = Excavators,
            criticality = "A",
            leadTimeDays = 10,
            lives = new[] { new { unit = "days", amount = 100 } },
        });
        await SendAsync(HttpMethod.Post, $"/api/v1/maintenance/assets/{yard.Machine}/components", yard.Token, new
        {
            componentTypeId = part.GetProperty("id").GetGuid(),
            position = "Cylindre 1",
            serialNumber = "sn-1",
            installedAt = DateTimeOffset.UtcNow.AddDays(-1),
            readings = Array.Empty<object>(),
        });
        host.Pieces.Of[yard.Order] = [new IssuedPiece("INJ-01", "SN-1"), new IssuedPiece("INJ-01", "SN-2")];

        var offered = await GetAsync(yard, "/issued-pieces");

        offered.GetProperty("items").EnumerateArray().Select(piece => (piece.GetProperty("itemCode").GetString(), piece.GetProperty("serial").GetString()))
            .Should().Equal(("INJ-01", "SN-2"));
    }

    [Fact]
    public async Task What_was_kept_of_an_issue_can_be_asked_by_its_company_only()
    {
        var (yard, other) = (await YardAsync(), await YardAsync());
        var (told, never) = (new Told(Guid.CreateVersion7(), yard.Order, 30.5m), Guid.CreateVersion7());
        await TellAsync(yard, told);

        (await KeptAsync(yard, told.Issue, never)).Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [told.Issue] = 30.5m });
        (await KeptAsync(other, told.Issue)).Should().BeEmpty();
    }

    private async Task<IReadOnlyDictionary<Guid, decimal>> KeptAsync(Yard yard, params Guid[] issues)
    {
        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(yard.Tenant));
        return await services.ServiceProvider.GetRequiredService<IIssuedPartCosts>().OfIssuesAsync(issues, Ct);
    }

    private async Task TellAsync(Yard yard, Told told)
    {
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{yard.Tenant}', true)", connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(yard.Tenant));
        var summary = new StockIssueSummary(told.Issue, Guid.CreateVersion7(), told.Order, yard.Machine) { Currency = told.Currency, Total = told.Total, IssuedAt = DateTimeOffset.UtcNow };
        foreach (var subscriber in services.ServiceProvider.GetServices<IStockIssueSubscriber>())
        {
            await subscriber.HandleAsync(summary, connection, transaction, Ct);
        }

        await transaction.CommitAsync(Ct);
    }

    private async Task<JsonElement> GetAsync(Yard yard, string of = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/v1/maintenance/work-orders/{yard.Order}{of}", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", yard.Token);
        var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private async Task<Yard> YardAsync()
    {
        var slug = $"p-{Guid.NewGuid():N}"[..20];
        var created = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        var tenant = created.GetProperty("id").GetGuid();
        var token = TestTokens.ForTenant(tenant);
        var machine = host.Registry.Excavator(new Excavated(Guid.CreateVersion7())).Machine;
        var order = await SendAsync(HttpMethod.Post, "/api/v1/maintenance/work-orders", token, new { assetId = machine, type = "corrective", priority = "high", description = "Hydraulic leak", downtimeRequired = false, tasks = Array.Empty<string>() });
        return new Yard(tenant, token, machine, order.GetProperty("id").GetGuid());
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string token, object body)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }
}
