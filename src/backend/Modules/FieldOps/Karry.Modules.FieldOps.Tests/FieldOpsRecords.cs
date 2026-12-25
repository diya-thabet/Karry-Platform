using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Who ran which machine on which site.</summary>
internal sealed record EntryActors(Guid Site, Guid Asset, Guid Person);

/// <summary>
/// A stored version of a shift entry, on an hour meter: the first version, still open, in the day shift of 9 November 2026
/// unless said otherwise.
/// </summary>
internal sealed record StoredEntry(EntryActors Who, Guid Root, string Start)
{
    public int Version { get; init; } = 1;

    /// <summary>The value it ended at; none while it is open.</summary>
    public string? End { get; init; }

    public string[] Flags { get; init; } = [];

    public string ShiftCode { get; init; } = "D";

    public DateOnly ShiftDate { get; init; } = new(2026, 11, 9);
}

/// <summary>Records written as the handlers write them (the handlers are tested on their own), by the database's owner.</summary>
internal static class FieldOpsRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task InsertAsync(this FieldOpsHost host, Guid tenant, StoredEntry entry)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO fieldops.shift_entries (tenant_id, root_id, version, status, site_id, asset_id, meter_id, meter_kind, operator_id, segment_no,
                shift_date, shift_code, shift_starts_at, shift_ends_at, started_at, start_value, fuel_start_percent, start_photo,
                ended_at, end_value, fuel_end_percent, end_photo, stoppages, estimated, flags, envelope_id, command_id, device_id, received_at)
            VALUES ($1, $2, $3, $4, $5, $6, gen_random_uuid(), 'hours', $7, 1,
                $15, $8, '2026-11-09T06:00:00Z', '2026-11-09T14:00:00Z', '2026-11-09T06:05:00Z', $9::numeric, 80, 'sha256:' || repeat('a', 64),
                $10, $11::numeric, $12, $13, '[]', false, $14, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), now())
            """, connection);
        insert.Parameters.AddWithValue(tenant);
        insert.Parameters.AddWithValue(entry.Root);
        insert.Parameters.AddWithValue(entry.Version);
        insert.Parameters.AddWithValue(entry.End is null ? "Open" : "Closed");
        insert.Parameters.AddWithValue(entry.Who.Site);
        insert.Parameters.AddWithValue(entry.Who.Asset);
        insert.Parameters.AddWithValue(entry.Who.Person);
        insert.Parameters.AddWithValue(entry.ShiftCode);
        insert.Parameters.AddWithValue(entry.Start);
        insert.Parameters.AddWithValue(entry.End is null ? DBNull.Value : new DateTimeOffset(2026, 11, 9, 14, 0, 0, TimeSpan.Zero));
        insert.Parameters.AddWithValue(entry.End is null ? DBNull.Value : entry.End);
        insert.Parameters.AddWithValue(entry.End is null ? DBNull.Value : 30);
        insert.Parameters.AddWithValue(entry.End is null ? DBNull.Value : "sha256:" + new string('b', 64));
        insert.Parameters.AddWithValue(entry.Flags);
        insert.Parameters.AddWithValue(entry.ShiftDate);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>A hold as a critical Not OK opens it.</summary>
    public static async Task<(Guid Hold, Guid Asset)> HoldAsync(this FieldOpsHost host, Guid tenant, Guid site)
    {
        var (hold, asset) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO fieldops.safety_holds (id, tenant_id, asset_id, site_id, submission_id, items, opened_at, opened_by) "
            + "VALUES (@id, @tenant, @asset, @site, @submission, ARRAY['brakes'], now(), @operator)", connection);
        command.Parameters.AddWithValue("id", hold);
        command.Parameters.AddWithValue("tenant", tenant);
        command.Parameters.AddWithValue("asset", asset);
        command.Parameters.AddWithValue("site", site);
        command.Parameters.AddWithValue("submission", Guid.CreateVersion7());
        command.Parameters.AddWithValue("operator", Guid.CreateVersion7());
        await command.ExecuteNonQueryAsync(Ct);
        return (hold, asset);
    }
}
