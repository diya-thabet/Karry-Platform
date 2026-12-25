using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Assets.Application;
using Karry.Modules.Assets.Domain;
using Karry.Testing;
using static Karry.Modules.Assets.Tests.AssetsCalls;

namespace Karry.Modules.Assets.Tests;

/// <summary>A meter of a company's machine, as a caller addresses it.</summary>
internal sealed record Counter(Guid Company, Guid Machine, Guid Id)
{
    public string Path => $"/api/v1/assets/{Machine}/meters/{Id}";
}

/// <summary>What the suites do with a meter, as the company's administrator.</summary>
internal static class MeterCalls
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> RecordAsync(this AssetsHost host, Counter meter, ReadingInput reading) =>
        host.AdminAsync(meter.Company, ApiCall.Post($"{meter.Path}/readings", reading));

    /// <summary>The machine's first meter.</summary>
    public static async Task<Counter> MeterAsync(this AssetsHost host, Guid tenant, Guid asset) =>
        new(tenant, asset, (await Items(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/meters"))))[0].GetProperty("id").GetGuid());

    /// <summary>Records an event whose photos are in storage.</summary>
    public static async Task<HttpResponseMessage> RecordEventAsync(this AssetsHost host, Counter meter, object body)
    {
        await StorePhotosAsync(host, meter, body);
        return await host.ReportAsync(meter, body);
    }

    public static Task<HttpResponseMessage> ReportAsync(this AssetsHost host, Counter meter, object body) =>
        host.AdminAsync(meter.Company, ApiCall.Post($"{meter.Path}/events", body));

    /// <summary>Puts the photos an event names, when it names any that could exist, under its meter.</summary>
    private static async Task StorePhotosAsync(AssetsHost host, Counter meter, object body)
    {
        if (JsonNode.Parse(JsonSerializer.Serialize(body))?["photos"] is not JsonArray photos)
        {
            return;
        }

        foreach (var photo in photos.Select(p => p?.GetValueKind() == JsonValueKind.String ? p.GetValue<string>() : null).OfType<string>().Where(MeterRules.IsPhotoReference))
        {
            await host.Files.PutAsync($"tenants/{meter.Company:D}/assets/meters/{meter.Id:D}/evidence-{photo["sha256:".Length..]}", Png, "image/png", Ct);
        }
    }

    public static async Task<HttpResponseMessage> UploadPhotoAsync(this AssetsHost host, Counter meter, byte[] content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{meter.Path}/evidence") { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Admin(meter.Company));
        return await host.Client.SendAsync(request, Ct);
    }
}
