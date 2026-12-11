using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Documents.Infrastructure;
using MigraDoc.DocumentObjectModel.IO;

namespace Karry.Modules.Documents.Tests;

/// <summary>The monthly report printed with its figures, inputs and method (US-P3-INT-02 AC2, TC-P3-RPT-002).</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class MonthlyReportPdfTests
{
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
}
