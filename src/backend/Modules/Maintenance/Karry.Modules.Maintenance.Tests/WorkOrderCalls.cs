using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What one person does with work orders over HTTP: asks for one, moves it on, reads the list.</summary>
internal sealed class WorkOrderCalls(MaintenanceHost host, string token)
{
    private const string Orders = "/api/v1/maintenance/work-orders";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A new company.</summary>
    public static async Task<Guid> TenantAsync(MaintenanceHost host)
    {
        var slug = $"l-{Guid.NewGuid():N}"[..20];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name = $"Carrière {slug}" }) };
        var created = await new WorkOrderCalls(host, TestTokens.ForPlatformOperator()).SendAsync(request);
        return (await Json(created)).GetProperty("id").GetGuid();
    }

    /// <summary>Corrective work asked for on a new excavator.</summary>
    public async Task<PlacedOrder> OrderAsync(Excavated excavated)
    {
        var (machine, _) = host.Registry.Excavator(excavated);
        using var request = new HttpRequestMessage(HttpMethod.Post, Orders) { Content = JsonContent.Create(new { assetId = machine, type = "corrective", description = "Hydraulic leak" }) };
        var made = await SendAsync(request);
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        return new PlacedOrder((await Json(made)).GetProperty("id").GetGuid(), machine);
    }

    public async Task<HttpResponseMessage> ActAsync(PlacedOrder order, object step)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Orders}/{order.Id}/actions") { Content = JsonContent.Create(step) };
        return await SendAsync(request);
    }

    /// <summary>How many orders this person is shown, and whether the list says there are more.</summary>
    public async Task<(int Orders, bool More)> ListAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Orders);
        var listed = await Json(await SendAsync(request));
        return (listed.GetProperty("items").GetArrayLength(), listed.GetProperty("more").GetBoolean());
    }

    /// <summary>Saves a form filled from <paramref name="version"/>.</summary>
    public async Task<HttpResponseMessage> SaveAsync(string path, object body, JsonElement version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/maintenance/{path}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", version.GetString());
        return await SendAsync(request);
    }

    public async Task<JsonElement> MakePlanAsync(object plan)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/maintenance/plans") { Content = JsonContent.Create(plan) };
        return await Json(await SendAsync(request));
    }

    public static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }
}

/// <summary>A work order a test asked for, and its machine.</summary>
internal sealed record PlacedOrder(Guid Id, Guid Machine);
