using Npgsql;

namespace Karry.Host.IntegrationTests;

/// <summary>What the uploads left in the database, per tablet.</summary>
public sealed partial class SyncBatchesTests
{
    private sealed record InboxRow(Guid Id, long Sequence, string Type, string Body, string Signature, string Status);

    private async Task<List<(Guid Command, Guid Site)>> HandledAsync(Guid deviceId) =>
        await RowsAsync($"SELECT h.command_id, h.site_id FROM {TestCommandHandler.Table} h JOIN sync.inbox i ON i.id = h.command_id AND i.device_id = h.device_id WHERE h.device_id = $1 ORDER BY i.sequence",
            deviceId, r => (r.GetGuid(0), r.GetGuid(1)));

    private async Task<List<(Guid Command, string Outcome, string Flags)>> ProcessedAsync(Guid deviceId) =>
        await RowsAsync("SELECT p.command_id, p.outcome, array_to_string(p.flags, ',') FROM sync.processed_commands p JOIN sync.inbox i ON i.id = p.command_id AND i.device_id = p.device_id WHERE p.device_id = $1 ORDER BY i.sequence",
            deviceId, r => (r.GetGuid(0), r.GetString(1), r.GetString(2)));

    private async Task<List<(Guid Command, string Body, string Reason)>> UnhandledAsync(Guid deviceId) =>
        await RowsAsync("SELECT id, body, reason FROM sync.unhandled_commands WHERE device_id = $1 ORDER BY sequence",
            deviceId, r => (r.GetGuid(0), r.GetString(1), r.GetString(2)));

    private async Task<List<T>> RowsAsync<T>(string sql, Guid deviceId, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync();
        await using var query = new NpgsqlCommand(sql, connection);
        query.Parameters.AddWithValue(deviceId);
        await using var reader = await query.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private async Task<List<InboxRow>> InboxAsync(Guid deviceId) =>
        await RowsAsync("SELECT id, sequence, type, body, signature, status FROM sync.inbox WHERE device_id = $1 ORDER BY sequence, status",
            deviceId, r => new InboxRow(r.GetGuid(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));

    /// <summary>Runs <paramref name="sql"/> (<c>$1</c> = the device) as the application role working for <paramref name="tenant"/>.</summary>
    private async Task<object?> AsTenantAsync(Guid tenant, string sql, Guid deviceId)
    {
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true)", connection, transaction))
        {
            set.Parameters.AddWithValue(tenant.ToString());
            await set.ExecuteNonQueryAsync();
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue(deviceId);
        return await command.ExecuteScalarAsync();
    }
}
