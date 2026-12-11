using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.TenantIsolationTests;

/// <summary>A company's data export (US-P3-OPS-04, ADR-0050): complete, and only its own.</summary>
public sealed partial class TenantIsolationSuite
{
    [Fact]
    [Trait("Story", "US-P3-OPS-04")]
    [Trait("TestCase", "TC-P3-OPS-001")]
    public async Task Every_tenant_table_and_column_is_exported_or_left_out_on_purpose()
    {
        var database = await ColumnsOfTenantTablesAsync();
        var exported = ExportManifest.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal);

        database.Keys.Where(name => !exported.ContainsKey(name) && !ExportManifest.LeftOutTables.ContainsKey(name)).Should()
            .BeEmpty("each table with a company's data is in ExportManifest, or left out with its reason");
        foreach (var table in exported.Values)
        {
            var listed = $"{table.Columns} {table.LeftOut}".Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var actual = database.GetValueOrDefault(table.Name) ?? await ColumnsOfAsync(table.Name);
            listed.Should().BeEquivalentTo(actual.Where(c => c != "tenant_id"), $"every column of {table.Name} is exported or left out by name");
        }

        var catalog = host.Services.GetRequiredService<AuthorizationCatalog>();
        ExportManifest.Restricted.Values.SelectMany(fields => fields).Should().BeSubsetOf(catalog.SensitiveFields.Select(f => f.Code));
    }

    [Fact]
    [Trait("Story", "US-P3-OPS-04")]
    [Trait("TestCase", "TC-P3-OPS-001")]
    public async Task An_export_holds_every_row_of_its_company_and_none_of_anothers()
    {
        var mine = await ReadExportAsync(host.A.Id);
        var theirs = await ReadExportAsync(host.B.Id);

        foreach (var table in ExportManifest.Tables)
        {
            var rows = await CountAsync($"SELECT count(*) FROM {Quoted(table.Name)} WHERE \"{table.TenantColumn}\" = '{host.A.Id}'");
            mine.Single(f => f.Table == table.Name).Rows.Should().Be((int)rows, table.Name);
        }

        mine.Count(f => f.Rows > 0).Should().BeGreaterThan(20, "the seeded company has data in many tables");
        Text(mine).Should().Contain("Alphasite").And.NotContain(host.B.Id.ToString());
        Text(theirs).Should().NotContain(host.A.Id.ToString()).And.NotContain("Alphasite");
    }

    [Fact]
    [Trait("Story", "US-P3-OPS-04")]
    [Trait("TestCase", "TC-P3-OPS-003")]
    public async Task An_export_is_prepared_downloaded_by_its_company_alone_and_gone_after_seven_days()
    {
        var admin = Administrator(IsolationHost.AdminSubjectOfA, host.A.Id);
        using var requested = await SendAsync("POST", "/api/v1/tenancy/exports", admin);
        using var again = await SendAsync("POST", "/api/v1/tenancy/exports", admin);
        requested.StatusCode.Should().Be(HttpStatusCode.Accepted, await requested.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var id = (await requested.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();

        await host.Services.GetRequiredService<OutboxDispatcher<TenancyDbContext>>().DispatchPendingAsync(int.MaxValue, TestContext.Current.CancellationToken);

        var file = $"/api/v1/tenancy/exports/{id}/file";
        using var mine = await SendAsync("GET", file, admin);
        using var theirs = await SendAsync("GET", file, RecentAttacker());
        mine.StatusCode.Should().Be(HttpStatusCode.OK);
        theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var zip = new ZipArchive(await mine.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        zip.Entries.Select(e => e.FullName).Should().Contain(["manifest.csv", "tables/assets.assets.csv", "tables/audit.ledger_entries.csv"]);
        zip.Entries.Should().HaveCount(ExportManifest.Tables.Count + 1);

        await host.Services.GetRequiredService<DeleteExpiredExports>().RunAtAsync(DateTimeOffset.UtcNow.AddDays(8), TestContext.Current.CancellationToken);

        using var late = await SendAsync("GET", file, admin);
        late.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CountAsync($"SELECT count(DISTINCT event_type) FROM audit.ledger_entries WHERE tenant_id = '{host.A.Id}' AND event_type LIKE 'tenancy.export%'"))
            .Should().Be(4, "asked, ready, downloaded and deleted are all in the ledger");
    }

    private static string Administrator(string subject, Guid tenant) =>
        TestTokens.Create(subject,
        [
            (TenantResolutionMiddleware.TenantClaim, tenant.ToString()),
            (PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
            .. TestTokens.SecondFactor,
        ]);

    private async Task<IReadOnlyList<ExportCsv>> ReadExportAsync(Guid company)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company));
        return await scope.ServiceProvider.GetRequiredService<ITenantDataReader>()
            .ReadAsync(new TenantId(company), ExportManifest.Tables, TestContext.Current.CancellationToken);
    }

    private static string Text(IReadOnlyList<ExportCsv> files) => string.Concat(files.Select(f => Encoding.UTF8.GetString(f.ToBytes())));

    private static string Quoted(string table) => $"\"{table.Replace(".", "\".\"", StringComparison.Ordinal)}\"";

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Every table under forced row-level security: where a company's data is.</summary>
    private Task<Dictionary<string, List<string>>> ColumnsOfTenantTablesAsync() => ColumnsAsync("c.relforcerowsecurity");

    private async Task<List<string>> ColumnsOfAsync(string table) =>
        (await ColumnsAsync($"n.nspname || '.' || c.relname = '{table}'"))[table];

    private async Task<Dictionary<string, List<string>>> ColumnsAsync(string where)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT n.nspname || '.' || c.relname, a.attname
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            WHERE c.relkind IN ('r','p') AND NOT c.relispartition AND {where}
              AND c.relname NOT IN ('outbox_messages','processed_messages')
            """, connection);
        var tables = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            if (!tables.TryGetValue(reader.GetString(0), out var columns))
            {
                tables[reader.GetString(0)] = columns = [];
            }

            columns.Add(reader.GetString(1));
        }

        return tables;
    }
}
