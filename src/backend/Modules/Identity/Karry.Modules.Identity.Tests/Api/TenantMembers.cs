using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Identity.Tests.Api;

/// <summary>
/// Drives the API as members of fresh tenants: users are seeded straight into the database (roles as given, default or
/// custom) and their tokens come from the test issuer, optionally with a recent sign-in (<c>auth_time</c>).
/// </summary>
public sealed class TenantMembers(IdentityHost host)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<Guid> TenantAsync() => (await CompanyAsync()).Id;

    /// <summary>A fresh tenant and its slug (the company part of its addresses).</summary>
    public async Task<(Guid Id, string Slug)> CompanyAsync()
    {
        var slug = $"az-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
        return ((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid(), slug);
    }

    /// <summary>An active office user with these roles; returns a token for them (signed in long ago: no step-up).</summary>
    public Task<string> MemberAsync(Guid tenant, params (string Role, Guid? Site)[] roles) => MemberAsync(tenant, null, roles);

    /// <summary>As above; <paramref name="signedInAt"/> becomes the token's <c>auth_time</c>.</summary>
    public async Task<string> MemberAsync(Guid tenant, DateTimeOffset? signedInAt, params (string Role, Guid? Site)[] roles)
    {
        var subject = $"member-{Guid.NewGuid():N}";
        await InsertAsync(tenant, Person.Office(subject, roles));
        return TokenFor(tenant, subject, signedInAt);
    }

    /// <summary>A token of a person who just typed their password (step-up done).</summary>
    public string Recent(Guid tenant, string subject) => TokenFor(tenant, subject, host.Clock.GetUtcNow());

    public Task<Guid> FieldUserAsync(Guid tenant, params (string Role, Guid? Site)[] roles) =>
        InsertAsync(tenant, Person.Field($"E-{Guid.NewGuid():N}"[..20], roles));

    public async Task<Guid> InsertAsync(Guid tenant, Person person)
    {
        var id = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO identity.users (id, tenant_id, kind, status, first_name, last_name, subject, employee_id, roles, created_at)
            VALUES ($1, $2, $3, 'Active', 'Seeded', 'Member', $4, $5, $6::jsonb, now())
            """, connection);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(tenant);
        insert.Parameters.AddWithValue(person.Kind);
        insert.Parameters.AddWithValue((object?)person.Subject ?? DBNull.Value);
        insert.Parameters.AddWithValue((object?)person.EmployeeId ?? DBNull.Value);
        insert.Parameters.AddWithValue(JsonSerializer.Serialize(person.Roles.Select(r => new { role = r.Role, siteId = r.Site })));
        await insert.ExecuteNonQueryAsync(Ct);
        return id;
    }

    /// <summary>Ledger events of a tenant, oldest first (type, payload).</summary>
    public async Task<List<(string Type, JsonElement Payload)>> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT event_type, payload::text FROM audit.ledger_entries WHERE tenant_id = $1 ORDER BY seq", connection);
        command.Parameters.AddWithValue(tenant);
        var events = new List<(string, JsonElement)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            events.Add((reader.GetString(0), JsonDocument.Parse(reader.GetString(1)).RootElement.Clone()));
        }

        return events;
    }

    public Task<HttpResponseMessage> SendAsync(ApiCall call) => host.Client.SendAsync(call, Ct);

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(status, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task ExpectProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    public static async Task ExpectForbiddenAsync(HttpResponseMessage response) =>
        await ExpectProblemAsync(response, HttpStatusCode.Forbidden, PermissionMiddleware.ForbiddenCode);

    private static string TokenFor(Guid tenant, string subject, DateTimeOffset? signedInAt) => signedInAt is { } at
        ? TestTokens.Create(subject, (Karry.BuildingBlocks.Tenancy.TenantResolutionMiddleware.TenantClaim, tenant.ToString()),
            (PermissionMiddleware.AuthTimeClaim, at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)))
        : TestTokens.ForTenant(tenant, subject);
}
