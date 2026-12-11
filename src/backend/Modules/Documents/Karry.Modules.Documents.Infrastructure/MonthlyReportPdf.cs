using System.Globalization;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Contracts;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace Karry.Modules.Documents.Infrastructure;

/// <summary>
/// The monthly savings and integrity report as a PDF (US-P3-INT-02, ADR-0053): the figures, each machine's inputs, the
/// method section, then the content hash and the QR to the public page. French or English.
/// </summary>
public static class MonthlyReportPdf
{
    public static byte[] Render(MonthlyReportContent content, Uri verification)
    {
        var renderer = new PdfDocumentRenderer { Document = Build(content, verification) };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, closeStream: false);
        return output.ToArray();
    }

    /// <summary>The document before rendering: what it says can be checked without reading a PDF.</summary>
    public static Document Build(MonthlyReportContent content, Uri verification)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(verification);
        NotoFonts.Register();
        var page = new ReportPage(new Document(), content.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        page.Heading(content);
        var company = content.Lines.Where(l => l.Subject is null).ToList();
        page.Figures("found", [.. company.Where(l => !l.Code.StartsWith("fuel.", StringComparison.Ordinal))]);
        page.Figures("fuel", Shown(company));
        page.Machines([.. content.Lines.Where(l => l.Subject is not null)]);
        page.Method(content.Method);
        page.Verification(content.Hash(), verification);
        return page.Document;
    }

    /// <summary>The company's fuel figures, the price written with its currency.</summary>
    private static List<ReportLine> Shown(IReadOnlyList<ReportLine> company)
    {
        var currency = company.FirstOrDefault(l => l.Code == "fuel.price_currency")?.Value;
        string[] money = ["fuel.price_per_litre", "fuel.saved_value"];
        return [.. company
            .Where(l => l.Code.StartsWith("fuel.", StringComparison.Ordinal) && l.Code != "fuel.price_currency")
            .Select(l => money.Contains(l.Code) ? l with { Value = $"{l.Value} {currency}" } : l)];
    }

    /// <summary>One report being written, in its reader's language.</summary>
    private sealed class ReportPage
    {
        private readonly bool english;
        private readonly Section section;

        public ReportPage(Document document, bool english)
        {
            this.english = english;
            Document = document;
            document.Styles[StyleNames.Normal]!.Font.Name = NotoFonts.Family;
            document.Styles[StyleNames.Normal]!.Font.Size = 9;
            section = document.AddSection();
            section.PageSetup.PageFormat = PageFormat.A4;
            var margin = Unit.FromMillimeter(18);
            (section.PageSetup.LeftMargin, section.PageSetup.RightMargin) = (margin, margin);
        }

        public Document Document { get; }

        public void Heading(MonthlyReportContent content)
        {
            var culture = CultureInfo.InvariantCulture;
            Document.Info.Title = $"{Word("title")} {content.Period.Month.ToString("yyyy-MM", culture)}";
            var title = section.AddParagraph(Document.Info.Title);
            title.Format.Font.Size = 15;
            title.Format.Font.Bold = true;
            section.AddParagraph(content.Company).Format.Font.Bold = true;
            section.AddParagraph(content.Period.TimeZone);
        }

        public void Figures(string heading, List<ReportLine> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            Title(heading);
            var table = Columns(Unit.FromMillimeter(120), Unit.FromMillimeter(50));
            foreach (var line in lines)
            {
                Row(table, Word(line.Code), line.Value);
            }
        }

        public void Machines(IReadOnlyList<ReportLine> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            Title("machines");
            foreach (var machine in lines.GroupBy(l => l.Subject!, StringComparer.Ordinal))
            {
                var parts = machine.Key.Split('|', 2);
                var name = section.AddParagraph($"{Word("machine")} {parts[0]} ({Word(parts[^1])})");
                name.Format.Font.Bold = true;
                name.Format.SpaceBefore = Unit.FromPoint(4);
                var table = Columns(Unit.FromMillimeter(80), Unit.FromMillimeter(90));
                foreach (var line in machine)
                {
                    Row(table, Word(line.Code), line.Value);
                }
            }
        }

        public void Method(IReadOnlyList<string> statements)
        {
            Title("method");
            foreach (var statement in statements)
            {
                section.AddParagraph(Word($"method.{statement}")).Format.SpaceAfter = Unit.FromPoint(4);
            }
        }

        public void Verification(string hash, Uri verification)
        {
            var qr = section.AddParagraph();
            qr.Format.SpaceBefore = Unit.FromPoint(10);
            var image = qr.AddImage("base64:" + Convert.ToBase64String(ShiftReportPdf.Qr(verification)));
            image.Width = Unit.FromMillimeter(30);
            image.LockAspectRatio = true;
            var text = section.AddParagraph();
            text.Format.Font.Size = 7;
            text.AddText($"{Word("content_hash")} : {hash}");
            text.AddLineBreak();
            text.AddText($"{Word("check")} : {verification.GetLeftPart(UriPartial.Path)}");
        }

        private string Word(string code) => MonthlyReportWords.Of(code, english);

        private void Title(string code)
        {
            var title = section.AddParagraph(Word(code));
            title.Format.Font.Size = 11;
            title.Format.Font.Bold = true;
            title.Format.SpaceBefore = Unit.FromPoint(10);
            title.Format.SpaceAfter = Unit.FromPoint(4);
        }

        private Table Columns(Unit first, Unit second)
        {
            var table = section.AddTable();
            table.AddColumn(first);
            table.AddColumn(second);
            return table;
        }

        private static void Row(Table table, string label, string value)
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(label);
            row.Cells[1].AddParagraph(value);
            row.BottomPadding = Unit.FromPoint(1);
        }
    }
}

/// <summary>The renderer the application asks for.</summary>
internal sealed class MonthlyReportRenderer : IMonthlyReportRenderer
{
    public byte[] Render(MonthlyReportContent content, Uri verification) => MonthlyReportPdf.Render(content, verification);
}
