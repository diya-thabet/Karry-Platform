using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;

namespace Karry.Modules.Documents.Infrastructure;

/// <summary>
/// A scale ticket as a PDF (ADR-0044, US-P3-WB-01 AC5), or its delivery note (ADR-0051 §4): on an A5 sheet or an 80 mm
/// receipt roll, the company, site and ticket number, the reader's lines (an absent line stays absent), then the content
/// hash, the verification address and a QR code to the public page. Labels, and the coded values of a delivery note, in
/// French or English; Arabic and N'Ko fall back to French, as for the shift report.
/// </summary>
public static class ScaleTicketPdf
{
    private static readonly Dictionary<string, (string Fr, string En)> Labels = new(StringComparer.Ordinal)
    {
        ["issued_at"] = ("Émis le", "Issued"),
        ["direction"] = ("Sens", "Direction"),
        ["truck"] = ("Camion", "Truck"),
        ["driver"] = ("Chauffeur", "Driver"),
        ["customer"] = ("Client", "Customer"),
        ["product"] = ("Produit", "Product"),
        ["first_pass"] = ("1re pesée", "First weighing"),
        ["second_pass"] = ("2e pesée", "Second weighing"),
        ["net"] = ("Net", "Net"),
        ["tonnes"] = ("Tonnage", "Tonnes"),
        ["volume"] = ("Volume foisonné", "Loose volume"),
        ["unit_price"] = ("Prix unitaire", "Unit price"),
        ["amount"] = ("Montant", "Amount"),
        ["flags"] = ("Alertes", "Flags"),
        ["quantity"] = ("Quantité", "Quantity"),
        ["weighmaster_signature"] = ("Peseur", "Weighmaster"),
        ["customer_signature"] = ("Client ou chauffeur", "Customer or driver"),
        ["reversal"] = ("Annulation", "Reversal"),
        ["closed_at"] = ("Clôturé le", "Closed"),
        ["tickets"] = ("Tickets", "Tickets"),
        ["reversed"] = ("Tickets annulés", "Reversed tickets"),
        ["product_total"] = ("Produit", "Product"),
        ["customer_total"] = ("Client", "Customer"),
        ["walk_in_total"] = ("Ventes au comptant", "Walk-in sales"),
        ["after_close"] = ("Tickets après la clôture", "Tickets after the close"),
        ["totals_hash"] = ("Empreinte des totaux", "Totals hash"),
        ["load"] = ("Livraison", "Load"),
        ["load_pending"] = ("Annulation demandée", "Reversal asked for"),
        ["load_reversed"] = ("Annulée, non comptée", "Reversed, not counted"),
        ["order_total"] = ("Total livré", "Total delivered"),
    };

    /// <summary>A delivery note's coded values (<c>line:value</c>), as printed: who signed, and where a reversal of the ticket stands.</summary>
    private static readonly Dictionary<string, (string Fr, string En)> Values = new(StringComparer.Ordinal)
    {
        ["weighmaster_signature:signed"] = ("Signé", "Signed"),
        ["customer_signature:signed"] = ("Signé", "Signed"),
        ["reversal:pending"] = ("Demandée, en attente d'un contrôleur", "Asked for, awaiting a controller"),
        ["reversal:effective"] = ("Ticket annulé", "Ticket reversed"),
    };

    /// <summary>The PDF's bytes.</summary>
    public static byte[] Render(ScaleTicketContent content, Uri verification, TicketPrint print)
    {
        var renderer = new PdfDocumentRenderer { Document = Build(content, verification, print) };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, closeStream: false);
        return output.ToArray();
    }

    /// <summary>The document before rendering: what it says can be checked without reading a PDF.</summary>
    public static Document Build(ScaleTicketContent content, Uri verification, TicketPrint print)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(verification);
        ArgumentNullException.ThrowIfNull(print);
        NotoFonts.Register();
        var english = print.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var roll = print.Layout == TicketLayout.Roll80;
        var document = new Document();
        document.Info.Title = Title(content.Type, english);
        document.Styles[StyleNames.Normal]!.Font.Name = NotoFonts.Family;
        document.Styles[StyleNames.Normal]!.Font.Size = roll ? 8 : 9;
        var section = document.AddSection();
        Page(section.PageSetup, roll);

        var title = section.AddParagraph(Heading(document.Info.Title, content));
        title.Format.Font.Size = roll ? 11 : 14;
        title.Format.Font.Bold = true;
        section.AddParagraph(content.Company).Format.Font.Bold = true;
        section.AddParagraph($"{content.Site.Code} · {content.Site.Name}").Format.SpaceAfter = Unit.FromPoint(6);
        var style = new Style(english, roll);
        Lines(section, content, style);
        Verification(section, new Mark(content.Hash(), verification), style);
        return document;
    }

    private static string Title(string type, bool english) => (type, english) switch
    {
        (DocumentEnvelope.DeliveryNote, true) => "Delivery note",
        (DocumentEnvelope.DeliveryNote, false) => "Bon de livraison",
        (DocumentEnvelope.DailyClose, true) => "Daily close",
        (DocumentEnvelope.DailyClose, false) => "Clôture journalière",
        (DocumentEnvelope.OrderNote, true) => "Daily delivery note",
        (DocumentEnvelope.OrderNote, false) => "Bon de livraison du jour",
        (_, true) => "Weighbridge ticket",
        _ => "Ticket de pesée",
    };

    /// <summary>The first line: a ticket's or a note's number, or the day of a close or an order's note.</summary>
    private static string Heading(string title, ScaleTicketContent content) =>
        content.Type is DocumentEnvelope.DailyClose or DocumentEnvelope.OrderNote ? $"{title} {content.Reference}" : $"{title} N° {content.Reference}";

    /// <summary>A5 portrait, or a strip 80 mm wide and long enough for a ticket.</summary>
    private static void Page(PageSetup page, bool roll)
    {
        page.PageFormat = PageFormat.A5;
        page.Orientation = Orientation.Portrait;
        var margin = Unit.FromMillimeter(roll ? 4 : 12);
        if (roll)
        {
            page.PageWidth = Unit.FromMillimeter(80);
            page.PageHeight = Unit.FromMillimeter(240);
        }

        (page.LeftMargin, page.RightMargin, page.TopMargin, page.BottomMargin) = (margin, margin, margin, margin);
    }

    private static void Lines(Section section, ScaleTicketContent content, Style style)
    {
        var (english, roll) = style;
        var table = section.AddTable();
        table.AddColumn(Unit.FromMillimeter(roll ? 26 : 40));
        table.AddColumn(Unit.FromMillimeter(roll ? 46 : 84));
        foreach (var line in content.Lines)
        {
            var row = table.AddRow();
            var label = Labels.TryGetValue(line.Code, out var named) ? (english ? named.En : named.Fr) : line.Code;
            row.Cells[0].AddParagraph(label).Format.Font.Bold = true;
            row.Cells[1].AddParagraph(Values.TryGetValue($"{line.Code}:{line.Value}", out var value) ? (english ? value.En : value.Fr) : line.Value);
            row.BottomPadding = Unit.FromPoint(2);
        }
    }

    private static void Verification(Section section, Mark mark, Style style)
    {
        var ((hash, verification), (english, roll)) = (mark, style);
        var qr = section.AddParagraph();
        qr.Format.SpaceBefore = Unit.FromPoint(8);
        qr.Format.Alignment = ParagraphAlignment.Center;
        var image = qr.AddImage("base64:" + Convert.ToBase64String(ShiftReportPdf.Qr(verification)));
        image.Width = Unit.FromMillimeter(roll ? 30 : 32);
        image.LockAspectRatio = true;
        var text = section.AddParagraph();
        text.Format.Font.Size = roll ? 6 : 7;
        text.AddText($"{(english ? "Content hash" : "Empreinte du contenu")} : {hash}");
        text.AddLineBreak();
        text.AddText($"{(english ? "Check this document" : "Vérifier ce document")} : {verification.GetLeftPart(UriPartial.Path)}");
    }

    /// <summary>How the ticket is printed: its labels' language, and on a roll or a sheet.</summary>
    private readonly record struct Style(bool English, bool Roll);

    /// <summary>What lets a reader check the ticket: the content hash and the public page's address (with its token).</summary>
    private readonly record struct Mark(string Hash, Uri Verification);
}
