using System.Net.Http.Json;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Documents.Tests;

/// <summary>The monthly report issued once a month, by the run or on its own, and kept in the archive (TC-P3-RPT-002, TC-P3-RPT-003).</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class MonthlyReportIssuingTests(DocumentsHost host) : IClassFixture<DocumentsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    [Fact]
    public async Task The_archive_lists_the_companys_reports_newest_first_and_answers_each_pdf_as_signed()
    {
        var company = await CompanyAsync();
        var other = await CompanyAsync();
        var march = await IssueAsync(company, new DateOnly(2026, 3, 1));
        await IssueAsync(company, new DateOnly(2026, 4, 1));

        using var list = await GetAsync(company, "/api/v1/documents/monthly-reports");
        using var pdf = await GetAsync(company, $"/api/v1/documents/monthly-reports/{march.Envelope}");
        using var theirs = await GetAsync(other, $"/api/v1/documents/monthly-reports/{march.Envelope}");

        using var body = System.Text.Json.JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
        body.RootElement.EnumerateArray().Select(r => r.GetProperty("month").GetString()).Should().Equal("2026-04-01", "2026-03-01");
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        ("sha256:" + Convert.ToHexStringLower(SHA256.HashData(await pdf.Content.ReadAsByteArrayAsync(Ct)))).Should().Be(march.PdfHash);
        theirs.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound, "another company's report does not exist");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-RPT-003")]
    public async Task Anyone_with_the_QRs_address_verifies_the_report_as_the_companys_of_no_site()
    {
        var company = await CompanyAsync();
        var report = await IssueAsync(company, new DateOnly(2026, 3, 1));
        var address = host.ReportPrints.Addresses[report.Envelope];

        using var answer = await host.Client.PostAsJsonAsync(
            $"/api/v1/documents/verify/{report.Envelope}", new { token = address.Fragment.TrimStart('#'), pdfHash = report.PdfHash }, Ct);

        answer.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        var document = await answer.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
        (document.GetProperty("type").GetString(), document.GetProperty("siteCode").GetString(), document.GetProperty("reference").GetString())
            .Should().Be(("monthly_report", string.Empty, "2026-03"));
        document.GetProperty("pdfMatches").GetBoolean().Should().BeTrue();
    }

    private async Task<HttpResponseMessage> GetAsync(Guid company, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new("Bearer", TestTokens.ForTenant(company, "exec"));
        return await host.Client.SendAsync(request, Ct);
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
