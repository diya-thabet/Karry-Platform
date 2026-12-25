using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.Modules.Organization.Contracts;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Documents.Tests;

/// <summary>What the ticket suites need of the host: a company, a site, and what the database holds.</summary>
internal static class DocumentsCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this DocumentsHost host)
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name = $"Carrière {slug}" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForPlatformOperator());
        using var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    /// <summary>A quarry the company has.</summary>
    public static Guid Site(this DocumentsHost host)
    {
        var site = new SiteSummary(Guid.CreateVersion7(), "NORD", "Carrière Nord", "Africa/Tunis", false);
        host.Field.Sites[site.Id] = site;
        return site.Id;
    }

    /// <summary>The one value a query gives, as text.</summary>
    public static async Task<string> RowAsync(this DocumentsHost host, string sql)
    {
        await using var admin = new NpgsqlConnection(host.Database.Admin);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>The company's one ledger entry of this kind.</summary>
    public static async Task<JsonElement> LedgerAsync(this DocumentsHost host, Guid tenant, string eventType) => JsonDocument.Parse(await host.RowAsync(
        $"SELECT payload FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{eventType}'")).RootElement;
}
