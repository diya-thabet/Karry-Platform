using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.Testing;
using static Karry.Modules.Assets.Tests.AssetsCalls;

namespace Karry.Modules.Assets.Tests;

/// <summary>
/// The asset photo (US-P1-AST-02 AC1, ADR-0026): an image in object storage under the company's prefix, its type read
/// from the content, served only to callers who see the asset, each change in the company's ledger.
/// </summary>
[Trait("Story", "US-P1-AST-02")]
public sealed class PhotosApiTests(AssetsHost host) : IClassFixture<AssetsHost>
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 1, 2, 3];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_photo_is_stored_under_the_company_served_as_an_image_and_replaced_without_leaving_the_old_one()
    {
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));

        var set = await Json(await PutAsync(Admin(tenant), asset, Photo(Jpeg, "image/png")));
        var sha = Convert.ToHexStringLower(SHA256.HashData(Jpeg));
        set.GetProperty("photo").GetProperty("sha256").GetString().Should().Be(sha);
        set.GetProperty("photo").GetProperty("contentType").GetString().Should().Be("image/jpeg", "the type comes from the content, not from the request");
        host.Files.Objects.Keys.Should().Contain($"tenants/{tenant}/assets/{asset}/photo-{sha}");

        var served = await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo"));
        served.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        (await served.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Jpeg);
        served.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        served.Headers.ETag!.Tag.Should().Be($"\"{sha}\"");

        await PutPhotoAsync(tenant, asset, Png);
        host.Files.Objects.Keys.Where(k => k.Contains(asset.ToString(), StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().EndWith(Convert.ToHexStringLower(SHA256.HashData(Png)), "the replaced photo is removed");
        await PutPhotoAsync(tenant, asset, Png);
        (await PhotoChangesAsync(tenant)).Should().Be(2, "the same photo again changes nothing");

        (await Json(await host.AdminAsync(tenant, ApiCall.Delete($"/api/v1/assets/{asset}/photo")))).GetProperty("photo").ValueKind.Should().Be(JsonValueKind.Null);
        host.Files.Objects.Keys.Should().NotContain(k => k.Contains(asset.ToString(), StringComparison.Ordinal));
        (await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PhotoChangesAsync(tenant)).Should().Be(3);
    }

    [Fact]
    public async Task Anything_but_a_jpeg_png_or_webp_up_to_5_mb_is_refused_and_nothing_is_stored()
    {
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        var tooLarge = new byte[(5 * 1024 * 1024) + 1];
        Jpeg.CopyTo(tooLarge, 0);

        (await Error(await PutAsync(Admin(tenant), asset, Photo("<svg onload=alert(1)>"u8.ToArray(), "image/png")))).Should().Be("assets.photo_type_unsupported");
        (await Error(await PutPhotoAsync(tenant, asset, tooLarge))).Should().Be("assets.photo_too_large");
        (await Error(await PutPhotoAsync(tenant, asset, []))).Should().Be("assets.photo_type_unsupported");
        host.Files.Objects.Keys.Should().NotContain(k => k.Contains(asset.ToString(), StringComparison.Ordinal));
        (await PhotoChangesAsync(tenant)).Should().Be(0);
    }

    [Fact]
    public async Task A_photo_is_seen_only_by_those_who_see_the_asset_and_changed_by_those_who_manage_it()
    {
        var tenant = await host.ProvisionAsync();
        var nord = await host.SiteAsync(tenant, "nord");
        var onSud = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "sud")));
        await PutPhotoAsync(tenant, onSud, Jpeg);
        host.SiteOf[AssetsHost.Operator] = nord;

        (await host.SendAsync(ApiCall.Get($"/api/v1/assets/{onSud}/photo") with { Token = TestTokens.ForTenant(tenant, AssetsHost.Operator) })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.SendAsync(ApiCall.Get($"/api/v1/assets/{onSud}/photo") with { Token = TestTokens.ForTenant(await host.ProvisionAsync(), "admin-1") })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PutAsync(TestTokens.ForTenant(tenant, AssetsHost.Operator), onSud, Photo(Png))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task While_storage_is_down_photos_answer_503_with_retry_after_and_the_rest_keeps_working()
    {
        // Hardening plan H-R4. Removing a photo needs no storage until after it is saved (next test).
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        await PutPhotoAsync(tenant, asset, Jpeg);
        var ledger = await PhotoChangesAsync(tenant);

        host.Files.Down = true;
        try
        {
            foreach (var response in new[]
            {
                await PutPhotoAsync(tenant, asset, Png),
                await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo")),
            })
            {
                response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
                (await Error(response)).Should().Be("server.unavailable");
                response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(30));
            }

            (await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}"))).StatusCode.Should().Be(HttpStatusCode.OK, "only photos need the storage");
            (await host.SiteAsync(tenant, "sud")).Should().NotBeEmpty();
        }
        finally
        {
            host.Files.Down = false;
        }

        (await PhotoChangesAsync(tenant)).Should().Be(ledger, "no photo change was recorded");
        var kept = await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo"));
        (await kept.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Jpeg, "the photo from before the outage is untouched");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_change_saved_before_the_storage_stops_is_not_reported_as_failed()
    {
        // The new photo and the asset are saved; only removing the replaced object fails.
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        await PutPhotoAsync(tenant, asset, Jpeg);

        host.Files.DeletesDown = true;
        try
        {
            (await PutPhotoAsync(tenant, asset, Png)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await host.AdminAsync(tenant, ApiCall.Delete($"/api/v1/assets/{asset}/photo"))).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            host.Files.DeletesDown = false;
        }

        (await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo"))).StatusCode.Should().Be(HttpStatusCode.NotFound, "the removal was saved");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Photos_sent_at_the_same_moment_leave_exactly_the_one_the_asset_shows()
    {
        // H-C1: each upload stores its object before saving the asset. The saves that lose the race are refused (409)
        // and remove their own object, so nothing is left in storage that no asset points at.
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        var photos = Enumerable.Range(0, 6).Select(n => (byte[])[.. Jpeg, (byte)n]).ToArray();

        var puts = await Task.WhenAll(photos.Select(p => PutPhotoAsync(tenant, asset, p)));

        puts.Should().OnlyContain(p => p.StatusCode == HttpStatusCode.OK || p.StatusCode == HttpStatusCode.Conflict);
        var shown = (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}")))).GetProperty("photo").GetProperty("sha256").GetString();
        host.Files.Objects.Keys.Where(k => k.Contains(asset.ToString(), StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().EndWith(shown!, "the losers removed their own upload, the winner replaced nothing");
        (await PhotoChangesAsync(tenant)).Should().Be(puts.Count(p => p.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task The_same_photo_sent_twice_at_the_same_moment_stays_in_storage()
    {
        // Both uploads write the same key; the one refused must not remove the object the other one saved.
        var tenant = await host.ProvisionAsync();
        var asset = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));

        var puts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PutPhotoAsync(tenant, asset, Jpeg)));

        puts.Should().OnlyContain(p => p.StatusCode == HttpStatusCode.OK || p.StatusCode == HttpStatusCode.Conflict);
        var served = await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{asset}/photo"));
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Jpeg);
    }

    private Task<HttpResponseMessage> PutPhotoAsync(Guid tenant, Guid asset, byte[] content) => PutAsync(Admin(tenant), asset, Photo(content));

    private async Task<HttpResponseMessage> PutAsync(string token, Guid asset, ByteArrayContent photo)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/assets/{asset}/photo") { Content = photo };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static ByteArrayContent Photo(byte[] content, string declaredType = "image/jpeg") =>
        new(content) { Headers = { ContentType = new MediaTypeHeaderValue(declaredType) } };

    private Task<long> PhotoChangesAsync(Guid tenant) => host.LedgerCountAsync(tenant, "assets.asset_photo_changed.v1");
}
