using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Identity.Tests.Api;

/// <summary>What the suites read, or change, behind the API: the seats a company uses, its users and their failed sign-ins.</summary>
internal static class IdentityRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<long> SeatsAsync(this IdentityHost host, Guid tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return await scope.ServiceProvider.GetServices<IUsageSource>()
            .Single(s => s.Metric == Metrics.OfficeUsers).CountAsync(Ct);
    }

    public static async Task<string> SubjectAsync(this IdentityHost host, string email)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT subject FROM identity.users WHERE email = $1", connection) { Parameters = { new() { Value = email } } };
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task ExecuteAsync(this IdentityHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public static async Task<List<string>> ReasonsAsync(this IdentityHost host, string subject)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT f.reason FROM identity.sign_in_failures f JOIN identity.users u ON u.id = f.user_id WHERE u.subject = $1 ORDER BY f.occurred_at", connection)
        {
            Parameters = { new() { Value = subject } },
        };
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var reasons = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            reasons.Add(reader.GetString(0));
        }

        return reasons;
    }
}
