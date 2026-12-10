using System.Net.Http.Headers;
using System.Text;
using Karry.BuildingBlocks.Idempotency;
using Npgsql;

namespace Karry.TenantIsolationTests;

/// <summary>Sending an attack, reading what came back and counting what tenant A still has.</summary>
public sealed partial class TenantIsolationSuite
{
    /// <summary>The body as text; a workbook (a zip) is unpacked so the marker check sees its cells and lists.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("\"traceId\":\"[0-9a-f-]*\"")]
    private static partial System.Text.RegularExpressions.Regex TraceId();

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        if (bytes is not [0x50, 0x4B, ..])
        {
            // A problem's trace ID is random hex: it can contain a short numeric marker (14243) by chance; it is never data.
            return TraceId().Replace(System.Text.Encoding.UTF8.GetString(bytes), "\"traceId\":\"\"");
        }

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
        var text = new System.Text.StringBuilder();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        }

        return text.ToString();
    }

    /// <summary>The photo and evidence routes take an image, not JSON.</summary>
    private static bool IsImageUpload(HttpRequestMessage request) =>
        request.Method == HttpMethod.Put ? RouteOf(request).EndsWith("/photo", StringComparison.Ordinal)
            : request.Method == HttpMethod.Post && RouteOf(request).EndsWith("/evidence", StringComparison.Ordinal);

    private static string RouteOf(HttpRequestMessage request) => request.RequestUri!.OriginalString;

    private async Task<HttpResponseMessage> SendAsync(string method, string path, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        if (IsImageUpload(request))
        {
            // A real image, so only the asset check can refuse it (the photo routes accept images, not JSON).
            request.Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        }
        else if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = new StringContent($$"""{"tenantId":"{{host.A.Id}}"}""", Encoding.UTF8, "application/json");
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Rows of tenant A in every table that has a tenant_id column (read as administrator, past RLS).</summary>
    private async Task<IReadOnlyList<string>> TenantRowCountsAsync()
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            """
            SELECT format('%I.%I', table_schema, table_name) FROM information_schema.columns
            WHERE column_name = 'tenant_id' AND data_type = 'uuid'
              AND table_schema NOT IN ('pg_catalog', 'information_schema') AND table_schema NOT LIKE '\_timescaledb%'
            ORDER BY 1
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var counts = new List<string>();
        foreach (var table in tables)
        {
            // Table names come from the catalog, quoted by format(%I).
            await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE tenant_id = @tenant", connection);
            count.Parameters.AddWithValue("tenant", host.A.Id);
            counts.Add($"{table}={await count.ExecuteScalarAsync(TestContext.Current.CancellationToken)}");
        }

        return counts;
    }
}
