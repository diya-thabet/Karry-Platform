using System.Data.Common;
using Karry.BuildingBlocks.Sync;
using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Statements past row-level security, and the joined transaction.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    private Task ExecuteAsAdminAsync(string sql) => ExecuteAsync(database.Admin, sql);

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}
