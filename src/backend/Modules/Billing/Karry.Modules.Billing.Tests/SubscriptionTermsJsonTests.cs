using System.Text.Json;
using Karry.Modules.Billing.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Billing.Tests;

/// <summary>
/// The terms are stored as JSON (the subscription's <c>terms</c> column) and carried by ledger events: their JSON must
/// keep its names and order, and a stored document must read back as the same terms.
/// </summary>
public sealed class SubscriptionTermsJsonTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Plan Professional = Plan.Publish(new FakeTimeProvider(), null,
        new PlanDraft("professional", "Professional", [Features.FieldOperations, Features.Maintenance], new Dictionary<string, int> { [Limits.OfficeUsers] = 15 }, []),
        null).Value;

    [Fact]
    public void Terms_keep_their_json_and_read_back_the_same()
    {
        var terms = Terms();

        var json = JsonSerializer.Serialize(terms, Json);

        json.Should().Be(Expected.Replace("{plan}", Professional.Id.Value.ToString("D"), StringComparison.Ordinal));
        var read = JsonSerializer.Deserialize<SubscriptionTerms>(json, Json)!;
        JsonSerializer.Serialize(read, Json).Should().Be(json);
        read.Sites.Should().Be(3);
        read.AddOns.Should().Equal(terms.AddOns);
    }

    /// <summary>The shape stored since P1.11: these names, in this order.</summary>
    private const string Expected =
        """{"planId":"{plan}","planCode":"professional","planVersion":1,"period":2,"sites":3,"extraAssets":2,"addOns":{"ai-copilot":1},"extraFeatures":["weighbridge"],"limitOverrides":{"office-users":20}}""";

    private static SubscriptionTerms Terms() =>
        SubscriptionTerms.Of(Professional, BillingPeriod.Annual, new SubscriptionOptions { Sites = 3, ExtraAssets = 2, AddOns = new Dictionary<string, int> { [AddOns.AiCopilot] = 1 }, ExtraFeatures = [Features.Weighbridge], LimitOverrides = new Dictionary<string, int> { [Limits.OfficeUsers] = 20 } });
}
