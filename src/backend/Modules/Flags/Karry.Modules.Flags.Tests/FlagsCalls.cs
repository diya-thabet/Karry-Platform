using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Flags.Tests;

/// <summary>What the suite asks of the host: companies, flag changes by an operator, and the value a person of a company gets.</summary>
internal static class FlagsCalls
{
    /// <summary>The flag the suite changes; on by default.</summary>
    public const string Banner = "portal.usage-banner";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> SendAsync(this FlagsHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>An operator's change of a flag.</summary>
    public static Task<HttpResponseMessage> SetAsync(this FlagsHost host, string path, object body) =>
        host.SendAsync(ApiCall.Put(path, body) with { Token = TestTokens.ForPlatformOperator() });

    /// <summary>The banner's value for a person of the company.</summary>
    public static async Task<bool> FlagAsync(this FlagsHost host, Guid tenant, string subject)
    {
        using var response = await host.SendAsync(ApiCall.Get("/api/v1/flags") with { Token = TestTokens.ForTenant(tenant, subject) });
        return (await response.JsonAsync(Ct)).GetProperty("flags").GetProperty(Banner).GetBoolean();
    }

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this FlagsHost host)
    {
        var slug = $"f-{Guid.NewGuid():N}"[..20];
        using var response = await host.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.JsonAsync(Ct)).GetProperty("id").GetGuid();
    }

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>How many flag changes the company's ledger holds.</summary>
    public static Task<long> LedgerAsync(this FlagsHost host, Guid tenant) =>
        ScalarAsync(host.Database.Admin, $"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'flags.tenant_flag_changed.v1'");

    public static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct) ?? 0L, CultureInfo.InvariantCulture);
    }
}
