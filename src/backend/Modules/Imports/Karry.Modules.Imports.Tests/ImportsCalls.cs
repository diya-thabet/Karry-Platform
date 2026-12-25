using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Karry.Modules.Imports.Application;
using Karry.Testing;

namespace Karry.Modules.Imports.Tests;

/// <summary>A file of a kind sent by a person of a company.</summary>
internal sealed record Upload(Guid Tenant, string Kind, byte[] File)
{
    public string FileName { get; init; } = "sondes.xlsx";

    public string Subject { get; init; } = "admin-1";
}

/// <summary>What the suite asks of the host: companies, uploads, and answers read.</summary>
internal static class ImportsCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<HttpResponseMessage> UploadAsync(this ImportsHost host, Upload upload)
    {
        using var file = new ByteArrayContent(upload.File);
        file.Headers.ContentType = new MediaTypeHeaderValue(ImportFiles.ContentType);
        var call = ApiCall.Post($"/api/v1/imports?kind={upload.Kind}&fileName={Uri.EscapeDataString(upload.FileName)}", file);
        return await host.Client.SendAsync(call with { Token = TestTokens.ForTenant(upload.Tenant, upload.Subject) }, Ct);
    }

    public static Task<HttpResponseMessage> PostAsync(this ImportsHost host, string path, Guid tenant) =>
        host.Client.SendAsync(ApiCall.Post(path) with { Token = TestTokens.ForTenant(tenant, "admin-1") }, Ct);

    public static Task<HttpResponseMessage> GetAsync(this ImportsHost host, string path, Guid tenant) =>
        host.Client.SendAsync(ApiCall.Get(path) with { Token = TestTokens.ForTenant(tenant, "admin-1") }, Ct);

    public static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using (response)
        {
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
            return await response.JsonAsync(Ct);
        }
    }

    public static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage response)
    {
        using (response)
        {
            return (response.StatusCode, (await response.JsonAsync(Ct)).GetProperty("code").GetString());
        }
    }

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this ImportsHost host)
    {
        var slug = $"i-{Guid.NewGuid():N}"[..20];
        using var response = await host.Client.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.JsonAsync(Ct)).GetProperty("id").GetGuid();
    }
}
