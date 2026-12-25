using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>What the API suites ask of the host: a company, an answer, and what the database holds.</summary>
internal static class FieldOpsCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The token of the company's administrator.</summary>
    public static string Admin(Guid tenant) => TestTokens.ForTenant(tenant, "admin-1");

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this FieldOpsHost host)
    {
        var slug = $"f-{Guid.NewGuid():N}"[..20];
        using var response = await host.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static Task<HttpResponseMessage> SendAsync(this FieldOpsHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>A page of the module (<paramref name="path"/> after <c>/api/v1/fieldops</c>) as the holder of the token reads it.</summary>
    public static Task<HttpResponseMessage> GetAsync(this FieldOpsHost host, string path, string token) =>
        host.SendAsync(ApiCall.Get("/api/v1/fieldops" + path) with { Token = token });

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>The one value a query gives, read as the database's owner.</summary>
    public static async Task<T> ScalarAsync<T>(this FieldOpsHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
