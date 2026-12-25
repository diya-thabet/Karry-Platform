using static Karry.Modules.Imports.Tests.ImportsCalls;

namespace Karry.Modules.Imports.Tests;

/// <summary>Reads the report and the preview of an import.</summary>
internal static class ImportsReports
{
    /// <summary>The codes of the problems of the file itself, once it is validated.</summary>
    public static async Task<IReadOnlyList<string?>> FileIssues(this ImportsHost host, Guid id, Guid tenant)
    {
        var job = await Json(await host.GetAsync($"/api/v1/imports/{id}", tenant));
        job.GetProperty("status").GetString().Should().Be("validated");
        var issues = await Json(await host.GetAsync($"/api/v1/imports/{id}/issues", tenant));
        return [.. issues.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("row").GetInt32() == 0).Select(i => i.GetProperty("code").GetString())];
    }

    /// <summary>The preview.</summary>
    public static async Task<IReadOnlyList<(int Row, string? Key, string? Action)>> Rows(this ImportsHost host, Guid id, Guid tenant)
    {
        var rows = await Json(await host.GetAsync($"/api/v1/imports/{id}/rows", tenant));
        return [.. rows.GetProperty("items").EnumerateArray().Select(r => (r.GetProperty("row").GetInt32(), r.GetProperty("key").GetString(), r.GetProperty("action").GetString()))];
    }
}
