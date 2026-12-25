using System.Text.Json;

namespace Karry.Testing;

/// <summary>What the API says of an import before it is committed: its issues and its preview.</summary>
public static class ImportReports
{
    /// <summary>The issues of a severity (first 200), as (row, cell, code).</summary>
    public static async Task<IReadOnlyList<(int Row, string? Cell, string? Code)>> IssuesAsync(this ImportDriver imports, TenantImport job, string severity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imports);
        var page = await imports.PageAsync(job, $"issues?severity={severity}&limit=200", cancellationToken).ConfigureAwait(false);
        return [.. page.Select(i => (i.GetProperty("row").GetInt32(), i.GetProperty("cell").GetString(), i.GetProperty("code").GetString()))];
    }

    /// <summary>The preview (first 200 rows), as (key, action).</summary>
    public static async Task<IReadOnlyList<(string? Key, string? Action)>> PreviewAsync(this ImportDriver imports, TenantImport job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imports);
        var page = await imports.PageAsync(job, $"rows?limit=200", cancellationToken).ConfigureAwait(false);
        return [.. page.Select(r => (r.GetProperty("key").GetString(), r.GetProperty("action").GetString()))];
    }

    private static async Task<IReadOnlyList<JsonElement>> PageAsync(this ImportDriver imports, TenantImport job, string list, CancellationToken cancellationToken) =>
        [.. (await imports.ReadAsync(imports.As(job.Tenant, ApiCall.Get($"{job.Path}/{list}")), cancellationToken).ConfigureAwait(false)).GetProperty("items").EnumerateArray()];
}
