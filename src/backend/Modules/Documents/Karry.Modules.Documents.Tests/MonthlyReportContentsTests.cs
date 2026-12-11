using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Documents.Tests;

/// <summary>The monthly report's content: ordered, hashed without a time of making, with its method (TC-P3-RPT-002).</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class MonthlyReportContentsTests
{
    private static readonly DateOnly March = new(2026, 3, 1);

    private static readonly ReportLine[] Estimate =
    [
        new("fuel.saved_litres", "45.0"),
        new("fuel.saved_value", "54.00"),
        new("fuel.price_per_litre", "1.2000"),
        new("fuel.machines_without_baseline", "1"),
    ];

    [Fact]
    public async Task The_figures_are_ordered_and_the_hash_does_not_depend_on_who_answered_first()
    {
        var first = await ContentAsync([new Source(new ReportLine("trust.signed_records", "3")), new Source(Estimate)]);
        var second = await ContentAsync([new Source(Estimate), new Source(new ReportLine("trust.signed_records", "3"))]);

        first.Lines.Select(l => l.Code).Should().BeInAscendingOrder(StringComparer.Ordinal);
        first.Hash().Should().Be(second.Hash()).And.StartWith("sha256:");
        first.Company.Should().Be("Carrière Test");
        first.Period.From.Should().Be(new DateTimeOffset(2026, 2, 28, 23, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task A_changed_figure_changes_the_hash()
    {
        var three = await ContentAsync([new Source(new ReportLine("trust.signed_records", "3"))]);
        var four = await ContentAsync([new Source(new ReportLine("trust.signed_records", "4"))]);

        three.Hash().Should().NotBe(four.Hash());
    }

    [Fact]
    public async Task The_method_names_every_estimate_made_and_every_one_that_could_not_be()
    {
        var priced = await ContentAsync([new Source(Estimate)]);
        var unpriced = await ContentAsync([new Source(new ReportLine("fuel.saved_litres", "45.0"))]);
        var none = await ContentAsync([new Source(new ReportLine("fuel.machines_without_baseline", "0"))]);

        priced.Method.Should().Equal("period", "fuel_saved", "fuel_value", "fuel_no_baseline");
        unpriced.Method.Should().Equal("period", "fuel_saved", "fuel_no_price");
        none.Method.Should().Equal("period");
    }

    private static Task<MonthlyReportContent> ContentAsync(IReadOnlyList<IReportFigures> sources)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantId(Guid.Parse("0192f0c1-0000-7000-8000-000000000001")));
        return new MonthlyReportContents(sources, new Companies(), tenant).OfAsync(March, TestContext.Current.CancellationToken);
    }

    private sealed class Source(params ReportLine[] lines) : IReportFigures
    {
        public Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReportLine>>(lines);
    }

    private sealed class Companies : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantId>>([]);

        public Task<TenantSummary?> FindAsync(TenantId tenant, CancellationToken cancellationToken) =>
            Task.FromResult<TenantSummary?>(new TenantSummary(tenant, "test", "Carrière Test", "Africa/Tunis"));
    }
}
