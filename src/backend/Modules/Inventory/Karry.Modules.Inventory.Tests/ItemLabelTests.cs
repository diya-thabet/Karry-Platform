using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Labels;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-02 AC2: the QR labels of items (ADR-0056 §9).</summary>
[Trait("Story", "US-P5-INV-02")]
public sealed class ItemLabelTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly Uri Sheet = new("/api/v1/inventory/items/labels/sheet", UriKind.Relative);

    private static readonly Uri Items = new("/api/v1/inventory/items", UriKind.Relative);

    private static readonly Part Oil = new("HUILE", "Huile moteur", "l");

    private static readonly Part Tooth = new("DENT", "Dent de godet", "pcs");

    /// <summary>What an item is added with, and what its label shows.</summary>
    private sealed record Part(string Code, string Name, string Unit);

    private sealed record Company(string Token);

    private sealed record Stocked(Guid Id, Part Part);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sheet_carries_the_items_identifier_in_the_order_given_with_copies()
    {
        var admin = await CompanyAsync();
        var oil = await ItemAsync(admin, Oil);
        var tooth = await ItemAsync(admin, Tooth);

        var response = await SendAsync(Sheet, admin, new { itemIds = new[] { tooth.Id, oil.Id, oil.Id }, skip = 2 });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var expected = QrLabelSheet.Render([Face(tooth), Face(oil), Face(oil)], 2);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(expected);
    }

    [Fact]
    public void An_item_label_is_not_a_machine_label()
    {
        var id = new StockItemId(Guid.Parse("0192f0c1-0000-7000-8000-000000000701"));

        ItemLabels.Text(id).Should().Be("KRI1:0192F0C1000070008000000000000701");
    }

    [Fact]
    public async Task A_sheet_is_refused_when_empty_too_long_or_with_another_companys_item()
    {
        var admin = await CompanyAsync();
        var other = await CompanyAsync();
        var mine = (await ItemAsync(admin, Oil)).Id;
        var theirs = (await ItemAsync(other, Oil)).Id;

        foreach (var body in new object[] { new { itemIds = Array.Empty<Guid>() }, new { itemIds = new[] { mine }, skip = 24 }, new { itemIds = Enumerable.Repeat(mine, 241) } })
        {
            (await CodeAsync(await SendAsync(Sheet, admin, body))).Should().Be("inventory.label_sheet_invalid");
        }

        var across = await SendAsync(Sheet, admin, new { itemIds = new[] { mine, theirs } });
        across.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeAsync(across)).Should().Be("inventory.item_not_found");
    }

    private static LabelFace Face(Stocked item) =>
        new(ItemLabels.Text(new StockItemId(item.Id)), item.Part.Code, item.Part.Name, item.Part.Unit);

    private async Task<Company> CompanyAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = new Company(TestTokens.ForPlatformOperator());
        var response = await SendAsync(new Uri("/api/v1/tenancy/tenants", UriKind.Relative), platform, new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return new(TestTokens.ForTenant((await JsonAsync(response)).GetProperty("id").GetGuid()));
    }

    private async Task<Stocked> ItemAsync(Company company, Part part)
    {
        var response = await SendAsync(Items, company, new { code = part.Code, name = part.Name, category = "consumable", unit = part.Unit });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return new((await JsonAsync(response)).GetProperty("id").GetGuid(), part);
    }

    private async Task<HttpResponseMessage> SendAsync(Uri path, Company company, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", company.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
