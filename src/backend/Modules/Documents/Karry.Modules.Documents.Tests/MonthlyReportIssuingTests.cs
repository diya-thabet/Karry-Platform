using System.Security.Cryptography;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Documents.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using MigraDoc.DocumentObjectModel.IO;

namespace Karry.Modules.Documents.Tests;

/// <summary>The monthly report issued once a month and printed with its method (TC-P3-RPT-002, TC-P3-RPT-003).</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class MonthlyReportIssuingTests(DocumentsHost host) : IClassFixture<DocumentsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Uri Verification = new("https://karry.test/verify/0192f0c1-0000-7000-8000-000000000002#token");

    private static MonthlyReportContent Content(string language) => new()
    {
        Company = "Carrière Test",
        Language = language,
        Period = ReportPeriod.Of(new DateOnly(2026, 3, 1), "Africa/Tunis"),
        Lines =
        [
            new("fuel.price_currency", "TND"),
            new("fuel.price_per_litre", "1.2000"),
            new("fuel.saved_litres", "45.0"),
            new("fuel.saved_value", "54.00"),
            new ReportLine("fuel.machine.baseline_litres", "1080.0") { Subject = "PEL-01|hours" },
            new("trust.signed_records", "3"),
        ],
    };

    [Theory]
    [InlineData("fr", "Carburant économisé, estimation (L)", "Méthode et hypothèses", "Engin PEL-01 (h)")]
    [InlineData("en", "Fuel saved, estimated (L)", "Method and assumptions", "Machine PEL-01 (h)")]
    public void The_report_prints_its_figures_each_estimates_inputs_and_its_method(string language, string saved, string method, string machine)
    {
        var ddl = DdlWriter.WriteToString(MonthlyReportPdf.Build(Content(language), Verification));

        ddl.Should().Contain(saved).And.Contain(method).And.Contain(machine).And.Contain("54.00 TND").And.Contain("1080.0");
        ddl.Should().Contain(Content(language).Hash()).And.NotContain("method.").And.NotContain("fuel.").And.NotContain("#token");
        MonthlyReportPdf.Render(Content(language), Verification).Should().StartWith("%PDF"u8.ToArray());
    }

    [Fact]
    public async Task A_month_is_issued_once_ledgered_and_verified_by_anyone_with_its_link()
    {
        var company = await CompanyAsync();

        var first = await IssueAsync(company, new DateOnly(2026, 3, 17));
        var again = await IssueAsync(company, new DateOnly(2026, 3, 1));
        var april = await IssueAsync(company, new DateOnly(2026, 4, 1));

        again.Should().Be((first.Envelope, first.PdfHash), "the same month answers the report already made");
        april.Envelope.Should().NotBe(first.Envelope);
        (await ScalarAsync($"SELECT count(*)::text FROM audit.ledger_entries WHERE tenant_id = '{company}' AND event_type = 'documents.monthly_report_issued.v1'"))
            .Should().Be("2");
        (await ScalarAsync($"SELECT type || ' ' || reference || ' ' || coalesce(site_id::text, 'no site') || ' ' || pdf_hash FROM documents.envelopes WHERE id = '{first.Envelope}'"))
            .Should().Be($"monthly_report 2026-03 no site {first.PdfHash}");
    }

    [Theory]
    [InlineData("Africa/Tunis", "2026-04-01T05:59:00Z", null)] // 06:59 local
    [InlineData("Africa/Tunis", "2026-04-01T06:00:00Z", "2026-03-01")]
    [InlineData("Africa/Tunis", "2026-04-01T11:00:00Z", null)] // noon
    [InlineData("Africa/Tunis", "2026-04-17T08:00:00Z", "2026-03-01")] // not made on the 1st: a later day
    [InlineData("UTC", "2027-01-01T07:00:00Z", "2026-12-01")]
    [InlineData("Europe/Paris", "2026-03-29T05:00:00Z", "2026-02-01")] // the clocks moved forward that night
    [Trait("TestCase", "TC-P3-RPT-002")]
    public void Last_months_report_is_due_in_the_morning_on_the_companys_clock(string zone, string now, string? month)
    {
        var due = IssueDueReports.MonthDue(zone, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));

        due.Should().Be(month is null ? null : DateOnly.Parse(month, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task The_run_issues_once_for_a_company_with_something_to_say_and_not_for_an_empty_one()
    {
        var busy = await CompanyAsync();
        var empty = await CompanyAsync();
        host.Recorded[busy] = 3;
        var now = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var reports = host.Services.GetRequiredService<IssueDueReports>();

        var first = await reports.RunAtAsync(now, Ct);
        var again = await reports.RunAtAsync(now.AddHours(1), Ct);

        (first, again).Should().Be((new ReportRun(1, 0), new ReportRun(0, 0)));
        (await ScalarAsync($"SELECT string_agg(tenant_id::text || ' ' || month::text, ',') FROM documents.monthly_reports WHERE tenant_id IN ('{busy}', '{empty}')"))
            .Should().Be($"{busy} 2026-05-01");
    }

    private async Task<(Guid Envelope, string PdfHash)> IssueAsync(Guid company, DateOnly month)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company));
        var report = await scope.ServiceProvider.GetRequiredService<MonthlyReportIssuing>().IssueAsync(month, Ct);
        return (report.EnvelopeId, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(report.Pdf)));
    }

    private async Task<Guid> CompanyAsync()
    {
        var slug = $"m-{Guid.NewGuid():N}"[..20];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = System.Net.Http.Json.JsonContent.Create(new { slug, name = slug }) };
        request.Headers.Authorization = new("Bearer", TestTokens.ForPlatformOperator());
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await host.Client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
