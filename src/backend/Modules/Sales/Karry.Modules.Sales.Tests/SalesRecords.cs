using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Sales.Tests;

/// <summary>What the suites read behind the API: the module's own services, the database and the ledger.</summary>
internal static class SalesRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The module's services as one company sees them.</summary>
    public static AsyncServiceScope ScopeOf(this SalesHost host, Guid tenant)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return scope;
    }

    /// <summary>The company's sales events, in the order of its ledger.</summary>
    public static Task<string> LedgerAsync(this SalesHost host, Guid tenant) =>
        host.ScalarAsync<string>($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'sales.%'");

    public static Task<long> LedgerCountAsync(this SalesHost host, Guid tenant, string eventType) =>
        host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{eventType}'");

    public static async Task<T> ScalarAsync<T>(this SalesHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
