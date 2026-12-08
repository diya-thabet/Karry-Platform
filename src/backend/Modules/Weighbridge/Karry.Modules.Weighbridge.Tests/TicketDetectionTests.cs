using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>The weight rules at their limits (US-P3-WB-04 AC1).</summary>
[Trait("Story", "US-P3-WB-04")]
public sealed class TicketDetectionTests
{
    private static Pass Empty(decimal kg, WeightSource source = WeightSource.Manual) => new(kg, DateTimeOffset.UnixEpoch, source, null);

    [Fact]
    [Trait("TestCase", "TC-P3-WB-008")]
    public void A_tare_is_flagged_only_beyond_the_tolerance_on_either_side_and_only_when_weighed()
    {
        TicketDetection.TareDeviation(Empty(10_300), 10_000, 3).Should().BeNull("3 % exactly is within");
        TicketDetection.TareDeviation(Empty(10_301), 10_000, 3).Should().Be(3.0m);
        TicketDetection.TareDeviation(Empty(9_500), 10_000, 3).Should().Be(5.0m);
        TicketDetection.TareDeviation(Empty(9_500), null, 3).Should().BeNull("no registered tare");
        TicketDetection.TareDeviation(Empty(9_500, WeightSource.StoredTare), 10_000, 3).Should().BeNull("not weighed");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-009")]
    public void A_net_is_flagged_only_above_the_legal_payload()
    {
        TicketDetection.OverPayload(25_000, 25_000).Should().BeFalse();
        TicketDetection.OverPayload(25_001, 25_000).Should().BeTrue();
        TicketDetection.OverPayload(90_000, null).Should().BeFalse("no payload registered");
    }
}
