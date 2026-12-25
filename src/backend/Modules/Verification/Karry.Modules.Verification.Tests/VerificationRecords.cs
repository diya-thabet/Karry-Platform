using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Verification.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Verification.Tests;

/// <summary>What the suites do beside the API: records submitted by another module, a company's scope, and the database.</summary>
internal static class VerificationRecords
{
    public const string Hash = "sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";

    public static readonly DateTimeOffset Morning = new(2026, 11, 23, 6, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Version 2 of a new shift entry covering an 8-hour morning, with these flags.</summary>
    public static ReviewSubmission Entry(params string[] flags) =>
        new(ReviewRecordTypes.ShiftEntry, Guid.CreateVersion7(), 2, Hash, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Morning,
            Morning.AddHours(8), flags);

    /// <summary>The entry, covering the 8 hours from <paramref name="start"/>.</summary>
    public static ReviewSubmission From(this ReviewSubmission entry, DateTimeOffset start) => entry with { CoveredFrom = start, CoveredTo = start.AddHours(8) };

    /// <summary>A scope of the host acting for the company.</summary>
    public static AsyncServiceScope ScopeOf(this VerificationHost host, Guid tenant)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return scope;
    }

    /// <summary>A module submitting a version in its own transaction, as FieldOps does when an entry ends (ADR-0037 §1); its record.</summary>
    public static async Task<Guid> SubmitAsync(this VerificationHost host, Guid tenant, ReviewSubmission submission)
    {
        await using var scope = host.ScopeOf(tenant);
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IReviewIntake>().SubmitAsync(connection, transaction, submission, Ct);
        await transaction.CommitAsync(Ct);
        // UUIDv7 IDs minted in the same millisecond have no order: the next item gets a later millisecond.
        await Task.Delay(2, Ct);
        return submission.RecordId;
    }

    /// <summary>The first column of every row, as text.</summary>
    public static async Task<List<string>> RowsAsync(this VerificationHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    public static async Task ExecuteAsync(this VerificationHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Runs SQL as the application's role in the tenant, as the app would.</summary>
    public static async Task ExecuteAsAppAsync(this VerificationHost host, Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }
}
