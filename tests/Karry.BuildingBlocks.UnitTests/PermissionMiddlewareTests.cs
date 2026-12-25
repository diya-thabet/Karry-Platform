using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Karry.BuildingBlocks.UnitTests;

/// <summary>
/// The permission check in front of every tenant endpoint (US-P1-IAM-05/06, TC-P1-IAM-009 step-up part). The caller,
/// tenant and sign-in time come from test headers; the roles from a fake <see cref="IAccessResolver"/>.
/// </summary>
[Trait("Story", "US-P1-IAM-06")]
public sealed class PermissionMiddlewareTests : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.Parse("01970000-0000-7000-8000-00000000000a");
    private static readonly Guid SiteA = Guid.Parse("01970000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider clock = new(Now);
    private readonly Dictionary<string, IReadOnlyList<AccessAssignment>> roles = new(StringComparer.Ordinal)
    {
        ["admin"] = [Holding("probe.billing.manage", "probe.ticket.read")],
        ["weighmaster-a"] = [Holding("probe.ticket.read") with { SiteId = SiteA }],
    };

    private WebApplication? app;
    private HttpClient? client;
    private int handled;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKarryApiConventions();
        builder.Services.AddKarryAuthorization();
        builder.Services.AddScoped<ITenantContext, TenantContext>();
        builder.Services.AddSingleton(CallerAccessTests.Catalog);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<IAccessResolver>(new Resolver(roles));
        app = builder.Build();
        app.UseKarryApiConventions();
        app.Use(FakeAuthentication);
        app.UseKarryAuthorization();

        var tenantEndpoints = app.MapGroup("/t").WithMetadata(new TenantRequired());
        tenantEndpoints.MapGet("/undeclared", Handle);
        tenantEndpoints.MapGet("/tickets", (ICallerAccess access) =>
        {
            handled++;
            return Results.Ok(new { sites = access.Current.ScopeOf("probe.ticket.read").Sites, all = access.Current.ScopeOf("probe.ticket.read").TenantWide });
        }).RequirePermission("probe.ticket.read");
        tenantEndpoints.MapGet("/billing", Handle).RequirePermission("probe.billing.manage");
        tenantEndpoints.MapGet("/both", Handle).RequirePermission("probe.ticket.read").RequirePermission("probe.billing.manage");
        tenantEndpoints.MapGet("/typo", Handle).RequirePermission("probe.biling.manage");
        tenantEndpoints.MapGet("/me", Handle).AllowAnyTenantMember();
        tenantEndpoints.MapPost("/billing/plan", Handle).RequirePermission("probe.billing.manage").RequireRecentSignIn();
        tenantEndpoints.MapGet("/operator", Handle).AllowWithoutTenant();

        await app.StartAsync();
        client = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        client?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task An_endpoint_that_declares_no_permission_is_refused_for_everyone()
    {
        var response = await SendAsync(new("/t/undeclared") { Subject = "admin" });

        await ExpectProblemAsync(response, HttpStatusCode.Forbidden, PermissionMiddleware.UndeclaredCode);
        handled.Should().Be(0);
    }

    public static TheoryData<Call, HttpStatusCode> Calls => new()
    {
        { new("/t/billing") { Subject = "admin" }, HttpStatusCode.OK },
        { new("/t/billing") { Subject = "weighmaster-a" }, HttpStatusCode.Forbidden },
        { new("/t/tickets") { Subject = "weighmaster-a" }, HttpStatusCode.OK },
        { new("/t/tickets") { Subject = "unknown-subject" }, HttpStatusCode.Forbidden },
        { new("/t/tickets"), HttpStatusCode.Forbidden },
        { new("/t/both") { Subject = "weighmaster-a" }, HttpStatusCode.Forbidden },
        { new("/t/both") { Subject = "admin" }, HttpStatusCode.OK },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task The_caller_needs_every_permission_the_endpoint_names(Call call, HttpStatusCode status)
    {
        var response = await SendAsync(call);

        response.StatusCode.Should().Be(status);
        handled.Should().Be(status == HttpStatusCode.OK ? 1 : 0);
        if (status == HttpStatusCode.Forbidden)
        {
            await ExpectProblemAsync(response, HttpStatusCode.Forbidden, PermissionMiddleware.ForbiddenCode);
        }
    }

    [Fact]
    public async Task A_misspelt_permission_refuses_the_endpoint_instead_of_opening_it()
    {
        var response = await SendAsync(new("/t/typo") { Subject = "admin" });

        await ExpectProblemAsync(response, HttpStatusCode.Forbidden, PermissionMiddleware.UndeclaredCode);
    }

    [Fact]
    public async Task The_endpoint_sees_the_scope_of_the_caller_for_its_filters()
    {
        var site = await (await SendAsync(new("/t/tickets") { Subject = "weighmaster-a" })).Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var all = await (await SendAsync(new("/t/tickets") { Subject = "admin" })).Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        site.GetProperty("all").GetBoolean().Should().BeFalse();
        site.GetProperty("sites").EnumerateArray().Select(s => s.GetGuid()).Should().Equal(SiteA);
        all.GetProperty("all").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Any_member_endpoints_and_endpoints_without_tenant_are_not_permission_checked()
    {
        (await SendAsync(new("/t/me") { Subject = "unknown-subject" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(new("/t/operator"))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [Trait("TestCase", "TC-P1-IAM-009")]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(-301, HttpStatusCode.Unauthorized)]
    [InlineData(-299, HttpStatusCode.OK)]
    [InlineData(0, HttpStatusCode.OK)]
    public async Task A_privileged_change_needs_a_sign_in_of_the_last_five_minutes(int? signedInSecondsAgo, HttpStatusCode status)
    {
        var authTime = signedInSecondsAgo is { } offset ? Now.AddSeconds(offset).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

        var response = await SendAsync(new("/t/billing/plan") { Method = HttpMethod.Post, Subject = "admin", SignedInAt = authTime });

        response.StatusCode.Should().Be(status);
        if (status == HttpStatusCode.Unauthorized)
        {
            await ExpectProblemAsync(response, HttpStatusCode.Unauthorized, PermissionMiddleware.StepUpCode);
            response.Headers.WwwAuthenticate.ToString().Should().Contain("error=\"insufficient_user_authentication\"").And.Contain("max_age=300");
            handled.Should().Be(0);
        }
    }

    [Theory]
    [Trait("TestCase", "TC-P1-IAM-009")]
    [InlineData("not-a-number")]
    [InlineData("-5")]
    [InlineData("99999999999999")]
    public async Task A_malformed_sign_in_time_counts_as_no_sign_in(string authTime)
    {
        var response = await SendAsync(new("/t/billing/plan") { Method = HttpMethod.Post, Subject = "admin", SignedInAt = authTime });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Step_up_comes_after_the_permission_check_so_it_reveals_nothing_to_a_caller_without_the_permission()
    {
        var response = await SendAsync(new("/t/billing/plan") { Method = HttpMethod.Post, Subject = "weighmaster-a", SignedInAt = Now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) });

        await ExpectProblemAsync(response, HttpStatusCode.Forbidden, PermissionMiddleware.ForbiddenCode);
    }

    private static AccessAssignment Holding(params string[] permissions) =>
        new("custom", permissions.ToHashSet(StringComparer.Ordinal), new Dictionary<string, FieldAccess>());

    private static async Task ExpectProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().Should().Be(code);
    }

    private static Task FakeAuthentication(HttpContext context, RequestDelegate next)
    {
        var claims = new List<Claim>();
        if (context.Request.Headers["X-Sub"].ToString() is { Length: > 0 } subject)
        {
            claims.Add(new Claim("sub", subject));
            context.RequestServices.GetRequiredService<ITenantContext>().Set(new TenantId(Tenant));
        }

        if (context.Request.Headers["X-Auth-Time"].ToString() is { Length: > 0 } authTime)
        {
            claims.Add(new Claim(PermissionMiddleware.AuthTimeClaim, authTime));
        }

        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, claims.Count > 0 ? "test" : null));
        return next(context);
    }

    private IResult Handle()
    {
        handled++;
        return Results.Ok();
    }

    /// <summary>A call as the fake sign-in sees it: who, and when they signed in (as their token writes it).</summary>
    public sealed record Call(string Path)
    {
        public HttpMethod Method { get; init; } = HttpMethod.Get;

        public string? Subject { get; init; }

        public string? SignedInAt { get; init; }
    }

    private async Task<HttpResponseMessage> SendAsync(Call call)
    {
        using var request = new HttpRequestMessage(call.Method, call.Path);
        if (call.Subject is { } subject)
        {
            request.Headers.Add("X-Sub", subject);
        }

        if (call.SignedInAt is { } authTime)
        {
            request.Headers.Add("X-Auth-Time", authTime);
        }

        return await client!.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private sealed class Resolver(Dictionary<string, IReadOnlyList<AccessAssignment>> roles) : IAccessResolver
    {
        public ValueTask<IReadOnlyList<AccessAssignment>> AssignmentsAsync(TenantId tenant, string subject, CancellationToken cancellationToken) =>
            ValueTask.FromResult(tenant.Value == Tenant ? roles.GetValueOrDefault(subject) ?? [] : []);
    }
}
