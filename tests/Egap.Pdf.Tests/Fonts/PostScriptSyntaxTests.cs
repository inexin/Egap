using System.Globalization;
using System.Text;

using Egap.Pdf.Fonts;
using Egap.Pdf.Images;

namespace Egap.Pdf.Tests.Fonts;

/// <summary>
/// The PostScript syntax that PDF files carry outside PostScript jobs, as files write it and get it wrong: CMaps, the clear
/// text of Type 1 fonts and Type 4 function programs. Each reader is lenient in its own way, which these tests hold.
/// </summary>
public class PostScriptSyntaxTests
{
    private static string Map(string cmap, params int[] codes)
    {
        CMap map = CMap.Parse(Encoding.Latin1.GetBytes(cmap));
        return string.Join(' ', codes.Select(c =>
        {
            int length = c > 0xFF ? 2 : 1;
            return (map.ToCid(c, length)?.ToString(CultureInfo.InvariantCulture) ?? "-") + "/" + (map.ToUnicode(c, length) ?? "-");
        }));
    }

    // ----- CMaps -----

    [Theory]
    [InlineData("1 beginbfchar <41> <0058> endbfchar", "-/X")]
    [InlineData("1 beginbfchar<41><0058>endbfchar", "-/X")]
    [InlineData("1 beginbfchar\r\n<4 1>\r<00\n58>\0\fendbfchar", "-/X")]
    [InlineData("% 1 beginbfchar <41> <0059> endbfchar\n1 beginbfchar % <42>\r <41> %>\n <0058> endbfchar", "-/X")]
    [InlineData("1 beginbfchar <41> <005> endbfchar", "-/P")] // an odd digit count ends in zero
    [InlineData("1 beginbfchar <4x1> <00.58> endbfchar", "-/X")] // what is no digit is skipped
    [InlineData("1 beginbfchar <~41> <~0058~> endbfchar", "-/X")] // nor is this a base-85 string
    [InlineData("1 beginbfchar <41> <58> endbfchar", "-/X")] // one byte is a character by itself
    [InlineData("1 beginbfchar <41> <0058D83DDE00> endbfchar", "-/X\U0001F600")]
    [InlineData("1 beginbfchar <41> <> endbfchar", "-/")]
    [InlineData("1 beginbfchar <41> /X endbfchar", "-/X")]
    [InlineData("1 beginbfchar <41> /Aacute endbfchar", "-/Á")]
    [InlineData("1 beginbfchar (A) (\\000X) endbfchar", "-/X")]
    [InlineData("1 beginbfchar (\\101) (\\0\\130) endbfchar", "-/X")]
    [InlineData("1 beginbfchar (A) (\\000\\() endbfchar", "-/(")]
    [InlineData("1 beginbfchar (A) (()) endbfchar", "-/⠩")]
    [InlineData("1 beginbfchar (A) (\\\n\\000X) endbfchar", "-/X")]
    [InlineData("1 beginbfchar (A) (\\n\\r\\t\\b) endbfchar", "-/਍ई")]
    [InlineData("1 beginbfchar (A) (\r\n) endbfchar", "-/ഊ")] // an end of line is the bytes it is
    [InlineData("1 beginbfrange <40> <42> <0058> endbfrange", "-/Y")]
    [InlineData("1 beginbfrange <40> <42> [<0041> <0058> <0043>] endbfrange", "-/X")]
    [InlineData("1 beginbfrange <40> <42> [ /A /X /C ] endbfrange", "-/X")]
    [InlineData("1 beginbfrange <40> <42> [ <0041> [ <0042> ] <0043> ] endbfrange", "-/-")] // an array in an array is no text
    [InlineData("1 beginbfrange <42> <40> <0058> endbfrange", "-/-")]
    [InlineData("1 beginbfrange <40> <0042> <0058> endbfrange", "-/-")]
    [InlineData("1 begincidchar <41> 7 endcidchar", "7/-")]
    [InlineData("1 begincidchar <41> +7 endcidchar", "7/-")]
    [InlineData("1 begincidchar <41> 7.9 endcidchar", "7/-")]
    [InlineData("1 begincidchar <41> 1e3 endcidchar", "1000/-")]
    [InlineData("1 begincidchar <41> 7endcidchar 1 begincidchar <41> 8 endcidchar", "8/-")]
    [InlineData("1 begincidrange <40> <42> 10 endcidrange", "11/-")]
    [InlineData("1 begincidrange <40><42>10 endcidrange", "11/-")]
    [InlineData("<< /A << /B [1 2 << >> ] >> >> 1 begincidrange <40> <42> 10 endcidrange", "11/-")]
    [InlineData("/x { 1 begincidrange <40> <42> 10 endcidrange } def", "11/-")]
    [InlineData(") > ) 1 begincidrange <40> <42> 10 endcidrange", "11/-")] // stray delimiters are skipped
    [InlineData("1 begincidrange <40> ) <42> > 10 endcidrange", "11/-")]
    [InlineData("1 beginnotdefrange <40> <42> 1 endnotdefrange 1 begincidrange <40> <42> 10 endcidrange", "11/-")]
    [InlineData("1 beginnotdefrange <40> <42> 1 endnotdefrange", "-/-")]
    [InlineData("<41> <0058> endbfchar", "-/X")] // the begin operator left out
    [InlineData("1 beginbfchar <41> <0058> endbfchar 1 beginbfchar <41> <0059", "-/X")] // cut off
    [InlineData("1 beginbfchar <41> <0058> endbfchar (no end", "-/X")]
    [InlineData("1 beginbfchar <41> <0058> endbfchar %", "-/X")]
    [InlineData("1 beginbfchar <41> <0058> endbfchar [ <42>", "-/X")]
    [InlineData("1 beginbfchar <41> <0058> endbfchar ]", "-/X")]
    [InlineData("", "-/-")]
    public void CMapsAreReadLeniently(string cmap, string expected)
    {
        Assert.Equal(expected, Map(cmap, 0x41));
    }

    [Theory]
    [InlineData("1 begincidchar <41> 16#FF endcidchar", "255/-")] // a radix number (PLRM 3.2.2)
    [InlineData("1 beginbfchar (A) (\\\r\n\\000X) endbfchar", "-/X")] // a line end of two characters after a backslash
    public void CMapsFollowTheLanguageWhereTheOldReaderDidNot(string cmap, string expected)
    {
        Assert.Equal(expected, Map(cmap, 0x41));
    }

    [Theory]
    [InlineData("/CMapName /Test-V def /WMode 1 def /Base usecmap", "Test-V", true, "Base")]
    [InlineData("/CMapName/Test-V def/WMode 1.0 def/Base usecmap", "Test-V", true, "Base")]
    [InlineData("/WMode 0 def /WMode 2 def", null, false, null)]
    [InlineData("/CMapName (Text) def /WMode /x def (Base) usecmap", null, false, null)]
    [InlineData("12 dict begin begincmap /CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (UCS) def end def /CMapName /N def", "N", false, null)]
    [InlineData("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def /CMapName /N def", "N", false, null)]
    [InlineData("/CMapName /A#20B def", "A#20B", false, null)] // no PDF escapes in PostScript names
    public void CMapsTellTheirNameAndMode(string cmap, string? name, bool vertical, string? use)
    {
        CMap map = CMap.Parse(Encoding.Latin1.GetBytes(cmap));
        Assert.Equal((name, vertical, use), (map.Name, map.IsVertical, map.UseCMap));
    }

    [Fact]
    public void CodespacesSplitCodes()
    {
        CMap map = CMap.Parse("2 begincodespacerange <00> <80> <8140> <9FFC> <0000> <FF> <0102030405> <0102030405> endcodespacerange"u8.ToArray());
        Assert.Equal((0x41, 1), map.Next([0x41, 0x81, 0x40], 0));
        Assert.Equal((0x8140, 2), map.Next([0x41, 0x81, 0x40], 1));
    }

    [Fact]
    public void LongBlocksOfMappingsAreRead()
    {
        StringBuilder cmap = new("600 beginbfchar\n");
        for (int i = 0; i < 600; i++)
        {
            cmap.Append(CultureInfo.InvariantCulture, $"<{i:X4}> <{i + 0x1000:X4}>\n");
        }

        Assert.Equal("-/ᄀ -/቗", Map(cmap.Append("endbfchar").ToString(), 0x100, 0x257));
    }

    [Fact]
    public void NestingInACMapTakesNoStack()
    {
        Assert.Equal("-/X", Map(new string('[', 200_000) + new string(']', 200_000) + " 1 beginbfchar <41> <0058> endbfchar", 0x41));
        Assert.Equal("-/X", Map(new string('{', 200_000) + " 1 beginbfchar <41> <0058> endbfchar", 0x41));
    }

    // ----- the clear text of Type 1 fonts -----

    private const string Matrix = "/FontMatrix [0.002 0 0 0.002 0 0] readonly def\n";
    private const string Box = "/FontBBox {-10 -20 600 900} readonly def\n";
    private const string Codes = "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for\ndup 65 /A put\ndup 66 /B put\nreadonly def\n";

    private static Type1Font Font(string clear)
    {
        // The eexec part: four bytes, then a lenIV of -1, so that the charstring (0 600 hsbw endchar) is plain.
        byte[] secret = [0, 0, 0, 0, .. "/lenIV -1 def /CharStrings 1 dict dup begin /A 5 RD "u8, 139, 248, 236, 13, 14, .. " ND end "u8];
        ushort r = 55665;
        for (int i = 0; i < secret.Length; i++)
        {
            secret[i] = (byte)(secret[i] ^ (r >> 8));
            r = (ushort)(((secret[i] + r) * 52845) + 22719);
        }

        return Type1Font.Read([.. Encoding.Latin1.GetBytes("%!PS-AdobeFont-1.0\n" + clear + "currentdict end currentfile eexec\n"), .. secret]);
    }

    [Theory]
    [InlineData("/FontName /Test def\n/FontMatrix [0.002 0 0 0.002 0 0] def\n/FontBBox [-10 -20 600 900] def\n")]
    [InlineData("/FontName /Test def\n/FontMatrix [0.002 0 0 0.002 0 0] def\n/FontBBox [-10 -20 600 900] def\n/PaintType 0 def")]
    [InlineData("/FontName/Test def/FontMatrix[0.002 0 0 0.002 0 0]readonly def/FontBBox{-10 -20 600 900}readonly def ")]
    [InlineData("/FontName /Test def /FontMatrix {.002 0 0 2e-3 0 0} def /FontBBox {-10.0 -20 +600 900 } def ")]
    [InlineData("/FontName\r/Test\rdef\r/FontMatrix\r[ 0.002\t0 0\r\n0.002 0 0 ]\rreadonly\rdef\r/FontBBox\r{-10\r-20\r600\r900}\rreadonly\rdef\r")]
    [InlineData("/FontInfo 2 dict dup begin /Notice (Copyright \\(c\\) all (rights)) readonly def end readonly def /FontName /Test def " + Matrix + Box)]
    [InlineData("/FontInfo 2 dict dup begin /Notice (a smile :-\\) and an open ( bracket) readonly def end readonly def /FontName /Test def " + Matrix + Box)]
    [InlineData("/FontBBox {-10 -20 600 900} readonly def /FontMatrix [0.002 0 0 0.002 0 0] readonly def /FontName /Test def ")] // in any order
    [InlineData("/FontMatrix [0.002 0 0 0.002 0 0] def /FontMatrix [1 0 0 1 0 0] def /FontName /Test def /FontName /Other def " + Box)] // the first counts
    public void Type1FontsGiveTheirNameMatrixAndBox(string clear)
    {
        Type1Font font = Font(clear);
        Assert.Equal("Test", font.FontName);
        Assert.Equal(Font("/FontName /Test def\n" + Matrix + Box).Cff, font.Cff);
        Assert.NotEqual(Font("/FontName /Test def\n" + Box).Cff, font.Cff);
        Assert.NotEqual(Font("/FontName /Test def\n" + Matrix).Cff, font.Cff);
    }

    [Theory]
    [InlineData("/FontMatrix [1 1000 div 0 0 1 1000 div 0 0] readonly def ")]
    [InlineData("/FontMatrix [0.002 0 0 0.002] readonly def ")]
    [InlineData("/FontMatrix null def ")]
    [InlineData("/FontMatrix ")]
    [InlineData("/FontBBox {0 0 0} def ")]
    [InlineData("")]
    public void Type1FontsWithoutAUsableMatrixOrBoxHaveTheDefault(string clear)
    {
        Assert.Equal(Font("/FontName /Test def\n").Cff, Font("/FontName /Test def\n" + clear).Cff);
    }

    [Theory]
    [InlineData(Codes)]
    [InlineData("/Encoding 256 array\r0 1 255 {1 index exch /.notdef put} for\rdup 65 /A\rput\rdup 66 /B put readonly def\r")]
    [InlineData("/Encoding 2 array dup 65 /A put dup 66 /B put def ")]
    [InlineData("/Encoding 256 array dup 65 /A put dup 300 /C put dup -1 /D put dup x /E put dup 66 /B put def ")] // entries that are none are skipped
    [InlineData("/Encoding 256 array dup 65 /Z put dup 65 /A put dup 66 /B put def ")] // the last counts
    [InlineData("/Encoding 256 array dup 65 /A put /FontBBox {0 0 0 0} def dup 66 /B put def ")]
    [InlineData("/Encoding 256 array dup 65 /A put % a comment\ndup 66 /B put def ")]
    public void Type1FontsGiveTheirEncoding(string clear)
    {
        string?[] names = Font("/FontName /Test def " + clear).BuiltInEncoding;
        Assert.Equal(("A", "B", null, 2), (names[65], names[66], names[67], names.Count(n => n is not null)));
    }

    [Theory]
    [InlineData("/Encoding StandardEncoding def ")]
    [InlineData("/Encoding  StandardEncoding readonly def ")]
    [InlineData("/Encoding\nStandardEncoding def ")]
    [InlineData("/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for def ")]
    [InlineData("")]
    public void Type1FontsWithoutAnEncodingOfTheirOwnHaveTheStandardOne(string clear)
    {
        Assert.Same(FontEncodings.Standard, Font(clear).BuiltInEncoding);
    }

    [Theory]
    [InlineData("/Encoding 256 array dup 8#101 /A put dup 16#42 /B put def ")] // radix numbers, as Fontographer writes them
    [InlineData("/Encoding 256 array dup\t65 /A put dup\n66 /B put def ")]
    [InlineData("/Encoding 256 array dup 65/A put dup 66/B put def ")] // no space before the name
    [InlineData("/Encoding 256 array dup 65 /A put dup % six\n 66 /B put def ")]
    public void Type1EncodingsFollowTheLanguageWhereTheOldReaderDidNot(string clear)
    {
        string?[] names = Font("/FontName /Test def " + clear).BuiltInEncoding;
        Assert.Equal(("A", "B", 2), (names[65], names[66], names.Count(n => n is not null)));
    }

    [Theory]
    [InlineData("/FontName /Undefined def ", "Undefined")] // a name with def in it
    [InlineData("/FontName /Test readonly def ", "Test")]
    [InlineData("/FontName (Test) def ", "Test")]
    [InlineData("/FontName /Test ", "Test")]
    public void Type1NamesFollowTheLanguageWhereTheOldReaderDidNot(string clear, string name)
    {
        Assert.Equal(name, Font(clear).FontName);
    }

    [Fact]
    public void ASpaceInAType1FontNameIsKept()
    {
        Assert.Equal("Times New Roman", Font("/FontName /Times New Roman def ").FontName);
    }

    // ----- Type 4 functions -----

    private static double Run(string program)
    {
        PdfStream stream = new();
        stream.Dictionary["FunctionType"] = new PdfInteger(4);
        stream.Dictionary["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) };
        stream.Dictionary["Range"] = new PdfArray { new PdfInteger(-100_000_000), new PdfInteger(100_000_000) };
        stream.SetDecodedBytes(Encoding.Latin1.GetBytes(program));
        double[] output = new double[1];
        PdfFunction.Read(stream).Evaluate([0.5], output);
        return output[0];
    }

    [Theory]
    [InlineData("{pop 1}", 1)]
    [InlineData("{pop 0.1}", 0.1)] // as exact as it was written
    [InlineData("{pop 16777217}", 16777217)]
    [InlineData("{pop 12345678.125}", 12345678.125)]
    [InlineData("{pop 4294967296 2 idiv}", 100_000_000)]
    [InlineData("{pop .5 -.5 +5 5. 1e3 1E-2 -1.5e+1 add add add add add add}", 995.01)]
    [InlineData("{pop 1e400}", 100_000_000)]
    [InlineData("{pop 007}", 7)]
    [InlineData("anything before { pop 2 }", 2)]
    [InlineData("{ pop 2 } anything after", 2)]
    [InlineData("{ pop Infinity }", 100_000_000)]
    [InlineData("> an (open string { pop 2 }", 2)]
    [InlineData("{ pop 2", 2)] // cut off
    [InlineData("{ pop true{2}{3}ifelse", 2)]
    [InlineData("{ pop false{2}{3}ifelse}", 3)]
    [InlineData("{ pop true { false { 1 } { true { 4 } if } ifelse } if }", 4)]
    [InlineData("{\r\npop\t2\f1\vadd \u00853 add}", 6)] // space that only Unicode knows
    [InlineData("{ pop 2 } }", 2)]
    [InlineData("{}", 0.5)]
    public void Type4ProgramsAreReadLeniently(string program, double expected)
    {
        Assert.Equal(expected, Run(program), 9);
    }

    [Theory]
    [InlineData("pop 1")]
    [InlineData("{ pop 1 ADD }")]
    [InlineData("{ 12x }")]
    [InlineData("{ 1.2.3 }")]
    [InlineData("{ --1 }")]
    [InlineData("{ 1 push }")]
    [InlineData("{ (text) }")]
    [InlineData("{ /name }")]
    [InlineData("{ [ 1 ] }")]
    [InlineData("{ <41> }")]
    [InlineData("{ 1 ) }")]
    [InlineData("{ 1 > }")]
    [InlineData("{ { 1 } { 2 } }")]
    [InlineData("{ { 1 } ifelse }")]
    public void Type4ProgramsWithOtherThingsInThemAreRefused(string program)
    {
        Assert.Throws<InvalidDataException>(() => Run(program));
    }

    [Theory]
    [InlineData("{ pop % the input\n 2 % two\r 3 add }", 5)]
    [InlineData("% { 1 }\n{ pop 2 }", 2)]
    [InlineData("{ pop 16#FF }", 255)]
    [InlineData("{ pop\0 2 }", 2)]
    public void Type4ProgramsFollowTheLanguageWhereTheOldReaderDidNot(string program, double expected)
    {
        Assert.Equal(expected, Run(program), 9);
    }

    [Fact]
    public void HostileClearTextIsReadInBoundedWork()
    {
        // Strings that do not end, each inside the one before.
        Assert.Same(FontEncodings.Standard, Font("/Encoding 256 array " + new string('(', 2_000_000)).BuiltInEncoding);
        string open = Font("/Encoding 256 array (open dup 65 /A put ").BuiltInEncoding[65]!;
        Assert.Equal("A", open);
    }

    [Fact]
    public void DeepType4ProgramsAreRefused()
    {
        Assert.Throws<InvalidDataException>(() => Run(new string('{', 100_000)));
        static string Nested(int depth) => "{ pop " + string.Concat(Enumerable.Repeat("true { ", depth)) + "7 " + string.Concat(Enumerable.Repeat("} if ", depth)) + "}";
        Assert.Equal(7, Run(Nested(32)));
        Assert.Throws<InvalidDataException>(() => Run(Nested(33)));
    }

    [Fact]
    public void LongType4ProgramsAreRefused()
    {
        Assert.Throws<InvalidDataException>(() => Run("{ " + string.Concat(Enumerable.Repeat("1 pop ", 60_000)) + "}"));
    }
}
