using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Karry.BuildingBlocks.UnitTests;

/// <summary>
/// Request limits (threat T-12, hardening plan H-A1–H-A3): a tablet, a person, a company or an IP address past its
/// limit gets <c>429 request.rate_limited</c> with <c>Retry-After</c>, and nobody else is slowed down.
/// </summary>
[Trait("Story", "P1.18a")]
public sealed partial class RateLimitTests
{
    private const string Issuer = "https://auth.karry.test/realms/karry";
    private const string Audience = "karry-api";
    private const string AddressHeader = "X-Test-Address";
    private static readonly Guid TenantA = Guid.Parse("01970000-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("01970000-0000-7000-8000-00000000000b");
    private static readonly RsaSecurityKey SharedKey = new(RSA.Create(2048)) { KeyId = "issuer" };

    [Fact]
    public async Task A_person_past_the_limit_is_refused_with_retry_after_and_a_colleague_is_not()
    {
        await using var host = await Host.StartAsync(("PerPersonPerMinute", "3"));
        var alice = Person("alice", TenantA);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Bearer = alice })).StatusCode);
        }

        using var refused = await host.GetAsync("/me", new Caller { Bearer = alice });
        await AssertRateLimitedAsync(refused);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Bearer = Person("bob", TenantA) })).StatusCode);
    }

    [Fact]
    public async Task One_company_past_its_limit_does_not_slow_down_another()
    {
        await using var host = await Host.StartAsync(("PerPersonPerMinute", "3"), ("PerTenantPerMinute", "5"));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Bearer = Person("alice", TenantA) })).StatusCode);
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Bearer = Person("bob", TenantA) })).StatusCode);
        }

        // Bob is under his own limit, but company A has used its five.
        await AssertRateLimitedAsync(await host.GetAsync("/me", new Caller { Bearer = Person("bob", TenantA) }));
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Bearer = Person("carol", TenantB) })).StatusCode);
    }

    [Fact]
    public async Task A_flooding_tablet_is_refused_and_the_other_tablets_keep_syncing()
    {
        await using var host = await Host.StartAsync(("PerDevicePerMinute", "3"));
        var flooding = host.Tablet(TenantA);
        var other = host.Tablet(TenantA);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/device", new Caller { Device = flooding.Sign() })).StatusCode);
        }

        await AssertRateLimitedAsync(await host.GetAsync("/device", new Caller { Device = flooding.Sign() }));
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/device", new Caller { Device = other.Sign() })).StatusCode);
    }

    [Fact]
    public async Task Forged_assertions_naming_a_real_tablet_do_not_use_up_its_limit()
    {
        // The tablet's limit is counted only once its signature checked: a stranger who knows its ID cannot block it.
        await using var host = await Host.StartAsync(("PerDevicePerMinute", "2"));
        var tablet = host.Tablet(TenantA);
        var forger = new HostTablet(tablet.Id, TenantA, ECDsa.Create(ECCurve.NamedCurves.nistP256));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync("/device", new Caller { Device = forger.Sign() })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/device", new Caller { Device = tablet.Sign() })).StatusCode);
    }

    [Fact]
    public async Task Anonymous_callers_are_limited_per_address()
    {
        await using var host = await Host.StartAsync(("AnonymousPerAddressPerMinute", "3"));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "203.0.113.7" })).StatusCode);
        }

        await AssertRateLimitedAsync(await host.GetAsync("/public", new Caller { Address = "203.0.113.7" }));
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "198.51.100.20" })).StatusCode);

        // A signed-in person behind the same address counts against their own limit, not the anonymous one.
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "203.0.113.7", Bearer = Person("alice", TenantA) })).StatusCode);
    }

    [Fact]
    public async Task A_flood_of_bad_tokens_from_one_address_is_cut_before_authentication()
    {
        await using var host = await Host.StartAsync(("PerAddressPerMinute", "4"));

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync("/me", new Caller { Address = "203.0.113.9", Bearer = "not-a-token" })).StatusCode);
        }

        await AssertRateLimitedAsync(await host.GetAsync("/me", new Caller { Address = "203.0.113.9", Bearer = "not-a-token" }));
        await AssertRateLimitedAsync(await host.GetAsync("/me", new Caller { Address = "203.0.113.9", Bearer = Person("alice", TenantA) }));
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/me", new Caller { Address = "198.51.100.20", Bearer = Person("alice", TenantA) })).StatusCode);
    }

    [Fact]
    public async Task Only_a_known_load_balancer_can_name_the_callers_address()
    {
        await using var host = await Host.StartAsync(("AnonymousPerAddressPerMinute", "2"), ("ReverseProxy:KnownNetworks:0", "10.0.0.0/8"));

        // Behind the load balancer (10.0.0.5), each caller counts against their own address.
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "10.0.0.5", ForwardedFor = "203.0.113.7" })).StatusCode);
        }

        await AssertRateLimitedAsync(await host.GetAsync("/public", new Caller { Address = "10.0.0.5", ForwardedFor = "203.0.113.7" }));
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "10.0.0.5", ForwardedFor = "198.51.100.20" })).StatusCode);

        // A caller outside the known networks cannot escape its limit by inventing addresses.
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "192.0.2.50", ForwardedFor = "198.51.100.1" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public", new Caller { Address = "192.0.2.50", ForwardedFor = "198.51.100.2" })).StatusCode);
        await AssertRateLimitedAsync(await host.GetAsync("/public", new Caller { Address = "192.0.2.50", ForwardedFor = "198.51.100.3" }));
    }

    [Fact]
    public async Task Health_probes_are_never_limited()
    {
        await using var host = await Host.StartAsync(("PerAddressPerMinute", "1"), ("AnonymousPerAddressPerMinute", "1"));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/health/live")).StatusCode);
        }
    }

    [Fact]
    public async Task Disabled_limits_let_everything_through()
    {
        await using var host = await Host.StartAsync(("Enabled", "false"), ("AnonymousPerAddressPerMinute", "1"));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public")).StatusCode);
        }
    }

    [Fact]
    public async Task A_host_that_did_not_add_the_limits_is_not_limited()
    {
        await using var host = await Host.StartAsync(withLimits: false);

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/public")).StatusCode);
        }
    }

    [Fact]
    public void Production_refuses_to_start_with_the_limits_off()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimits:Enabled"] = "false" }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddKarryRateLimits(configuration, new Environment(Environments.Production)));
        Assert.Contains("RateLimits:Enabled", error.Message, StringComparison.Ordinal);
        new ServiceCollection().AddKarryRateLimits(configuration, new Environment(Environments.Development));
    }

    private static async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var seconds = Assert.Single(response.Headers.GetValues("Retry-After"));
        Assert.InRange(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("request.rate_limited", problem.GetProperty("code").GetString());
        Assert.Equal("https://karry.app/problems/request.rate_limited", problem.GetProperty("type").GetString());
        Assert.Equal(429, problem.GetProperty("status").GetInt32());
        Assert.Equal(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture), problem.GetProperty("retryAfterSeconds").GetInt32());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    private static string Person(string subject, Guid tenant) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim(TenantResolutionMiddleware.TenantClaim, tenant.ToString())]),
            SigningCredentials = new SigningCredentials(SharedKey, SecurityAlgorithms.RsaSha256),
        });
}
