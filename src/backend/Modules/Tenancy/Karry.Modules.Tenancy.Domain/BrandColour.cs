using System.Globalization;

namespace Karry.Modules.Tenancy.Domain;

/// <summary>A colour written <c>#RRGGBB</c>.</summary>
public readonly record struct BrandColour(int Red, int Green, int Blue)
{
    /// <summary>WCAG 2.2 contrast ratio of white against the colour.</summary>
    public double ContrastWithWhite => 1.05 / (RelativeLuminance + 0.05);

    private double RelativeLuminance => (0.2126 * Linear(Red)) + (0.7152 * Linear(Green)) + (0.0722 * Linear(Blue));

    /// <summary>The colour; null when it is not written <c>#RRGGBB</c>.</summary>
    public static BrandColour? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 7 && text[0] == '#' && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? new BrandColour(rgb >> 16, (rgb >> 8) & 0xFF, rgb & 0xFF)
            : null;
    }

    private static double Linear(int channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
