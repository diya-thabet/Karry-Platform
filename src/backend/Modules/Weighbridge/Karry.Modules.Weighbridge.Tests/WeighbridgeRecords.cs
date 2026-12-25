using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>What the suites read, or try to change, behind the API: the module's own services and the database.</summary>
internal static class WeighbridgeRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The module's services as one company sees them.</summary>
    public static AsyncServiceScope ScopeOf(this WeighbridgeHost host, Guid tenant)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return scope;
    }

    /// <summary>The company's events of a kind (<c>weighbridge.ticket%</c>), in the order of its ledger; null when there is none.</summary>
    public static Task<string?> LedgerAsync(this WeighbridgeHost host, Guid tenant, string events = "weighbridge.%") =>
        host.ScalarAsync<string>($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE '{events}'");

    public static Task<long> LedgerCountAsync(this WeighbridgeHost host, Guid tenant, string eventType) =>
        host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{eventType}'");

    /// <summary>The value read, or the default of its type when there is none.</summary>
    public static async Task<T?> ScalarAsync<T>(this WeighbridgeHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct) is T value ? value : default;
    }

    /// <summary>The first column of every row, as text.</summary>
    public static async Task<IReadOnlyList<string>> TextsAsync(this WeighbridgeHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var texts = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            texts.Add(reader.GetString(0));
        }

        return texts;
    }

    public static async Task ExecuteAsync(this WeighbridgeHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
