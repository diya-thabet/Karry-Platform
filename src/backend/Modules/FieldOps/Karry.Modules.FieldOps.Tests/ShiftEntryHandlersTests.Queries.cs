using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>What a company reads back, under row-level security.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    /// <summary>The company's integrity flags, oldest first: in full, or as key and state (open, or the reason it closed).</summary>
    private Task<List<string>> FlagsAsync(Guid tenant, bool brief = false) => RowsAsync(tenant, brief
        ? "SELECT key || '|' || coalesce(close_reason, 'open') FROM integrity.flags WHERE rule = 'RULE-FO-01' ORDER BY opened_at, key"
        : "SELECT rule || '|' || severity || '|' || subject_type || '|' || subject_id || '|' || key || '|' || site_id || '|' || coalesce(close_reason, 'open') || '|' "
            + "|| related::text || '|' || evidence::text || '|' || details::text FROM integrity.flags WHERE rule = 'RULE-FO-01' ORDER BY opened_at, key");

    private async Task NothingWrittenAsync() =>
        (await ScalarAsync<long>(database.Admin, "SELECT (SELECT count(*) FROM fieldops.shift_entries) + (SELECT count(*) FROM audit.signature_envelopes) + (SELECT count(*) FROM audit.ledger_entries)"))
            .Should().Be(0);

    private async Task<List<string>> RowsAsync(Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetTenantAsync(connection, transaction, tenant);

        var rows = new List<string>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(reader.GetString(0));
            }
        }

        await transaction.CommitAsync(Ct);
        return rows;
    }

    /// <summary>Row-level security reads the company from the transaction's <c>app.tenant_id</c>.</summary>
    private static async Task SetTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenant)
    {
        await using var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction);
        await set.ExecuteNonQueryAsync(Ct);
    }
}
