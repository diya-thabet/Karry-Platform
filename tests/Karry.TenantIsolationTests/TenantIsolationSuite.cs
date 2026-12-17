using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.TenantIsolationTests;

/// <summary>
/// Automated tenant-isolation suite (US-P1-TEN-03, TC-P1-TEN-002): every operation of the API contract
/// (<c>src/backend/Karry.Host/openapi/v1.json</c>) is called with tenant B's token against tenant A's data. A new
/// endpoint is attacked automatically; an endpoint that legitimately works without a tenant must be listed in
/// <see cref="Exemptions"/> with a reason, and a route parameter needs an attack value in <see cref="AttackValue"/>.
/// </summary>
[Trait("Story", "US-P1-TEN-03")]
[Trait("TestCase", "TC-P1-TEN-002")]
public sealed partial class TenantIsolationSuite(IsolationHost host) : IClassFixture<IsolationHost>
{
    /// <summary>Operations without tenant data, reviewed one by one. Adding one is a security decision.</summary>
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.Ordinal)
    {
        ["ReportMessageStatus"] = "Anonymous provider callback signed with the platform's secret (NotificationsTests.Callback: bad signature refused, a sent message only); no tenant token reaches anything through it.",
        ["ProvisionTenant"] = "Platform operator only (policy platform-operator); a tenant token is refused with 403.",
        ["ListPlans"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["GetPlanVersions"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["PublishPlan"] = "Plan catalogue: platform data, platform operators only; a tenant token is refused with 403.",
        ["GetTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ChangeTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ActOnTenantSubscription"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["ListTenantInvoices"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["RecordTenantInvoice"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["PayTenantInvoice"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in Billing).",
        ["CloseUpgradeRequest"] = "Platform operators only (policy platform-operator); a tenant token is refused with 403 (tested in the Billing module).",
        ["GetTenantBranding"] = "Public login branding: slug, name, colour and logo address of the company named in the URL, by design (threat model R-07).",
        ["GetTenantLogo"] = "Public login branding: the logo of the company named in the URL, by design (threat model R-07).",
    };

    private static readonly JsonElement Contract = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(PostgresServer.RepositoryRoot(), "src", "backend", "Karry.Host", "openapi", "v1.json"))).RootElement;

    public static TheoryData<string, string, string> Operations()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var path in Contract.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var id = operation.Value.TryGetProperty("operationId", out var value) ? value.GetString()! : string.Empty;
                data.Add(id, operation.Name.ToUpperInvariant(), path.Name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Another_tenant_never_reads_or_changes_tenant_A_data(string operationId, string method, string pathTemplate)
    {
        operationId.Should().NotBeEmpty($"{method} {pathTemplate} needs .WithName(...) so it can be reviewed and reported");
        if (Exemptions.ContainsKey(operationId))
        {
            return;
        }

        var before = await TenantRowCountsAsync();
        var (path, targetsA) = Fill(pathTemplate);

        // The attacker just signed in: a step-up endpoint does not stop the attack at the door, its handler must refuse it.
        var response = await SendAsync(method, path, RecentAttacker());
        var body = await ReadBodyAsync(response);

        ((int)response.StatusCode).Should().BeLessThan(500, $"{operationId} must handle a foreign tenant cleanly");
        if (targetsA)
        {
            response.StatusCode.Should().BeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound],
                $"{operationId} addressed tenant A's resource with tenant B's token");
        }

        body.Should().NotContainAny(host.Secrets,
            $"{operationId} returned tenant A's data to tenant B");
        (await TenantRowCountsAsync()).Should().Equal(before, $"{operationId} changed tenant A's rows");
    }

    [Fact]
    public void Every_exemption_names_an_existing_operation_and_gives_a_reason()
    {
        var operations = Operations().Select(row => row.Data.Item1).ToHashSet(StringComparer.Ordinal);
        foreach (var (operation, reason) in Exemptions)
        {
            operations.Should().Contain(operation, "a stale exemption hides nothing but suggests a review that did not happen");
            reason.Length.Should().BeGreaterThan(20);
        }
    }

    [Fact]
    public async Task Positive_control_tenant_A_sees_its_own_data_so_the_markers_are_detectable()
    {
        var response = await SendAsync("GET", "/api/v1/tenancy/current", TestTokens.ForTenant(host.A.Id));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().ContainAll(host.A.Markers);
    }

    [Fact]
    public async Task Positive_control_the_attacker_is_a_real_administrator_of_its_own_tenant()
    {
        var own = await SendAsync("GET", "/api/v1/identity/users", TestTokens.ForTenant(host.B.Id, IsolationHost.AttackerSubject));
        var victim = await SendAsync("GET", "/api/v1/identity/users", TestTokens.ForTenant(host.A.Id, "someone-of-a"));

        own.StatusCode.Should().Be(HttpStatusCode.OK, "user management really runs for the attacker");
        (await own.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("Bravoadmin").And.NotContain("Alphauser");
        victim.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an unknown subject of A is no administrator");
    }

    [Fact]
    public async Task Positive_control_a_workbook_body_is_read_as_its_cells()
    {
        var response = await SendAsync("GET", "/api/v1/imports/templates/assets?language=en", TestTokens.ForTenant(host.B.Id, IsolationHost.AttackerSubject));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadBodyAsync(response)).Should().Contain("PEL-01", "the example cell is only visible once the workbook is unpacked");
    }

    [Fact]
    public async Task The_published_contract_is_the_one_the_suite_attacks()
    {
        var published = await host.Client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);
        var runtime = JsonDocument.Parse(published).RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order();

        runtime.Should().Equal(Contract.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order(),
            "openapi/v1.json is regenerated by the build; commit it");
    }
}
