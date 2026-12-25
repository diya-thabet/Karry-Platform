using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Assets.Tests;

/// <summary>What the suites read, or try to change, behind the API: the database, the ledger and the module's own services.</summary>
internal static class AssetsRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The module's services as one company sees them.</summary>
    public static AsyncServiceScope ScopeOf(this AssetsHost host, Guid tenant)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return scope;
    }

    /// <summary>The machines the plan's limit counts.</summary>
    public static async Task<long> UsageAsync(this AssetsHost host, Guid tenant)
    {
        await using var scope = host.ScopeOf(tenant);
        return await scope.ServiceProvider.GetServices<IUsageSource>().Single(s => s.Metric == Metrics.Assets).CountAsync(Ct);
    }

    public static Task<long> LedgerCountAsync(this AssetsHost host, Guid tenant, string eventType) =>
        host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{eventType}'");

    public static async Task<T> ScalarAsync<T>(this AssetsHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Runs <paramref name="sql"/> on <paramref name="connectionString"/> inside the tenant's RLS context.</summary>
    public static async Task InTenantAsync(string connectionString, Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
