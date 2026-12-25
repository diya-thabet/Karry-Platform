using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Materials.Tests;

/// <summary>What the suites ask of the host: companies, their materials and conversions, and what the ledger holds.</summary>
internal static class MaterialsCalls
{
    public static readonly DateOnly Jan1 = new(2026, 1, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A gravel with its densities from 1 January 2026.</summary>
    public static object Gravel(string code = "g-8/16") => new
    {
        code,
        name = "Gravier 8/16",
        kind = "product",
        densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
        effectiveFrom = Iso(Jan1),
    };

    /// <summary>28.40 t into loose m³, with the densities of a day (null: today's).</summary>
    public static object Conversion(string? on) => new { quantity = new { value = 28.40m, unit = "t", state = (string?)null }, unit = "m3", state = "loose", on };

    public static Task<HttpResponseMessage> SendAsync(this MaterialsHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    public static async Task<JsonElement> ConvertAsync(this MaterialsHost host, string token, Guid id, string on)
    {
        using var response = await host.SendAsync(ApiCall.Post($"/api/v1/materials/{id}/conversions", Conversion(on)) with { Token = token });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    /// <summary>The ID of a new gravel.</summary>
    public static async Task<Guid> CreateAsync(this MaterialsHost host, string token)
    {
        using var created = await host.SendAsync(ApiCall.Post("/api/v1/materials", Gravel()) with { Token = token });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(created)).GetProperty("id").GetGuid();
    }

    /// <summary>A new company, and the token of one of its people.</summary>
    public static async Task<(Guid Tenant, string Token)> TenantAsync(this MaterialsHost host)
    {
        var slug = $"m-{Guid.NewGuid():N}"[..20];
        using var response = await host.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return (tenant, TestTokens.ForTenant(tenant));
    }

    /// <summary>The company's material events in the ledger, in order.</summary>
    public static Task<string> LedgerAsync(this MaterialsHost host, Guid tenant) =>
        host.ScalarAsync<string>($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'materials.%'");

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    public static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    public static async Task<T> ScalarAsync<T>(this MaterialsHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
