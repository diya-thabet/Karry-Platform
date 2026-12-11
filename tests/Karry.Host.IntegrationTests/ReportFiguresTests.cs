using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The report's counted figures against rows written straight into the tables (TC-P3-RPT-001): three sites, rows on both
/// edges of the month on the company's clock, and another company's rows that must not be counted.
/// </summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class ReportFiguresTests(SyncHost host) : IClassFixture<SyncHost>
{
    /// <summary>March 2026 in Tunis (UTC+1): from 28 February 23:00 to 31 March 23:00 UTC.</summary>
    private static readonly ReportPeriod March = ReportPeriod.Of(new DateOnly(2026, 3, 1), "Africa/Tunis");

    internal static readonly DateTimeOffset Before = March.From.AddSeconds(-1);

    internal static readonly DateTimeOffset First = March.From;

    internal static readonly DateTimeOffset Middle = March.From.AddDays(10);

    internal static readonly DateTimeOffset Last = March.To.AddSeconds(-1);

    internal static readonly DateTimeOffset After = March.To;

    [Fact]
    public void A_month_runs_from_midnight_to_midnight_on_the_companys_clock()
    {
        First.Should().Be(new DateTimeOffset(2026, 2, 28, 23, 0, 0, TimeSpan.Zero));
        After.Should().Be(new DateTimeOffset(2026, 3, 31, 23, 0, 0, TimeSpan.Zero));
        March.MonthOf(Last).Should().Be(new DateOnly(2026, 3, 1));
        March.MonthOf(After).Should().Be(new DateOnly(2026, 4, 1));
    }

    [Fact]
    public async Task The_counted_figures_are_those_of_the_rows_in_the_month()
    {
        var company = new TenantId(Guid.NewGuid());
        await new ReportBooks(host, company).WriteAsync();
        await new ReportBooks(host, new TenantId(Guid.NewGuid())).WriteAsync();

        var figures = await ReadAsync(company);

        figures.Should().Contain(new Dictionary<string, string>
        {
            ["integrity.flags_opened"] = "4",
            ["integrity.flags_resolved_by_case"] = "2",
            ["integrity.flags_cleared"] = "1",
            ["integrity.cases_resolved"] = "2",
            ["weighbridge.ticket_reversals"] = "3",
            ["trust.signed_records"] = "3",
            ["verification.entries_decided"] = "3",
            ["verification.entries_waiting"] = "1",
            ["verification.decision_hours_median"] = "5.0",
            ["verification.decision_hours_p90"] = "30.0",
        });
    }

    private async Task<IReadOnlyDictionary<string, string>> ReadAsync(TenantId company)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(company);
        var lines = new List<ReportLine>();
        foreach (var source in scope.ServiceProvider.GetServices<IReportFigures>())
        {
            lines.AddRange(await source.ReadAsync(March, TestContext.Current.CancellationToken));
        }

        return lines.ToDictionary(l => l.Code, l => l.Value, StringComparer.Ordinal);
    }
}
