using System.Globalization;
using System.Text;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>The text of fonts whose glyph names say no character: numbers, as printer drivers write them, and FontInfo's own map.</summary>
public class PostScriptGlyphNameTests
{
    private static readonly int[] Printable = [.. Enumerable.Range(32, 224)];

    private static string Text(string fonts, string show)
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Encoding.Latin1.GetBytes($"%!PS\n{fonts}{show} showpage\n"));
        Assert.Empty(pdf.Warnings);
        return pdf.Pages[0].ExtractText().Trim();
    }

    private static string Show(string font, string text) => $"/{font} 20 selectfont 72 600 moveto {text} show";

    private static string Named(string font, Func<int, string> name, IEnumerable<int>? codes = null)
    {
        return PostScriptTestFonts.Type1Named(font, (codes ?? Printable).Select(c => (c, name(c))));
    }

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static bool HasText(string text) => text.Any(c => c is not (>= '\uE000' and <= '\uF8FF') && !char.IsWhiteSpace(c));

    [Theory]
    [InlineData("G", "X2")]
    [InlineData("G", "x2")]
    [InlineData("G", "D")]
    [InlineData("c", "D")]
    [InlineData("C", "D")]
    [InlineData("a", "D")]
    [InlineData("C", "D3")]
    public void NamesThatAreTheCodeGiveItsText(string letter, string format)
    {
        string font = Named("F0", c => letter + c.ToString(format, CultureInfo.InvariantCulture));

        // Above ASCII the codes are Windows': a euro, curly quotes, a dash, then Latin-1.
        Assert.Equal("Hi Caf\u00E9 \u20AC5 \u201Cq\u201D \u2013 \u00A7", Text(font, Show("F0", @"(Hi Caf\351 \2005 \223q\224 \226 \247)")));
    }

    [Theory]
    [InlineData(new[] { 49, 51, 56 }, "138")]
    [InlineData(new[] { 65 }, "A")]
    [InlineData(new[] { 32, 44, 99 }, "c,c")]
    public void SubsetsOfAFewGlyphsAreEnough(int[] codes, string text)
    {
        string font = Named("F0", c => Invariant($"G{c:X2}"), codes);
        Assert.Equal(text, Text(font, Show("F0", $"({text})")));
    }

    [Fact]
    public void AnEncodingThatNamesEveryCodeGivesTextWhenItHasNoControlGlyphs()
    {
        // As Windows NT's driver does: all 256 codes named, the font holding the glyphs used.
        string font = PostScriptTestFonts.Type1Named("F0", Enumerable.Range(0, 256).Select(c => (c, Invariant($"G{c}"))), glyphs: ["G37", "G72"]);
        Assert.Equal("%H", Text(font, Show("F0", "(%H)")));
    }

    [Fact]
    public void AFontThatHoldsEveryCodeGivesTextWhenItsSpaceIsEmpty()
    {
        string font = Named("F0", c => Invariant($"G{c}"), Enumerable.Range(0, 256));
        Assert.Equal("a b", Text(font, Show("F0", "(a b)")));
    }

    [Fact]
    public void GlyphsNumberedInTheOrderTheyWereUsedHaveNoText()
    {
        // Code and name agree here too, but glyph 72 is the 72nd glyph used and not an H.
        string font = PostScriptTestFonts.Type1Named("F0", Enumerable.Range(1, 90).Select(c => (c, Invariant($"G{c}"))).Select(g => g.c == 32 ? (200, "G32") : g));
        Assert.False(HasText(Text(font, Show("F0", "(Hi)"))));
        string hexadecimal = PostScriptTestFonts.Type1Named("F1", Enumerable.Range(1, 90).Select(c => (c, Invariant($"G{c:X2}"))).Where(g => g.c != 32));
        Assert.False(HasText(Text(hexadecimal, Show("F1", "(Hi)"))));
    }

    [Fact]
    public void NumbersThatAreNotTheCodeGiveNoText()
    {
        Assert.False(HasText(Text(Named("F0", c => Invariant($"g{c * 3 % 251}")), Show("F0", "(Hi)"))));
    }

    [Fact]
    public void GlyphIndexesOfWindowsFontsGiveAsciiText()
    {
        // Glyph 3 is the space in Windows' TrueType fonts, and ASCII follows it.
        string font = Named("F0", c => Invariant($"g{c - 29}"), Enumerable.Range(32, 95));
        Assert.Equal("Hello, World-1", Text(font, Show("F0", "(Hello, World-1)")));
    }

    [Fact]
    public void AnOddNumberedGlyphAmongNamedOnesGivesNoWrongText()
    {
        string font = PostScriptTestFonts.Type1Named("F0", [(65, "A"), (66, "B"), (67, "g17"), (68, "g9"), (69, "G69")]);
        string text = Text(font, Show("F0", "(ABCDE)"));
        Assert.StartsWith("AB", text, StringComparison.Ordinal);
        Assert.False(HasText(text[2..]));
    }

    [Fact]
    public void ReencodedFontsTakeTheNameAndNotTheCode()
    {
        // The name still says which character the glyph is when the copy shows it at another code.
        string font = Named("F0", c => Invariant($"G{c:X2}"))
            + "/F0 findfont dup length dict copy dup /Encoding get 256 array copy dup 65 /G42 put 1 index exch /Encoding exch put /F1 exch definefont pop\n";
        Assert.Equal("BB", Text(font, Show("F1", "(AB)")));
    }

    [Fact]
    public void SymbolFontsTakeTheirOwnCharacters()
    {
        string symbol = Named("Symbol050", c => Invariant($"G{c}"));
        Assert.Equal("\u03B1 \u2265 \u03C0", Text(symbol, Show("Symbol050", @"(a \263 p)")));
        string wingdings = Named("Wingdings", c => Invariant($"G{c:X2}"));
        Assert.False(HasText(Text(wingdings, Show("Wingdings", "(abc)"))));
        string zapf = Named("ZapfDingbats01", c => Invariant($"G{c:X2}"));
        Assert.Equal("\u2713", Text(zapf, Show("ZapfDingbats01", "(3)")));
    }

    [Fact]
    public void RenamedDingbatsKeepTheirText()
    {
        string font = PostScriptTestFonts.Type1Named("F2", [(108, "a71"), (51, "a19")]);
        Assert.Equal("\u25CF\u2713", Text(font, Show("F2", "(l3)")));
    }

    [Fact]
    public void AMissingSpaceGlyphIsASpace()
    {
        string font = PostScriptTestFonts.Type1Named("F0", [(97, "a"), (98, "b")]);
        Assert.Equal("a b", Text(font, Show("F0", "(a b)")));
    }

    [Fact]
    public void TheFontsOwnMapOfNamesToUnicodeIsUsed()
    {
        // What Windows' driver adds to FontInfo: UTF-16 by glyph name, whatever the names are; two characters for a ligature.
        const string info = "/FontInfo << /GlyphNames2Unicode << /G01 <0048> /G02 <00660069> /G03 <D83DDE00> /G04 (odd) /G05 42 /G06 <D83D> >> >> def";
        string font = PostScriptTestFonts.Type1Named("F0", Enumerable.Range(1, 6).Select(c => (c, Invariant($"G{c:X2}"))), info);
        Assert.Equal("Hfi\U0001F600", Text(font, Show("F0", @"(\001\002\003)")));
        Assert.False(HasText(Text(font, Show("F0", @"(\004\005\006)"))));
    }

    [Fact]
    public void NumberedType3GlyphsKeepTheTextOfTheirCodes()
    {
        const string font = "/T3 << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000]\n"
            + "/Encoding 256 array 0 1 255 { 1 index exch dup 10 string cvs (a   ) 4 string copy dup 1 4 -1 roll putinterval cvn put } for\n"
            + "/BuildGlyph { pop pop 600 0 0 0 500 700 setcachedevice 0 0 500 700 rectfill } >> definefont pop\n";
        Assert.Equal("Hi", Text(font, Show("T3", "(Hi)")));
    }
}
