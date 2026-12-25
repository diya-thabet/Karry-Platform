using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Integrity.Tests;

/// <summary>What the suites do behind the API: a rule run as its module runs it, and the database as its owner.</summary>
internal static class IntegrityRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A module syncing its findings in its own transaction, as FieldOps does on every fact (ADR-0036 §3).</summary>
    public static async Task SyncAsync(this IntegrityHost host, Guid tenant, RuleFindings found)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IIntegrityFlags>().SyncAsync(connection, transaction, found, Ct);
        await transaction.CommitAsync(Ct);
    }

    public static async Task<T> ScalarAsync<T>(this IntegrityHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task ExecuteAsync(this IntegrityHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
