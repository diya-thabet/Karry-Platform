using PdfSharp.Fonts;

namespace Karry.Modules.Documents.Infrastructure;

/// <summary>
/// Noto Sans, embedded in the assembly from <c>Documents/Fonts</c> (SIL OFL 1.1), is every PDF's font (ADR-0040 §1):
/// a report looks the same wherever it is made, and no machine font ends in a document.
/// </summary>
internal sealed class NotoFonts : IFontResolver
{
    public const string Family = "Noto Sans";

    private static readonly Lock Gate = new();

    /// <summary>Registers the fonts once per process: PDFsharp takes one resolver, and refuses a second.</summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (GlobalFontSettings.FontResolver is not NotoFonts)
            {
                GlobalFontSettings.FontResolver = new NotoFonts();
            }
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "NotoSans-Bold" : "NotoSans-Regular");

    public byte[]? GetFont(string faceName)
    {
        using var stream = typeof(NotoFonts).Assembly.GetManifestResourceStream($"Karry.Documents.Fonts.{faceName}.ttf")
            ?? throw new InvalidOperationException($"The font {faceName} is not embedded in the Documents module.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
