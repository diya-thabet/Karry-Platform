using Npgsql;

namespace Karry.Modules.Trust.Tests;

/// <summary>One statement on a test's database, on a connection of its own.</summary>
internal static class TrustSql
{
    public static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>In a transaction of the application's, working for <paramref name="tenant"/> (row-level security applies).</summary>
    public static async Task AsTenantAsync(string connectionString, Guid tenant, Func<NpgsqlTransaction, Task> work)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction))
        {
            await set.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await work(transaction);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }
}
