using System.Globalization;

using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>Printing measures a number's text from its glyphs instead of a paragraph; both must give the same width.</summary>
public sealed class PrintMeasureTests
{
    private static readonly double[] Numbers =
    [
        0, 1, -1, 0.5, -0.25, 7.125, 11.111111111, 1234567.891, -98765.4321, 4444444444, 31709.300000000003,
        0.000123456, 0.0000123456789, 123456789012, -9.87654321e20, 1.0 / 3, 2.0 / 7,
    ];

    [Theory]
    [InlineData("Calibri", false)]
    [InlineData("Arial", false)]
    [InlineData("Times New Roman", false)]
    [InlineData("Courier New", false)]
    [InlineData("Calibri", true)]
    [InlineData("Cambria", true)]
    [InlineData("Segoe UI", true)]
    [InlineData("Gabriola", true)]
    public void GlyphsMeasureAsAParagraphDoes(string name, bool installed)
    {
        SheetFonts fonts = new(Workbook.Create(), installed ? FontSettings.Default : FontSettings.Portable);
        GlyphBuffer glyphs = new();
        List<string> texts = Texts();
        foreach (double size in new[] { 1.5, 6, 8, 10, 11, 12.3, 18, 72, 409 })
        {
            foreach ((bool bold, bool italic) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                TextStyle style = fonts.TextStyle(CellFont.Default with { Name = name, Size = size, Bold = bold, Italic = italic }, new Rgba8(0, 0, 0, 255));
                ParagraphStyle paragraph = new() { DefaultStyle = style, Fallback = fonts.Fallback };
                foreach (string text in texts)
                {
                    if (!SheetPageRenderer.TryMeasure(text, style, glyphs, out double width))
                    {
                        // Only the Unicode minus sign may be missing from a font.
                        Assert.Contains('−', text);
                        continue;
                    }

                    double expected = Paragraph.Create(text, paragraph).Layout(1e6f).LongestLine;

                    // Far inside the 0.01 points within which printing asks the paragraph anyway.
                    Assert.True(Math.Abs(width - expected) < 0.002, $"{text} at {size} pt, bold {bold}, italic {italic}: {width} against {expected}");
                }
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 234")]
    [InlineData("1 234")]
    [InlineData("؜-1")]
    [InlineData("12 kr")]
    public void OtherTextIsLeftToAParagraph(string text)
    {
        SheetFonts fonts = new(Workbook.Create(), FontSettings.Portable);
        TextStyle style = fonts.TextStyle(fonts.NormalFont, new Rgba8(0, 0, 0, 255));

        Assert.False(SheetPageRenderer.TryMeasure(text, style, new GlyphBuffer(), out _));
    }

    /// <summary>Numbers as printing shortens them, with each decimal separator and minus sign it may write.</summary>
    private static List<string> Texts()
    {
        HashSet<string> texts = ["#", "########", "1111111111", "-1.1", "74.74"];
        foreach (double number in Numbers)
        {
            for (int digits = 1; digits <= 10; digits++)
            {
                string fraction = new('#', digits - 1);
                texts.Add(number.ToString("0." + fraction, CultureInfo.InvariantCulture));
                texts.Add(number.ToString("0." + fraction + "E+00", CultureInfo.InvariantCulture));
            }
        }

        return [.. texts, .. texts.Select(t => t.Replace('.', ',').Replace('-', '−'))];
    }
}
