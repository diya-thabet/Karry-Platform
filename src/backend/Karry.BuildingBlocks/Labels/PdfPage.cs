using System.Globalization;
using System.Text;

namespace Karry.BuildingBlocks.Labels;

/// <summary>A place on a page, in points from the bottom left.</summary>
internal readonly record struct PdfPoint(double X, double Y);

internal readonly record struct PdfSize(double Width, double Height);

/// <summary>Helvetica at a size in points, or Helvetica-Bold.</summary>
internal readonly record struct PdfFont(double Size, bool Bold = false);

/// <summary>Drawing operations of one page.</summary>
internal sealed class PdfPage
{
    private readonly StringBuilder content = new();

    public string Content => content.ToString();

    /// <summary>A black rectangle.</summary>
    public void Fill(PdfPoint corner, PdfSize size) =>
        content.Append(CultureInfo.InvariantCulture, $"{corner.X:0.###} {corner.Y:0.###} {size.Width:0.###} {size.Height:0.###} re f\n");

    /// <summary>One line of text from its baseline.</summary>
    public void Text(PdfPoint baseline, PdfFont font, string text) =>
        content.Append(CultureInfo.InvariantCulture, $"BT /{(font.Bold ? "F2" : "F1")} {font.Size:0.##} Tf {baseline.X:0.###} {baseline.Y:0.###} Td ({Escape(text)}) Tj ET\n");

    /// <summary>Characters outside Latin-1 become "?"; the string delimiters and backslash are escaped.</summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            escaped.Append(c switch
            {
                '(' or ')' or '\\' => $"\\{c}",
                < ' ' or > 'ÿ' => "?",
                _ => c.ToString(),
            });
        }

        return escaped.ToString();
    }
}
