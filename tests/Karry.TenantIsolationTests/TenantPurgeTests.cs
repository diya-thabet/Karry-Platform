using System.Globalization;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Host;
using Karry.Modules.Identity.Application;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.TenantIsolationTests;

/// <summary>
/// US-P3-GRW-01 AC2 (TC-P3-GRW-002): erasing an expired demo company, over the two companies of the isolation suite,
/// which hold data in every module. Its own database: the company erased here is the other tests' victim.
/// </summary>
public sealed class TenantPurgeTests(IsolationHost host) : IClassFixture<IsolationHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyAnExpiredDemoIsErasedEntirelyAndTheOtherCompanyKeepsEverything()
    {
        var purge = new DemoTenantPurge(host.Database.Owner, TimeProvider.System);
        var a = new Company(host.Database.Owner, host.A.Id);
        var b = new Company(host.Database.Owner, host.B.Id);
        var before = await a.RowsAsync();
        var others = await b.RowsAsync();
        Assert.True(before.Count > 40, $"The company to erase should hold data in most modules, not {before.Count} columns.");

        // A real company, then a demo still running: both refused, nothing touched.
        Assert.False(await purge.PurgeAsync(host.A.Id, Ct));
        await a.ExpireDemoAsync(DateTimeOffset.UtcNow.AddDays(1));
        Assert.False(await purge.PurgeAsync(host.A.Id, Ct));
        Assert.Empty(await purge.ExpiredAsync(Ct));
        Assert.Equal(before, await a.RowsAsync());

        await a.ExpireDemoAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal([host.A.Id], await purge.ExpiredAsync(Ct));
        var accounts = new ClosedAccounts();
        await using var server = host.With(services => services.AddSingleton<IIdentityProvider>(accounts));
        var files = (InMemoryObjectStore)server.Services.GetRequiredService<IObjectStore>();
        var export = await StoreExportFileAsync(server.Services, a);
        await DemoPurge.RunAsync(server.Services, host.Database.Owner, Ct); // the `purge-demos` command

        Assert.DoesNotContain(export, files.Objects.Keys);
        Assert.Contains(IsolationHost.AdminSubjectOfA, accounts.Closed);
        Assert.DoesNotContain(IsolationHost.AttackerSubject, accounts.Closed); // the other company's administrator
        Assert.Empty(await a.RowsAsync());
        Assert.Equal(others, await b.RowsAsync());
        Assert.Equal(0, await a.ScalarAsync("SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgenabled = 'D'")); // append-only again
        Assert.False(await purge.PurgeAsync(host.A.Id, Ct));
    }

    /// <summary>Makes A's seeded export a finished one with its file in storage; the file's key.</summary>
    private async Task<string> StoreExportFileAsync(IServiceProvider services, Company company)
    {
        await company.ScalarAsync("UPDATE tenancy.exports SET ready_at = now(), file_deleted_at = NULL WHERE id = @export", ("export", host.AExport));
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company.Id));
        var export = await scope.ServiceProvider.GetRequiredService<ITenantExportStore>().FindAsync(new TenantExportId(host.AExport), Ct);
        var key = ExportFiles.Key(export!);
        await scope.ServiceProvider.GetRequiredService<IObjectStore>().PutAsync(key, [1, 2, 3], "application/zip", Ct);
        return key;
    }

    /// <summary>One company's data, read and changed as the schema owner scoped to it.</summary>
    private sealed record Company(string Owner, Guid Id)
    {
        public async Task ExpireDemoAsync(DateTimeOffset at) =>
            await ScalarAsync("UPDATE tenancy.tenants SET demo_expires_at = @at WHERE id = @company", ("at", at));

        /// <summary>
        /// How many rows name the company, for every uuid column of the database that does (not only <c>tenant_id</c>):
        /// what a purge leaves behind would show here.
        /// </summary>
        public async Task<SortedDictionary<string, long>> RowsAsync()
        {
            var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (var column in await UuidColumnsAsync())
            {
                var count = await ScalarAsync($"SELECT count(*) FROM {column.Table} WHERE {column.Name} = @company");
                if (count > 0)
                {
                    rows[$"{column.Table}.{column.Name}"] = count;
                }
            }

            return rows;
        }

        public async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] values)
        {
            await using var connection = await OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection); // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
            command.Parameters.AddWithValue("company", Id);
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return Convert.ToInt64(await command.ExecuteScalarAsync(Ct) ?? 0L, CultureInfo.InvariantCulture);
        }

        private async Task<List<Column>> UuidColumnsAsync()
        {
            await using var connection = await OpenAsync();
            await using var command = new NpgsqlCommand(
                """
                SELECT format('%I.%I', c.table_schema, c.table_name), format('%I', c.column_name)
                FROM information_schema.columns c
                JOIN information_schema.tables t USING (table_schema, table_name)
                WHERE c.data_type = 'uuid' AND t.table_type = 'BASE TABLE' AND left(c.table_schema, 1) <> '_' AND c.table_schema NOT IN ('pg_catalog', 'information_schema')
                """,
                connection);
            var columns = new List<Column>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                columns.Add(new Column(reader.GetString(0), reader.GetString(1)));
            }

            return columns;
        }

        private async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(Owner);
            await connection.OpenAsync(Ct);
            await using var scope = new NpgsqlCommand("SELECT set_config('app.tenant_id', @company, false)", connection);
            scope.Parameters.AddWithValue("company", Id.ToString("D", CultureInfo.InvariantCulture));
            await scope.ExecuteNonQueryAsync(Ct);
            return connection;
        }
    }

    private sealed record Column(string Table, string Name);

    /// <summary>Records which sign-in accounts were closed; nothing else is asked of it.</summary>
    private sealed class ClosedAccounts : IIdentityProvider
    {
        public List<string> Closed { get; } = [];

        public Task DisableAndSignOutAsync(string subject, CancellationToken cancellationToken)
        {
            Closed.Add(subject);
            return Task.CompletedTask;
        }

        public Task<Result<string>> CreateAccountAsync(NewAccount account, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> ActivateAsync(string subject, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetMfaRequiredAsync(string subject, bool required, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SignOutAsync(string subject, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task EnsureTenantAsync(TenantId tenant, string slug, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
