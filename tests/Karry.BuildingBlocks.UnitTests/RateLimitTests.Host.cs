using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Karry.BuildingBlocks.UnitTests;

/// <summary>The host the limits are tested on: a public page, a person's, a tablet's and a health probe.</summary>
public sealed partial class RateLimitTests
{
    private sealed class Host(WebApplication app, HttpClient client, Devices devices) : IAsyncDisposable
    {
        public static async Task<Host> StartAsync(params (string Key, string Value)[] limits) => await StartAsync(true, limits);

        public static async Task<Host> StartAsync(bool withLimits, params (string Key, string Value)[] limits)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" }); // the default, Production, refuses the limits off
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(limits.Select(l => new KeyValuePair<string, string?>(l.Key.Contains(':', StringComparison.Ordinal) ? l.Key : $"{RateLimitOptions.Section}:{l.Key}", l.Value)));
            builder.Services.AddKarryApiConventions();
            builder.Services.AddKarryTenancy(builder.Configuration);
            builder.Services.AddKarryReverseProxy(builder.Configuration);
            if (withLimits)
            {
                builder.Services.AddKarryRateLimits(builder.Configuration, builder.Environment);
            }

            builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = null;
                options.TokenValidationParameters = new TokenValidationParameters { ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = SharedKey };
            });
            var devices = new Devices();
            builder.Services.AddSingleton<IDeviceDirectory>(devices);
            var app = builder.Build();

            // The test server has no socket: the caller's address comes from a test header.
            app.Use((context, next) =>
            {
                if (context.Request.Headers.TryGetValue(AddressHeader, out var address))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                }

                return next(context);
            });
            app.UseKarryReverseProxy();
            app.UseKarryApiConventions();
            app.UseKarryTenancy();
            app.MapGet("/health/live", () => "up").AllowAnonymous();
            app.MapGet("/public", () => "branding").AllowAnonymous();
            app.MapGet("/me", (ClaimsPrincipal user) => user.FindFirst("sub")?.Value).RequireAuthorization();
            app.MapGet("/device", (ClaimsPrincipal user) => user.FindFirst(DeviceAuthenticationHandler.DeviceIdClaim)?.Value).RequireDevice();
            await app.StartAsync();
            return new Host(app, app.GetTestClient(), devices);
        }

        public HostTablet Tablet(Guid tenant)
        {
            var tablet = new HostTablet(Guid.CreateVersion7(), tenant, ECDsa.Create(ECCurve.NamedCurves.nistP256));
            devices.Add(tablet);
            return tablet;
        }

        public async Task<HttpResponseMessage> GetAsync(string path, Caller? from = null)
        {
            var caller = from ?? new Caller();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.Add(AddressHeader, caller.Address);
            if (caller.ForwardedFor is { } forwardedFor)
            {
                request.Headers.Add("X-Forwarded-For", forwardedFor);
            }

            if (caller.Bearer is { } bearer)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }
            else if (caller.Device is { } device)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(DeviceAuthenticationHandler.SchemeName, device);
            }

            return await client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    /// <summary>Who calls, and from where.</summary>
    private sealed record Caller
    {
        public string Address { get; init; } = "192.0.2.1";

        public string? Bearer { get; init; }

        public string? Device { get; init; }

        public string? ForwardedFor { get; init; }
    }

    private sealed record HostTablet(Guid Id, Guid Tenant, ECDsa Key)
    {
        /// <summary>Signs a <c>GET /device</c>.</summary>
        public string Sign()
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header = Part(new { alg = "ES256", typ = "karry-device+jwt", kid = Id.ToString("D") });
            var payload = Part(new { tid = Tenant.ToString("D"), iat = now, exp = now + 60, jti = Guid.NewGuid().ToString("N"), htm = "GET", htu = "/device" });
            var signature = Key.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return $"{header}.{payload}.{Base64Url.EncodeToString(signature)}";
        }

        private static string Part(object value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
    }

    private sealed class Devices : IDeviceDirectory
    {
        private readonly Dictionary<Guid, DeviceKey> keys = [];

        public void Add(HostTablet tablet)
        {
            keys[tablet.Id] = new DeviceKey(tablet.Id, Guid.CreateVersion7(), tablet.Key.ExportParameters(false).Q, Revoked: false);
        }

        public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) => Task.FromResult(keys.GetValueOrDefault(deviceId));

        public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Karry.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
