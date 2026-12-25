using QRCoder;

namespace Karry.BuildingBlocks.Labels;

/// <summary>What one label shows: the text its QR code carries, a large title, a line under it and, if any, a second one.</summary>
public sealed record LabelFace(string QrText, string Title, string Line, string? Detail);

/// <summary>
/// A4 sheets of 3 × 8 labels of 70 × 37 mm (the common self-adhesive sheet), each with a QR code beside its texts, so a
/// person can tell what the label is on without a phone (ADR-0026). Used for machines and stock items.
/// </summary>
public static class QrLabelSheet
{
    public const int Columns = 3;
    public const int Rows = 8;
    public const int PerPage = Columns * Rows;

    /// <summary>The most labels one print makes: ten sheets.</summary>
    public const int MaxLabels = 10 * PerPage;

    private const double Width = 70;
    private const double Height = 37;
    private const double TopMargin = 0.5;
    private const double Padding = 3;
    private const double QrSize = Height - (2 * Padding);

    /// <summary>Characters of the line that fit the text column at 8 pt.</summary>
    private const int LineLength = 22;

    /// <summary>Whether a print of <paramref name="count"/> labels, the first <paramref name="skip"/> places left empty, can be made.</summary>
    public static bool Fits(int count, int skip) => count is > 0 and <= MaxLabels && skip is >= 0 and < PerPage;

    public static byte[] Render(IReadOnlyList<LabelFace> faces, int skip)
    {
        ArgumentNullException.ThrowIfNull(faces);
        var pdf = new PdfWriter();
        var slots = faces.Select((face, i) => (face, slot: skip + i)).GroupBy(a => a.slot / PerPage);
        foreach (var page in slots)
        {
            pdf.AddPage(draw =>
            {
                foreach (var (face, slot) in page)
                {
                    var index = slot % PerPage;
                    Draw(draw, face, Width * (index % Columns), TopMargin + (Height * (index / Columns)));
                }
            });
        }

        return pdf.ToArray();
    }

    /// <summary>The QR matrix of a label, quiet zone included (4 modules), error correction M (15 %: survives scratches).</summary>
    public static IReadOnlyList<bool[]> Matrix(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return [.. data.ModuleMatrix.Select(row => Enumerable.Range(0, row.Length).Select(i => row[i]).ToArray())];
    }

    /// <summary>A label whose top left corner is (<paramref name="left"/>, <paramref name="top"/>) mm from the page's top left.</summary>
    private static void Draw(PdfPage page, LabelFace face, double left, double top)
    {
        DrawCode(page, Matrix(face.QrText), left, top);
        var textX = PdfWriter.Mm(left + Padding + QrSize + 1);
        var textTop = PdfWriter.PageHeight - PdfWriter.Mm(top + Padding);
        page.Text(new PdfPoint(textX, textTop - 14), new PdfFont(13, Bold: true), face.Title);
        page.Text(new PdfPoint(textX, textTop - 28), new PdfFont(8), face.Line.Length > LineLength ? $"{face.Line[..(LineLength - 3)]}..." : face.Line);
        if (face.Detail is { } detail)
        {
            page.Text(new PdfPoint(textX, textTop - 40), new PdfFont(8), detail);
        }
    }

    private static void DrawCode(PdfPage page, IReadOnlyList<bool[]> matrix, double left, double top)
    {
        var module = PdfWriter.Mm(QrSize) / matrix.Count;
        var x0 = PdfWriter.Mm(left + Padding);
        var y0 = PdfWriter.PageHeight - PdfWriter.Mm(top + Padding);
        for (var row = 0; row < matrix.Count; row++)
        {
            // One rectangle per run of dark modules: a fifth of the operations of one per module.
            for (var col = 0; col < matrix[row].Length; col++)
            {
                if (!matrix[row][col])
                {
                    continue;
                }

                var start = col;
                while (col + 1 < matrix[row].Length && matrix[row][col + 1])
                {
                    col++;
                }

                page.Fill(new PdfPoint(x0 + (start * module), y0 - ((row + 1) * module)), new PdfSize((col - start + 1) * module, module));
            }
        }
    }
}
