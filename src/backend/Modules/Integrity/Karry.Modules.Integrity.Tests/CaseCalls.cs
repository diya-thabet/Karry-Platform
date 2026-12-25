using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>One request on cases, by default from a company administrator who has just signed in.</summary>
internal sealed record CaseCall(Guid Tenant, HttpMethod Method, string Path, object? Body = null)
{
    public string Subject { get; init; } = "admin-1";

    public bool Recent { get; init; } = true;

    /// <summary>The case file whose version the request is made on.</summary>
    public JsonElement? Of { get; init; }
}

/// <summary>Asks for cases, the dashboard and the leaderboards.</summary>
internal static class CaseCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> SendAsync(IntegrityHost host, CaseCall call) => host.SendAsync(new ApiCall
    {
        Method = call.Method,
        Path = call.Path,
        Body = call.Body,
        Token = call.Recent ? Recent(call.Tenant, call.Subject) : TestTokens.ForTenant(call.Tenant, call.Subject),
        IfMatch = call.Of?.GetProperty("case").GetProperty("version").GetString(),
    });

    /// <summary>The answer to a request that must succeed.</summary>
    public static async Task<JsonElement> CaseAsync(this IntegrityHost host, CaseCall call)
    {
        using var response = await SendAsync(host, call);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync(Ct);
    }

    /// <summary>The status and code of the answer.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> RefusedAsync(this IntegrityHost host, CaseCall call)
    {
        using var response = await SendAsync(host, call);
        var said = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, said.Contains("\"code\"", StringComparison.Ordinal) ? JsonDocument.Parse(said).RootElement.GetProperty("code").GetString() : null);
    }

    /// <summary>What the company's ledger holds about its cases, in order.</summary>
    public static async Task<List<string>> CaseEventsAsync(this IntegrityHost host, Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT event_type FROM audit.ledger_entries WHERE tenant_id = $1 AND event_type LIKE 'integrity.case%' ORDER BY seq", connection);
        command.Parameters.AddWithValue(tenant);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var events = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            events.Add(reader.GetString(0));
        }

        return events;
    }
}
