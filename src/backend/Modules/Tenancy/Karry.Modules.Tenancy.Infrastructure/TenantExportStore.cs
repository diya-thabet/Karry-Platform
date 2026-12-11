using System.Data;
using System.Data.Common;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Tenancy.Infrastructure;

internal sealed class TenantExportStore(TenancyDbContext db) : ITenantExportStore
{
    public void Add(TenantExport export) => db.Exports.Add(export);

    public Task<TenantExport?> FindAsync(TenantExportId id, CancellationToken cancellationToken) =>
        db.Exports.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<IReadOnlyList<TenantExport>> RecentAsync(int take, CancellationToken cancellationToken) =>
        await db.Exports.OrderByDescending(e => e.RequestedAt).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<TenantExport>> ExpiredAsync(DateTimeOffset now, int take, CancellationToken cancellationToken) =>
        await db.Exports.Where(e => e.FileDeletedAt == null && e.ExpiresAt <= now).OrderBy(e => e.ExpiresAt).Take(take)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}

/// <summary>
/// Reads each table of the manifest in one repeatable-read transaction, so the files agree with each other, on a
/// connection of its own (the job already runs in the outbox's transaction). Row-level security applies, and each query
/// also names the company, so neither alone keeps another company's rows out. Names come from the manifest in code,
/// never from a request.
/// </summary>
internal sealed class TenantDataReader(IServiceScopeFactory scopes) : ITenantDataReader
{
    private static readonly HashSet<string> Shapes = new(StringComparer.Ordinal) { "location", "boundary" };

    public async Task<IReadOnlyList<ExportCsv>> ReadAsync(TenantId tenant, IReadOnlyList<ExportedTable> tables, CancellationToken cancellationToken)
    {
        await using var own = scopes.CreateAsyncScope();
        var db = own.ServiceProvider.GetRequiredService<TenancyDbContext>();
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = db.Database.GetDbConnection();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
            await using (var scope = Command(transaction, TenantCommandInterceptor.SetLocalStatement(tenant.Value)))
            {
                await scope.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var files = new List<ExportCsv>(tables.Count);
            foreach (var table in tables)
            {
                files.Add(await ReadAsync(transaction, tenant, table, cancellationToken).ConfigureAwait(false));
            }

            return files;
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task<ExportCsv> ReadAsync(DbTransaction transaction, TenantId tenant, ExportedTable table, CancellationToken cancellationToken)
    {
        var columns = table.Columns.Split(' ');
        var select = string.Join(", ", columns.Select(c => Shapes.Contains(c) ? $"ST_AsText(\"{c}\") AS \"{c}\"" : $"\"{c}\""));
        var parts = table.Name.Split('.');
        var order = string.Join(", ", Enumerable.Range(1, Math.Min(columns.Length, 2)));
        await using var command = Command(
            transaction, $"SELECT {select} FROM \"{parts[0]}\".\"{parts[1]}\" WHERE \"{table.TenantColumn}\" = @company ORDER BY {order}");
        var company = command.CreateParameter();
        (company.ParameterName, company.Value) = ("company", tenant.Value);
        command.Parameters.Add(company);

        var file = new ExportCsv(table.Name);
        file.Header(columns);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new object[columns.Length];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            reader.GetValues(values);
            file.Row(values);
        }

        return file;
    }

#pragma warning disable CA2100 // Table and column names come from the manifest in code; values are parameters.
    private static DbCommand Command(DbTransaction transaction, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql; // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        return command;
    }
#pragma warning restore CA2100
}
