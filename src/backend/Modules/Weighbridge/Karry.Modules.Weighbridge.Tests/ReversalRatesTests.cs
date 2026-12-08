using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>RULE-WB-06: the reversal rate of each weighmaster against the site's median.</summary>
[Trait("Story", "US-P3-WB-04")]
public sealed class ReversalRatesTests
{
    private static WeighmasterReversals Of(int tickets, int reversed) => new(Guid.CreateVersion7(), tickets, reversed);

    [Fact]
    [Trait("TestCase", "TC-P3-WB-013")]
    public void Only_a_rate_above_twice_the_median_with_enough_reversals_stands_out()
    {
        WeighmasterReversals[] site = [Of(100, 2), Of(100, 5), Of(100, 11), Of(10, 2)];

        ReversalRates.Median(site).Should().Be(0.08m, "the mean of 5 % and 11 %");
        ReversalRates.Anomalies(site, 2, 3).Should().BeEmpty("11 % is under 16 %, and 20 % rests on two reversals");
        ReversalRates.Anomalies(site, 2, 2).Should().Equal(site[3]);
        ReversalRates.Anomalies([Of(100, 2), Of(100, 5), Of(100, 11)], 2, 3).Select(w => w.Reversed).Should().Equal(11);
        ReversalRates.Anomalies([Of(100, 5), Of(100, 5), Of(100, 10)], 2, 3).Should().BeEmpty("exactly twice is within");
    }

    [Fact]
    public void A_weighmaster_alone_on_a_site_is_never_far_from_the_median()
    {
        ReversalRates.Anomalies([Of(10, 9)], 2, 3).Should().BeEmpty();
        ReversalRates.Median([]).Should().Be(0);
    }
}
