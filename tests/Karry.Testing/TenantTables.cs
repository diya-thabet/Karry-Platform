using Npgsql;

namespace Karry.Testing;

/// <summary>A table of a Karry schema: its tenant column (<c>uuid?</c> when it may be null) and its row-level security.</summary>
internal sealed record TenantTable(string Schema, string Name)
{
    public string? TenantColumn { get; init; }

    public bool RlsEnabled { get; init; }

    public bool RlsForced { get; init; }

    public string? Using { get; init; }

    public string? WithCheck { get; init; }

    public string FullName => $"{Schema}.{Name}";
}

/// <summary>Reads the tables of the migrated database, as PostgreSQL describes them.</summary>
internal static class TenantTables
{
    private static readonly string[] SystemSchemas = ["public", "information_schema", "pg_catalog", "pg_toast", "timescaledb_information", "timescaledb_experimental", "_timescaledb_catalog", "_timescaledb_internal", "_timescaledb_config", "_timescaledb_cache", "_timescaledb_functions", "toolkit_experimental", "topology", "tiger", "tiger_data"];

    public static async Task<IReadOnlyList<TenantTable>> ReadAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT n.nspname, c.relname,
                   (SELECT CASE WHEN a.attnotnull THEN 'uuid' ELSE 'uuid?' END FROM pg_attribute a
                     WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND a.atttypid = 'uuid'::regtype AND NOT a.attisdropped),
                   c.relrowsecurity, c.relforcerowsecurity, p.qual, p.with_check
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_policies p ON p.schemaname = n.nspname AND p.tablename = c.relname AND p.policyname = 'tenant_isolation'
            WHERE c.relkind IN ('r', 'p') AND c.relname <> '__ef_migrations_history' AND NOT (n.nspname = ANY(@system))
            ORDER BY 1, 2
            """, connection);
        command.Parameters.AddWithValue("system", SystemSchemas);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var tables = new List<TenantTable>();
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            tables.Add(new TenantTable(reader.GetString(0), reader.GetString(1))
            {
                TenantColumn = TextAt(reader, 2),
                RlsEnabled = reader.GetBoolean(3),
                RlsForced = reader.GetBoolean(4),
                Using = TextAt(reader, 5),
                WithCheck = TextAt(reader, 6),
            });
        }

        return tables;
    }

    private static string? TextAt(NpgsqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
}
