using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.TenantIsolationTests;

/// <summary>
/// Abuse of every operation of the contract (hardening plan H-A4–H-A6), by a real administrator of company B: broken
/// and oversized bodies, absurd page sizes and junk query values are refused with a 4xx problem, never a 500, and no
/// row of company A changes. A new operation is attacked automatically, like the isolation suite.
/// </summary>
[Trait("Story", "P1.18a")]
public sealed partial class TenantIsolationSuite
{
    /// <summary>Above every JSON limit of the API (sync batches take 8 MiB; everything else 1 MiB).</summary>
    private const int Oversized = (8 * 1024 * 1024) + 1024;

    /// <summary>An operation of the contract, as a test names it.</summary>
    public sealed record AttackedOperation(string Id, string Method, string PathTemplate)
    {
        public override string ToString() => Id;
    }

    /// <summary>A query parameter with a value no client of ours sends.</summary>
    public sealed record JunkValue(string Parameter, string Value);

    public static TheoryData<AttackedOperation, string> BrokenBodies()
    {
        var data = new TheoryData<AttackedOperation, string>();
        foreach (var (attacked, operation) in ContractOperations())
        {
            if (operation.TryGetProperty("requestBody", out var body) && body.GetProperty("content").TryGetProperty("application/json", out _))
            {
                foreach (var kind in new[] { "cut short", "an array", "nested 5000 deep", "oversized" })
                {
                    data.Add(attacked, kind);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BrokenBodies))]
    public async Task A_broken_body_is_a_4xx_problem_never_a_500(AttackedOperation operation, string kind)
    {
        var before = await TenantRowCountsAsync();
        var json = kind switch
        {
            "cut short" => "{\"name\":",
            "an array" => "[1,2,3]",
            "nested 5000 deep" => "{\"a\":" + new string('[', 5000) + new string(']', 5000) + "}",
            _ => "{\"name\":\"" + new string('a', Oversized) + "\"}",
        };

        var response = await SendRawAsync(operation, string.Empty, new StringContent(json, Encoding.UTF8, "application/json"));

        ((int)response.StatusCode).Should().BeInRange(400, 499, $"{operation} with a body {kind}");
        if (kind == "oversized")
        {
            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, $"{operation} must refuse a body above its limit before reading it");
        }

        (await ProblemCodeAsync(response)).Should().NotBeNullOrEmpty($"{operation} answers {kind} with a problem");
        (await TenantRowCountsAsync()).Should().Equal(before);
    }

    public static TheoryData<AttackedOperation> PagedLists()
    {
        var data = new TheoryData<AttackedOperation>();
        foreach (var (attacked, operation) in ContractOperations())
        {
            if (attacked.Method == "GET" && QueryParameters(operation).Contains("limit"))
            {
                data.Add(attacked);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PagedLists))]
    public async Task An_absurd_page_size_is_refused_or_capped(AttackedOperation operation)
    {
        foreach (var limit in new[] { "1000000", "-1", "0", "2147483648", "ten" })
        {
            var response = await SendRawAsync(operation, $"?limit={limit}");

            ((int)response.StatusCode).Should().BeLessThan(500, $"{operation}?limit={limit}");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
                if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var items))
                {
                    items.GetArrayLength().Should().BeLessThanOrEqualTo(200, $"{operation}?limit={limit} returns at most a page");
                }
            }
        }
    }

    public static TheoryData<AttackedOperation, JunkValue> JunkQueries()
    {
        var data = new TheoryData<AttackedOperation, JunkValue>();
        foreach (var (attacked, operation) in ContractOperations())
        {
            if (attacked.Method == "GET")
            {
                foreach (var parameter in QueryParameters(operation))
                {
                    data.Add(attacked, new JunkValue(parameter, "' OR 1=1 --"));
                    data.Add(attacked, new JunkValue(parameter, new string('9', 10_000)));
                    data.Add(attacked, new JunkValue(parameter, "%00%FF\u202E"));
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(JunkQueries))]
    public async Task A_junk_query_value_never_causes_a_500(AttackedOperation operation, JunkValue junk)
    {
        var response = await SendRawAsync(operation, $"?{junk.Parameter}={Uri.EscapeDataString(junk.Value)}");

        ((int)response.StatusCode).Should().BeLessThan(500, $"{operation}?{junk.Parameter}={junk.Value[..Math.Min(junk.Value.Length, 20)]}");
    }

    /// <summary>Tenant A's resources where the isolation suite has them, any ID otherwise (abuse needs no real resource).</summary>
    private string AbusePath(AttackedOperation operation) =>
        System.Text.RegularExpressions.Regex.Replace(operation.PathTemplate, "{([^}:]+)[^}]*}", match =>
            Uri.EscapeDataString(AttackValue(match.Groups[1].Value, operation.PathTemplate) ?? Guid.CreateVersion7().ToString()));

    private static IEnumerable<(AttackedOperation Attacked, JsonElement Operation)> ContractOperations()
    {
        foreach (var path in Contract.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                yield return (new AttackedOperation(operation.Value.GetProperty("operationId").GetString()!, operation.Name.ToUpperInvariant(), path.Name), operation.Value);
            }
        }
    }

    private static HashSet<string> QueryParameters(JsonElement operation) =>
        operation.TryGetProperty("parameters", out var parameters)
            ? parameters.EnumerateArray().Where(p => p.GetProperty("in").GetString() == "query").Select(p => p.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];

    /// <summary>As company B's administrator, with a fresh idempotency key.</summary>
    private async Task<HttpResponseMessage> SendRawAsync(AttackedOperation operation, string query, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(operation.Method), AbusePath(operation) + query) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(host.B.Id, IsolationHost.AttackerSubject));
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        try
        {
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
            return body.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
