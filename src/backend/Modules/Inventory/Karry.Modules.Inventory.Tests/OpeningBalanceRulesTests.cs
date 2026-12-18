using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-03: who may decide an opening balance (ADR-0057 §12).</summary>
[Trait("Story", "US-P5-INV-03")]
public sealed class OpeningBalanceRulesTests
{
    private static OpeningBalance Submitted(string? by)
    {
        var store = Warehouse.Create(
            TimeProvider.System, new WarehousePlace(new TenantId(Guid.NewGuid()), Guid.NewGuid()), new WarehouseSheet { Name = "Magasin", Kind = WarehouseKind.Site }, "admin");
        return OpeningBalance.Submit(TimeProvider.System, store, ("TND", []), by);
    }

    [Fact]
    public void Someone_else_decides_a_submitted_opening_balance()
    {
        Submitted("keeper").DecidableBy("finance").IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData("keeper", "keeper")]
    [InlineData("keeper", null)]
    [InlineData(null, "finance")]
    [InlineData(null, null)]
    public void The_submitter_an_unknown_person_and_an_unknown_submitter_never_decide(string? submitter, string? decider)
    {
        Submitted(submitter).DecidableBy(decider).Error.Should().Be(OpeningBalance.SamePerson);
    }
}
