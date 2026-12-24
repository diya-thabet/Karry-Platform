using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>What the API answered: its status, and its body.</summary>
public sealed record Answer(HttpStatusCode Status, JsonElement Body)
{
    public Guid Id => Status == HttpStatusCode.Created ? Body.GetProperty("id").GetGuid() : throw new InvalidOperationException($"{Status}: {Body}");

    /// <summary>The error code of a refusal; the status when it was none.</summary>
    public string Code => Body.TryGetProperty("code", out var code) ? code.GetString()! : Status.ToString();
}

/// <summary>A path of the API; under Inventory unless it starts with a slash.</summary>
public readonly record struct Route(string Path)
{
    public Uri Uri => new(Path.StartsWith('/') ? Path : $"/api/v1/inventory/{Path}", UriKind.Relative);
}

/// <summary>How an item is followed.</summary>
public enum Followed
{
    Not,
    ByLot,
    BySerial,
}

/// <summary>A fresh company with one store and a work order, driven through the API as a storekeeper would.</summary>
public sealed class StoreDriver
{
    private readonly InventoryHost host;

    private StoreDriver(InventoryHost host) => this.host = host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Guid Company { get; private set; }

    public Guid Site { get; private set; }

    public Guid Store { get; private set; }

    public Guid Order { get; private set; }

    /// <summary>Who asks; the company's administrator when null.</summary>
    public string? Subject { get; set; }

    public static async Task<StoreDriver> StartAsync(InventoryHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var driver = new StoreDriver(host);
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        driver.Company = (await driver.PostAsync(new("/api/v1/tenancy/tenants"), new { slug, name = $"Carrière {slug}" })).Id;
        driver.Site = host.Sites.Add();
        driver.Store = (await driver.PostAsync(new("warehouses"), new { siteId = driver.Site, name = "Magasin", kind = "site" })).Id;
        driver.Order = host.Targets.AddWorkOrder(host.Targets.AddMachine());
        return driver;
    }

    public async Task<Guid> ItemAsync(string code, Followed followed = Followed.Not)
    {
        var tracking = followed switch { Followed.ByLot => "lot", Followed.BySerial => "serial", _ => "none" };
        return (await PostAsync(new("items"), new { code, name = code, category = "spare-part", unit = "pcs", tracking })).Id;
    }

    public async Task ReceiveAsync(params object[] lines) =>
        _ = (await PostAsync(new($"warehouses/{Store}/receipts"), new { supplier = "Comptoir", reference = "BL-1", receivedOn = "2026-12-01", lines })).Id;

    public Task<Answer> IssueAsync(params object[] lines) => PostAsync(new($"warehouses/{Store}/issues"), new { workOrderId = Order, lines });

    public Task<Answer> ReturnAsync(Guid issue, params object[] lines) => PostAsync(new($"warehouses/{Store}/issues/{issue}/returns"), new { lines });

    public async Task<JsonElement> HeldAsync(Guid item) =>
        (await GetAsync(new($"warehouses/{Store}/stock"))).Body.GetProperty("items").EnumerateArray().Single(held => held.GetProperty("itemId").GetGuid() == item);

    /// <summary>What the nightly check finds wrong in this company (ADR-0057 §14).</summary>
    public async Task<IReadOnlyList<StockDifference>> DifferencesAsync() =>
        (await host.Services.GetRequiredService<StockLedgerCheck>().RunAsync(Ct)).Found.GetValueOrDefault(Company) ?? [];

    public Task<Answer> PostAsync(Route route, object body) => SendAsync(HttpMethod.Post, route, body);

    public Task<Answer> PutAsync(Route route, object body) => SendAsync(HttpMethod.Put, route, body);

    public Task<Answer> GetAsync(Route route) => SendAsync(HttpMethod.Get, route, null);

    private async Task<Answer> SendAsync(HttpMethod method, Route route, object? body)
    {
        using var request = new HttpRequestMessage(method, route.Uri) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return new(response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private string Token
    {
        get
        {
            if (Company == Guid.Empty)
            {
                return TestTokens.ForPlatformOperator();
            }

            return Subject is null ? TestTokens.ForTenant(Company) : TestTokens.ForTenant(Company, Subject);
        }
    }
}
