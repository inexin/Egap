using System.Globalization;
using System.Text;

using Egami;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// Fonts in PostScript programs (PLRM 3rd ed. chapter 5, the Type 1 spec, 5012 Type 42, 5014 CIDFont and 5176 CFF): font
/// programs of each type, how their text becomes PDF text, Type 3 glyphs, composite fonts and CMaps, substitutes and
/// <see cref="PdfPostScriptOptions.FontResolver"/>, and the limits that keep hostile fonts bounded. The test fonts are
/// made in <see cref="PostScriptTestFonts"/>.
/// </summary>
public sealed class PostScriptFontTests
{
    private const string Type3 = "/T3 << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
        + "/BuildChar { exch pop 65 eq { 600 0 0 0 500 700 setcachedevice 0 0 moveto 500 0 lineto 250 700 lineto closepath fill }\n"
        + "{ 500 0 setcharwidth 1 0 0 setrgbcolor 50 0 400 400 rectfill } ifelse } >> definefont pop\n";

    private static PdfDocument Convert(string program, PdfPostScriptOptions? options = null)
    {
        return PdfDocument.FromPostScript(Encoding.Latin1.GetBytes(program), options);
    }

    /// <summary>Runs a program on the PDF device as conversion does and gives what it printed.</summary>
    private static (string Output, PostScriptJobResult Result, PostScriptPdfDevice Device, PdfDocument Pdf) Run(string program, long maxSteps = 50_000_000, Func<string, byte[]?>? resolver = null)
    {
        PdfDocument pdf = PdfDocument.Create();
        PostScriptPdfDevice device = new(pdf);
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = maxSteps, MaxMemory = 256 << 20 }) { Device = device, FontResolver = resolver };
        interpreter.InitGraphics();
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        return (interpreter.Output.ToString(), result, device, pdf);
    }

    private static string Output(string program, Func<string, byte[]?>? resolver = null)
    {
        (string output, PostScriptJobResult result, _, PdfDocument pdf) = Run(program, resolver: resolver);
        pdf.Dispose();
        Assert.True(result.Succeeded, $"The program stopped with {result.ErrorName} in {result.Command}. Output: {output}");
        return output;
    }

    /// <summary>A page's text, without what a reader makes up for glyphs that stand for no text (private-use and control characters).</summary>
    private static string Text(PdfDocument pdf, int page = 0)
    {
        string text = pdf.Pages[page].ExtractText().Trim();
        return new string([.. text.Where(c => c is '\n' or '\r' || (char.GetUnicodeCategory(c) is not (UnicodeCategory.PrivateUse or UnicodeCategory.Control)))]);
    }

    private static int DarkPixels(PdfDocument pdf, int x0, int y0, int x1, int y1)
    {
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        int dark = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                Rgba8 p = page.GetPixel(x, y);
                if (p.R + p.G + p.B < 384)
                {
                    dark++;
                }
            }
        }

        return dark;
    }

    private static string FontSubtypes(PdfDocument pdf)
    {
        StringBuilder kinds = new();
        PdfDictionary? fonts = pdf.Pages[0].Dictionary.Get<PdfDictionary>(PdfName.Get("Resources"))?.Get<PdfDictionary>(PdfName.Get("Font"));
        if (fonts is null)
        {
            return "";
        }

        foreach (PdfName key in fonts.Keys.OrderBy(k => k.ToString(), StringComparer.Ordinal))
        {
            PdfDictionary? font = fonts.Get<PdfDictionary>(key);
            kinds.Append(font?.GetName(PdfName.Get("Subtype"))?.ToString()?.TrimStart('/')).Append(' ');
        }

        return kinds.ToString().Trim();
    }

    // ----- Type 1 (Type 1 spec; PLRM 5.5) -----

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 0)]
    [InlineData(true, -1)]
    [InlineData(false, 1)]
    public void Type1FontsBecomeEmbeddedText(bool binary, int lenIV)
    {
        string program = PostScriptTestFonts.Type1(binary: binary, lenIV: lenIV) + "/EgapTest findfont 50 scalefont setfont 72 600 moveto (AB) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Empty(pdf.Warnings);
        Assert.Equal("AB", Text(pdf));
        Assert.Equal("Type0", FontSubtypes(pdf));
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 132, 792 - 600) > 300);
    }

    [Fact]
    public void Type1WidthsComeFromHsbw()
    {
        // PLRM 8.2 stringwidth (p.699): the advance of each glyph, A 600 and B 500 units.
        string output = Output(PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont (AB) stringwidth exch = = (A) stringwidth pop =\n");
        Assert.Equal("11.0\n0.0\n6.0\n", output);
    }

    [Fact]
    public void CompletedEmbeddedType1FontsGetAFidWhenRegistered()
    {
        // PLRM 8.2 definefont (p.569): the font a Type 1 program defines gets a FID of type fonttype.
        Assert.Equal("fonttype\ntrue\n", Output(PostScriptTestFonts.Type1() + "/EgapTest findfont dup /FID get type = FontDirectory /EgapTest known =\n"));
    }

    [Fact]
    public void EexecSectionsRunWithSystemdictOnTop()
    {
        // Type 1 spec 7.2: eexec begins systemdict; the font's definitions still reach FontDirectory, and the dictionary
        // stack is as it was afterwards.
        Assert.Equal("3\n", Output("countdictstack pop " + PostScriptTestFonts.Type1() + "countdictstack =\n"));
    }

    [Fact]
    public void SeacComposesBaseAndAccent()
    {
        // Type 1 spec 6.4: seac draws A and the acute 150 units right; charpath's box reaches the accent (900 units up).
        string output = Output(PostScriptTestFonts.Type1() + "/EgapTest 100 selectfont 0 0 moveto (a) false charpath pathbbox 4 { round 4 1 roll } repeat = = = =\n");
        Assert.Equal("85\n55\n0\n5\n", output.Replace("\n", "\n", StringComparison.Ordinal).Replace(".0", "", StringComparison.Ordinal));
    }

    [Fact]
    public void FlexAndHintReplacementGiveOutlines()
    {
        // Type 1 spec 8.1 and 8.3: flex points become two curves, hint replacement only changes hints.
        string flex = Output(PostScriptTestFonts.Type1() + "/EgapTest 100 selectfont 0 0 moveto (F) false charpath pathbbox 4 { round 4 1 roll } repeat = = = =\n");
        Assert.Equal("30\n45\n0\n5\n", flex.Replace(".0", "", StringComparison.Ordinal));
        string hints = Output(PostScriptTestFonts.Type1() + "/EgapTest 100 selectfont 0 0 moveto (H) false charpath pathbbox 4 { round 4 1 roll } repeat = = = =\n");
        Assert.Equal("50\n55\n0\n5\n", hints.Replace(".0", "", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingGlyphsUseNotdef()
    {
        // PLRM 5.3: a name the font has no charstring for shows .notdef, here 250 units wide.
        Assert.Equal("2.5\n", Output(PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont (y) stringwidth pop =\n"));
    }

    [Fact]
    public void StandardEncodingGlyphNamesHaveUnicodeText()
    {
        string program = PostScriptTestFonts.Type1("EgapStd", standardEncoding: true) + "/EgapStd 40 selectfont 72 600 moveto (A'B) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("A\u2019B", Text(pdf));
    }

    [Fact]
    public void ActualTextUsesTheSelectedEncodingAndOmitsUnknownNames()
    {
        // Codes go through the font's own Encoding (97 is Aacute here); a name outside the glyph list gives no text.
        string program = PostScriptTestFonts.Type1() + "/EgapTest 40 selectfont 72 600 moveto (AaxB) show showpage\n";
        using PdfDocument pdf = Convert(program);
        string text = Text(pdf).Normalize(NormalizationForm.FormC);
        Assert.True(text == "A\u00c1B", string.Join(" ", text.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))));
    }

    [Fact]
    public void TruncatedEexecKeepsThePage()
    {
        string program = "0 0 72 72 rectfill\n" + PostScriptTestFonts.Type1(truncateAt: 300) + "showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void ALongStringOfOneCharacterFitsInLinearTime()
    {
        string program = PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont 0 0 moveto 200000 string dup 0 1 199999 { 65 put dup } for pop show currentpoint pop =\n";
        Assert.Equal("1200000.0\n", Output(program).Replace("1.2e+06", "1200000.0", StringComparison.Ordinal));
    }

    [Fact]
    public void ALongStringOfType1GlyphsRunsOutOfTheBudget()
    {
        string program = PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont 0 0 moveto 1000000 string dup 0 1 999999 { 65 put dup } for pop { dup show } loop\n";
        Assert.Throws<PdfLimitException>(() => Run(program, maxSteps: 5_000_000));
    }

    [Fact]
    public void RepeatedEexecFontSearchesChargeTheWork()
    {
        // A program that runs the same font's eexec section again and again pays for each run.
        string font = PostScriptTestFonts.Type1();
        string program = "/F (" + font.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)
            + ") def { F cvx exec } loop\n";
        Assert.Throws<PdfLimitException>(() => Run(program, maxSteps: 2_000_000));
    }

    [Fact]
    public void HostileCharStringsStayBounded()
    {
        // A charstring that calls itself through its own Subr: the converter's depth and operation limits end it.
        byte[] loop = PostScriptTestFonts.Cs(0, "callsubr");
        string hex = System.Convert.ToHexString(loop);
        string program = "/H << /FontType 1 /FontName /H /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 0 0] /PaintType 0 /Encoding StandardEncoding\n"
            + "/Private << /lenIV -1 /Subrs [<" + hex + ">] >> /CharStrings << /.notdef <8BF7"
            + "0D0E> /A <8BF70D" + hex + "0E> >> >> definefont 10 scalefont setfont 0 0 moveto (A) show (ok) print\n";
        Assert.Equal("ok", Output(program));
    }

    // ----- CFF (5176) -----

    [Fact]
    public void CffFontsFromStartData()
    {
        string program = PostScriptTestFonts.CffFontSet("EgapCff") + "/EgapCff findfont 50 scalefont setfont 72 600 moveto (AB) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("AB", Text(pdf));
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 132, 792 - 600) > 300);
    }

    [Fact]
    public void CffFontsMeasureLikeTheirType1Source()
    {
        Assert.Equal("11.0\n", Output(PostScriptTestFonts.CffFontSet("EgapCff") + "/EgapCff 10 selectfont (AB) stringwidth pop =\n"));
    }

    // ----- Type 42 (5012) and CIDFontType 2 -----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamagedFontProgramsNeverThrow(bool cff)
    {
        // Found by fuzzing: a damaged CFF INDEX or charstring stopped the subset, and with it the conversion.
        string font = cff ? PostScriptTestFonts.CffFontSet("EgapCff") : PostScriptTestFonts.Type1("EgapCff", binary: true);
        string program = font + "/EgapCff 40 selectfont 72 600 moveto (AaFHB) show (AB) false charpath fill showpage\n";
        byte[] good = Encoding.Latin1.GetBytes(program);
        for (int i = 0; i < font.Length; i++)
        {
            foreach (byte flip in (byte[])[0x01, 0x80])
            {
                byte[] bad = [.. good];
                bad[i] ^= flip;
                using PdfDocument pdf = PdfDocument.FromPostScript(bad, new PdfPostScriptOptions { MaxSteps = 100_000 });
                using MemoryStream saved = new();
                pdf.Save(saved);
            }
        }
    }

    [Fact]
    public void Type42FontsDrawTrueTypeGlyphs()
    {
        string program = PostScriptTestFonts.Type42() + "/NotoT42 findfont 50 scalefont setfont 72 600 moveto (AB) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("AB", Text(pdf));
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 140, 792 - 600) > 300);
    }

    [Fact]
    public void Type42CharStringsPickTheGlyphs()
    {
        // 5012 section 4.4: the glyph index is the CharStrings entry's, not what the post or cmap table gives the name.
        byte[] noto = PostScriptTestFonts.NotoSans;
        ushort i = PostScriptTestFonts.GlyphOf(noto, 'i'), m = PostScriptTestFonts.GlyphOf(noto, 'M');
        static string font(string name, string charStrings) => $"/{name} << /FontType 42 /FontName /{name} /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0] /Encoding 256 array 0 1 255 {{1 index exch /.notdef put}} for dup 65 /A put dup 66 /G12 put /CharStrings << /.notdef 0 {charStrings} >> /sfnts sf >> definefont pop\n";
        string program = "/sf " + PostScriptTestFonts.Sfnts(noto) + " def\n"
            + font("One", $"/A {i} /G12 {m}") + font("Two", $"/A {m} /G12 {i}") + font("Three", "/B 1")
            + PostScriptTestFonts.Type42("Ref").Replace("/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 65 /A put dup 66 /B put", "/Encoding StandardEncoding", StringComparison.Ordinal).Replace("/.notdef 0 /A", $"/.notdef 0 /i {i} /M {m} /A", StringComparison.Ordinal)
            + "/w { 1000 selectfont stringwidth pop } def\n"
            + "(A) /One w (i) /Ref w eq = (B) /One w (M) /Ref w eq = (A) /Two w (M) /Ref w eq = (B) /Two w (i) /Ref w eq =\n"
            + "(A) /Three w (\\001) /Ref w eq =\n";
        Assert.Equal("true\ntrue\ntrue\ntrue\ntrue\n", Output(program));
        using PdfDocument pdf = Convert(program + "/Two 50 selectfont 72 600 moveto (A) show showpage\n");
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 140, 792 - 600) > 300);
    }

    [Fact]
    public void CidFontsSharingTheirTablesKeepTheirOwnMaps()
    {
        byte[] noto = PostScriptTestFonts.NotoSans;
        ushort i = PostScriptTestFonts.GlyphOf(noto, 'i'), m = PostScriptTestFonts.GlyphOf(noto, 'M');
        static string font(string name, int offset) => $"/{name} << /CIDFontType 2 /CIDFontName /{name} /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0] /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDCount 9 /GDBytes 2 /CIDMap {offset} /CharStrings << /.notdef 0 >> /Encoding [] /sfnts sf >> /CIDFont defineresource pop /{name}H /Identity-H [/{name}] composefont pop\n";
        string program = "/sf " + PostScriptTestFonts.Sfnts(noto) + " def\n" + font("CI", i - 1) + font("CM", m - 1)
            + "/CIH 10 selectfont <0001> stringwidth pop /CMH 10 selectfont <0001> stringwidth pop 2 mul lt =\n/CIH 10 selectfont <0001> stringwidth pop 2 mul /CMH 10 selectfont <0001> stringwidth pop lt =\n";
        Assert.Equal("true\ntrue\n", Output(program));
    }

    [Fact]
    public void AMissingGlyphIsMissingEveryTime()
    {
        PsOutlineFace face = new(Typeface.FromMemory(PostScriptTestFonts.NotoSans), 1) { IsSubstitute = true, CidToGlyph = static cid => cid == 5 ? 0 : cid };
        for (int i = 0; i < 3; i++)
        {
            Assert.False(face.TryGlyph("nosuchglyph", out ushort glyph));
            Assert.Equal(0, glyph);
            Assert.True(face.TryGlyph("A", out glyph));
            Assert.NotEqual(0, glyph);
            Assert.False(face.TryGlyph(5, out _));
            Assert.True(face.TryGlyph(6, out _));
            Assert.True(face.TryGlyph(0, out _));
        }

        face.AddName("nosuchglyph", 7);
        Assert.True(face.TryGlyph("nosuchglyph", out ushort added));
        Assert.Equal(7, added);

        // Shown twice, a glyph a substitute font lacks still draws nothing.
        using PdfDocument pdf = Convert("/Helvetica findfont dup length dict copy begin /Encoding 256 array 0 1 255 { 1 index exch /nosuchglyph put } for def currentdict end\n/H2 exch definefont 60 scalefont setfont 72 600 moveto (AAAA) show showpage\n");
        Assert.Equal(0, DarkPixels(pdf, 0, 0, 612, 792));
    }

    [Fact]
    public void JobsWithoutLimitsDrawEveryGlyph()
    {
        PdfPostScriptOptions unlimited = new() { MaxSteps = long.MaxValue, MaxMemory = long.MaxValue };
        string type1 = PostScriptTestFonts.Type1("EgapOne") + "/EgapOne 40 selectfont 72 600 moveto (AB) show showpage\n";
        string cid = PostScriptTestFonts.CidType0() + PostScriptTestFonts.CMap() + "/CidH /EgapTest-H [/EgapCID] composefont 40 scalefont setfont 72 600 moveto (AB) show showpage\n";
        foreach (string program in (string[])[type1, cid])
        {
            using PdfDocument pdf = Convert(program, unlimited), usual = Convert(program);
            Assert.Empty(pdf.Warnings);
            int dark = DarkPixels(pdf, 0, 0, 612, 792);
            Assert.True(dark > 300);
            Assert.Equal(DarkPixels(usual, 0, 0, 612, 792), dark);
        }

        // Image data too large to count ends the job instead of wrapping its steps around, also when it is only passed over.
        using PdfDocument image = Convert("nulldevice /DeviceGray setcolorspace 70 { { << /ImageType 1 /Width 2147483647 /Height 2147483647 /BitsPerComponent 16 /ImageMatrix [1 0 0 1 0 0] /Decode [0 1] /DataSource (a) >> image } stopped pop } repeat (done) = showpage\n", unlimited);
        Assert.Contains(image.Warnings, w => w.Code == PdfWarningCode.PostScriptLimitReached);
    }

    // ----- limits on data a small program asks for many times -----

    private static void StopsAtALimit(string program, string error, long maxSteps = 50_000_000)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        string? stopped;
        try
        {
            (_, PostScriptJobResult result, _, PdfDocument pdf) = Run(program, maxSteps);
            pdf.Dispose();
            stopped = result.ErrorName;
        }
        catch (PdfLimitException limit)
        {
            // The job's own limits end it, as PostScriptConverter expects.
            stopped = limit.Limit;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(error, stopped);
        Assert.True(allocated < 1L << 30, $"The job made {allocated:N0} bytes.");
    }

    [Theory]
    [InlineData("8 536870912")] // 512 MB
    [InlineData("2147483647 12")] // more bytes than an int counts
    [InlineData("2147483647 2147483647")]
    public void HugeImageMasksStopBeforeTheirBufferIsMade(string size)
    {
        StopsAtALimit($"{size} true [1 0 0 1 0 0] (a) imagemask\n", "limitcheck");
        using PdfDocument pdf = Convert($"{size} true [1 0 0 1 0 0] (a) imagemask showpage\n", new PdfPostScriptOptions { MaxMemory = 64 << 20 });
        Assert.Contains(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
    }

    [Fact]
    public void ImageRowsTooLongToCountStop()
    {
        using PdfDocument pdf = Convert("/DeviceRGB setcolorspace << /ImageType 1 /Width 2147483647 /Height 2147483647 /BitsPerComponent 16 /ImageMatrix [1 0 0 1 0 0] /Decode [0 1 0 1 0 1] /DataSource (a) >> image showpage\n");
        Assert.Contains(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
    }

    // Fonts whose entries all share one 65,535-byte string: each entry is decrypted into a copy of its own.
    [Theory]
    [InlineData("/Big << /FontType 1 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 0 0] /Encoding StandardEncoding /Private << /lenIV 4 >> /CharStrings 20000 dict dup /.notdef s put 0 1 19999 { 1 index exch 10 string cvs cvn s put } for >> definefont pop /Big 10 selectfont (A) stringwidth")]
    [InlineData("/Big << /FontType 1 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 0 0] /Encoding StandardEncoding /Private << /lenIV 4 /Subrs 20000 array 0 1 19999 { 1 index exch s put } for >> /CharStrings << /.notdef s >> >> definefont pop /Big 10 selectfont (A) stringwidth")]
    [InlineData("/Big << /FontType 42 /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0] /Encoding StandardEncoding /CharStrings << /.notdef 0 >> /sfnts 60000 array 0 1 59999 { 1 index exch s put } for >> definefont pop /Big 10 selectfont (A) stringwidth")]
    public void FontsSharingOneLargeStringStopAtTheMemoryLimit(string font)
    {
        StopsAtALimit("/s 65535 string def\n" + font + "\n", "MaxMemory");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CidMapsWhoseEntriesOverlapStopAtTheMemoryLimit(bool subrs)
    {
        // Offsets alternating 0, N, 0, N: every other CID (or Subrs entry) is all of the glyph data.
        const int Count = 20000, Width = 5;
        byte[] data = new byte[(Count + 2) * Width];
        for (int cid = 0; cid < Count + 2; cid++)
        {
            int offset = cid % 2 == 0 ? 0 : data.Length;
            (data[(cid * Width) + 1], data[(cid * Width) + 2], data[(cid * Width) + 3], data[(cid * Width) + 4]) = ((byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset);
        }

        string priv = subrs ? $"/lenIV -1 /SubrMapOffset 0 /SDBytes {Width - 1} /SubrCount {Count}" : "/lenIV -1";
        if (subrs)
        {
            for (int n = 0; n < Count; n++)
            {
                int offset = n % 2 == 0 ? 0 : data.Length;
                (data[n * 4], data[(n * 4) + 1], data[(n * 4) + 2], data[(n * 4) + 3]) = ((byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset);
            }
        }

        string program = "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /Over def /CIDFontType 0 def\n"
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def /FontBBox [0 0 0 0] def /FontMatrix [1 0 0 1 0 0] def\n"
            + $"/CIDMapOffset 0 def /FDBytes 1 def /GDBytes 4 def /CIDCount {Count} def\n"
            + $"/FDArray [ << /FontType 1 /FontMatrix [.001 0 0 .001 0 0] /PaintType 0 /Private << {priv} >> >> ] def\n"
            + $"(Binary) {data.Length} StartData " + Encoding.Latin1.GetString(data) + "\n/OverH /Identity-H [/Over] composefont 10 scalefont setfont <0001> stringwidth\n";
        StopsAtALimit(program, "MaxMemory");
    }

    [Fact]
    public void ANegativeCidMapOffsetLeavesGlyphsOut()
    {
        string program = PostScriptTestFonts.CidType0().Replace("/CIDMapOffset 0 def", "/CIDMapOffset -1 def", StringComparison.Ordinal);
        Assert.Equal("done\n", Output(program + "/OffH /Identity-H [/EgapCID] composefont 10 scalefont setfont <0022> stringwidth pop pop (done) =\n"));
    }

    [Theory]
    [InlineData("gsave fill grestore")]
    [InlineData("gsave stroke grestore")]
    [InlineData("0 0 9 9 rectfill")]
    public void PathsPaintedAgainAndAgainUnderCharpathStop(string paint)
    {
        // The path has 400,001 points and is gathered 1,000 times; a rectangle has 4 and is gathered 600,000 times.
        string program = "/Again << /FontType 3 /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding /BuildChar { pop pop 1 0 setcharwidth 0 0 moveto 400000 { 1 1 rlineto } repeat\n"
            + (paint.Contains("rectfill", StringComparison.Ordinal) ? "600000 { " : "1000 { ") + paint + " } repeat } >> definefont pop\n/Again 10 selectfont 0 0 moveto (A) false charpath\n";
        StopsAtALimit(program, "limitcheck");
    }

    private static string ChainOfCMaps(int count)
    {
        return "/name { 12 string dup 0 (M) putinterval dup 1 4 -1 roll 10 string cvs putinterval cvn } def\n/n 0 def\n/CIDInit /ProcSet findresource begin\n"
            + $"0 1 {count} {{ 12 dict begin /n exch def begincmap /CIDSystemInfo [null] def /CMapType 1 def /CMapName n name def n 0 gt {{ n 1 sub name usecmap }} {{ 1 begincodespacerange <00> <FF> endcodespacerange 0 usefont 1 beginbfchar <41> /i endbfchar }} ifelse endcmap CMapName currentdict /CMap defineresource pop end }} for end\n"
            + $"/Chain {count} /CIDInit /ProcSet findresource pop name [/Helvetica] composefont 10 scalefont setfont (A) stringwidth pop 100 mul round 100 div =\n";
    }

    [Fact]
    public void CMapsBuildOnOneAnotherOnlySoDeep()
    {
        Assert.Equal("2.22\n", Output(ChainOfCMaps(32)));
        StopsAtALimit(ChainOfCMaps(60_000), "limitcheck");
    }

    [Fact]
    public void RearrangedFontsBuildOnOneAnotherOnlySoDeep()
    {
        StopsAtALimit(TwoFontCMap + """
            /CIDInit /ProcSet findresource begin 10 dict begin /prev /EF def
            1 1 1000 { 10 string cvs cvn /next exch def next [prev /Courier] beginrearrangedfont endrearrangedfont /prev next def } for

            """, "limitcheck");
    }

    [Fact]
    public void CMapEntriesThatHoldThemselvesOrLargeStringsAreBounded()
    {
        string start = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Self def\n";
        Assert.Equal("done\n", Output(start + "/a 1 array def a 0 a put 1 beginbfrange <00> <01> a endbfrange endcmap end end (done) =\n"));
        Assert.Equal("done\n", Output(start + "/s 65535 string def 400 { 1 beginbfrange <00> <FF> [ 250 { s } repeat ] endbfrange } repeat endcmap end end (done) =\n"));
        Assert.Equal("undefined\n", Output("/CIDInit /ProcSet findresource begin { /Identity-H usecmap } stopped { $error /errorname get = } if\n"));
    }

    [Fact]
    public void Type42AdvancesComeFromHmtx()
    {
        string output = Output(PostScriptTestFonts.Type42() + "/NotoT42 1000 selectfont (A) stringwidth pop round cvi =\n");
        Assert.True(int.Parse(output.Trim(), CultureInfo.InvariantCulture) is > 500 and < 800, output);
    }

    [Fact]
    public void CidFontType2ShowsGlyphIds()
    {
        byte[] noto = PostScriptTestFonts.NotoSans;
        int a = PostScriptTestFonts.GlyphOf(noto, 'A');
        string program = PostScriptTestFonts.CidType2() + "/N2 /Identity-H [/NotoCID2] composefont 50 scalefont setfont 72 600 moveto "
            + string.Create(CultureInfo.InvariantCulture, $"<{a:X4}{a:X4}> show showpage\n");
        using PdfDocument pdf = Convert(program);
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 140, 792 - 600) > 300);
    }

    [Theory]
    [InlineData("100 dict")]
    [InlineData("3000 array")]
    public void GlyphsAddedToAType42FontAreShown(string directory)
    {
        // PLRM 5.9.4: the glyph descriptions are in GlyphDirectory, added before each is first shown, as Windows' driver does.
        (byte[] font, Func<int, byte[]> glyph, _) = PostScriptTestFonts.Incremental();
        int a = PostScriptTestFonts.GlyphOf(PostScriptTestFonts.NotoSans, 'A'), b = PostScriptTestFonts.GlyphOf(PostScriptTestFonts.NotoSans, 'B');
        string program = $"/F << /FontType 42 /FontName /F /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0] /Encoding 256 array 0 1 255 {{1 index exch /.notdef put}} for\n"
            + $"/CharStrings 10 dict dup /.notdef 0 put /GlyphDirectory {directory} dup 0 <{System.Convert.ToHexString(glyph(0))}> put /sfnts {PostScriptTestFonts.Sfnts(font)} >> definefont pop\n";
        string AddGlyph(char c, int g) => string.Create(CultureInfo.InvariantCulture, $"/F findfont dup /GlyphDirectory get {g} <{System.Convert.ToHexString(glyph(g))}> put dup /CharStrings get /{c} {g} put /Encoding get {(int)c} /{c} put\n");
        program += AddGlyph('A', a) + "/F 50 selectfont 72 600 moveto (A) show\n" + AddGlyph('B', b) + "(B) show\n"
            + "save " + AddGlyph('C', b + 1) + "72 500 moveto (C) show restore (C) stringwidth pop (B) stringwidth pop eq = showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.DoesNotContain(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptError);
        Assert.Equal("AB\nC", Text(pdf).Replace("\r", "", StringComparison.Ordinal));
        using PdfDocument whole = Convert(PostScriptTestFonts.Type42() + "/NotoT42 50 selectfont 72 600 moveto (AB) show showpage\n");
        for (int x = 72; x < 140; x += 17)
        {
            int want = DarkPixels(whole, x, 792 - 640, x + 17, 792 - 600);
            Assert.InRange(DarkPixels(pdf, x, 792 - 640, x + 17, 792 - 600), want - 12, want + 12);
        }
    }

    /// <summary>
    /// A font that only gains glyphs while its text is shown, as Windows' driver and Illustrator write them, is embedded once;
    /// one whose glyph is replaced keeps what was shown, in a font of its own.
    /// </summary>
    [Theory]
    [InlineData(42, false, 1)]
    [InlineData(42, true, 2)]
    [InlineData(1, false, 1)]
    [InlineData(1, true, 2)]
    [InlineData(9, false, 1)]
    [InlineData(9, true, 2)]
    public void AFontFilledWhileItsTextIsShownIsEmbeddedOnce(int fontType, bool replace, int fonts)
    {
        string define, show;
        Func<char, char, string> add;
        if (fontType == 42)
        {
            (byte[] font, Func<int, byte[]> glyph, _) = PostScriptTestFonts.Incremental();
            int a = PostScriptTestFonts.GlyphOf(PostScriptTestFonts.NotoSans, 'A');
            define = "/F << /FontType 42 /FontName /F /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0] /Encoding 256 array 0 1 255 {1 index exch /.notdef put} for\n"
                + $"/CharStrings 10 dict dup /.notdef 0 put /GlyphDirectory 100 dict /sfnts {PostScriptTestFonts.Sfnts(font)} >> definefont pop /F 50 selectfont\n";
            add = (c, shape) => string.Create(CultureInfo.InvariantCulture, $"/F findfont dup /GlyphDirectory get {a + c - 'A'} <{System.Convert.ToHexString(glyph(a + shape - 'A'))}> put dup /CharStrings get /{c} {a + c - 'A'} put /Encoding get {(int)c} /{c} put\n");
            show = "({0}) show\n";
        }
        else
        {
            string Hex(char shape) => "<" + System.Convert.ToHexString(PostScriptTestFonts.Glyphs.Single(g => g.Name == shape.ToString()).CharString) + ">";
            string notdef = "<" + System.Convert.ToHexString(PostScriptTestFonts.Glyphs[0].CharString) + ">";
            if (fontType == 1)
            {
                define = $"/F << /FontType 1 /FontName /F /FontMatrix [.001 0 0 .001 0 0] /PaintType 0 /FontBBox [0 0 0 0] /Encoding StandardEncoding /Private << /lenIV -1 >> /CharStrings 10 dict dup /.notdef {notdef} put >> definefont pop /F 50 selectfont\n";
                add = (c, shape) => $"/F findfont /CharStrings get /{c} {Hex(shape)} put\n";
                show = "({0}) show\n";
            }
            else
            {
                // An array: the CIDs come in another order than the glyphs were added in.
                define = $"/F << /CIDFontType 0 /CIDFontName /F /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0] /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDCount 100 /FDBytes 0 /GDBytes 2\n"
                    + $"/FDArray [<< /FontType 1 /FontMatrix [.001 0 0 .001 0 0] /PaintType 0 /Private << /lenIV -1 >> >>] /GlyphDirectory 100 array dup 0 {notdef} put >> /CIDFont defineresource pop /C /Identity-H [/F] composefont 50 scalefont setfont\n";
                add = (c, shape) => string.Create(CultureInfo.InvariantCulture, $"/F /CIDFont findresource /GlyphDirectory get {100 - c} {Hex(shape)} put\n");
                show = "<00{0}> show\n";
            }
        }

        string Show(char c) => string.Format(CultureInfo.InvariantCulture, show, fontType == 9 ? (100 - c).ToString("X2", CultureInfo.InvariantCulture) : c);
        string second = replace ? add('A', 'B') + Show('A') : add('B', 'B') + Show('B');
        using PdfDocument pdf = Convert(define + "72 600 moveto\n" + add('A', 'A') + Show('A') + "72 500 moveto " + second + "72 400 moveto " + Show('A') + "showpage\n");
        using MemoryStream saved = new();
        pdf.Save(saved);
        using PdfDocument opened = PdfDocument.Open(saved.ToArray());
        Assert.Equal(fonts, opened.Pages[0].Resources!.Get<PdfDictionary>("Font")!.Count);
        using PdfDocument whole = Convert(define + add('A', 'A') + add('B', 'B') + "72 600 moveto " + Show('A') + "72 500 moveto " + Show('B') + "72 400 moveto " + Show(replace ? 'B' : 'A') + "showpage\n");
        using Raster<Rgba8> got = opened.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }), want = whole.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.True(DarkPixels(whole, 72, 792 - 640, 200, 792 - 500) > 200);
        for (int y = 0; y < want.Height; y++)
        {
            Assert.True(want.Row(y).SequenceEqual(got.Row(y)), $"row {y}");
        }
    }

    [Theory]
    [InlineData(0, 0, "")] // no metrics anywhere: only drawn
    [InlineData(2, 0, "A 0")]
    [InlineData(4, 0, "A 0")]
    [InlineData(4, 1, "0 -900")]
    public void MetricsInFrontOfAGlyphDirectorysGlyphs(int metricsCount, int wmode, string advance)
    {
        // Supplement 3010 and 3011, 5.1.3: MetricsCount 2 puts the width and left side bearing in front, 4 the vertical two before them.
        (byte[] font, Func<int, byte[]> glyph, Func<int, byte[]> metrics) = PostScriptTestFonts.Incremental(metrics: false);
        byte[] noto = PostScriptTestFonts.NotoSans;
        int a = PostScriptTestFonts.GlyphOf(noto, 'A');
        string prefix = (metricsCount == 4 ? "03840032" : "") + (metricsCount >= 2 ? System.Convert.ToHexString(metrics(a)) : "");
        string program = "/C << /CIDFontType 2 /CIDFontName /C /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0] /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDCount 9999 /GDBytes 2\n"
            + string.Create(CultureInfo.InvariantCulture, $"/CIDMap << 7 {a} >> /MetricsCount {metricsCount} /GlyphDirectory << {a} <{prefix}{System.Convert.ToHexString(glyph(a))}> >> /CharStrings << /.notdef 0 >> /Encoding []\n")
            + $"/sfnts {PostScriptTestFonts.Sfnts(font)} >> /CIDFont defineresource pop /CH /Identity-{(wmode == 0 ? "H" : "V")} [/C] composefont pop /CH 1000 selectfont\n";
        string width = Output(PostScriptTestFonts.Type42() + "/NotoT42 1000 selectfont (A) stringwidth pop round cvi =").Trim();
        if (metricsCount > 0)
        {
            Assert.Equal(advance.Replace("A", width, StringComparison.Ordinal), Output(program + "<0007> stringwidth exch round cvi = round cvi =").Trim().Replace("\n", " ", StringComparison.Ordinal));
        }

        using PdfDocument pdf = Convert(program + "72 600 moveto <0007> show showpage\n");
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.True(DarkPixels(pdf, 0, 0, 612, 792) > 20_000, "The glyph is not drawn.");
    }

    [Fact]
    public void DamagedIncrementalFontsDoNotStopTheJob()
    {
        (byte[] font, Func<int, byte[]> glyph, _) = PostScriptTestFonts.Incremental();
        int a = PostScriptTestFonts.GlyphOf(PostScriptTestFonts.NotoSans, 'A');
        for (int cut = 0; cut < 60; cut++)
        {
            byte[] bad = (byte[])font.Clone();
            bad[(cut * 7) % 140] ^= (byte)(0x80 | cut);
            byte[] sent = cut % 3 == 0 ? bad[..(cut * font.Length / 60)] : bad;
            string program = $"/F << /FontType 42 /FontName /F /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0] /Encoding 256 array 0 1 255 {{1 index exch /A put}} for\n"
                + string.Create(CultureInfo.InvariantCulture, $"/CharStrings << /.notdef 0 /A {a} >> /MetricsCount {cut % 5} /GlyphDirectory << {a} <{System.Convert.ToHexString(glyph(a)[..(cut % 20)])}> 0 7 -4 (x) >> /sfnts {PostScriptTestFonts.Sfnts(sent)} >> definefont pop\n")
                + "/F 50 selectfont 72 600 moveto (A) show 0 0 5 5 rectfill showpage\n";
            using PdfDocument pdf = Convert(program);
            Assert.Single(pdf.Pages);
            using MemoryStream saved = new();
            pdf.Save(saved);
        }
    }

    // ----- CIDFonts and CMaps (5014; PLRM 5.11) -----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CidFontsThroughCMaps(bool hex)
    {
        string program = PostScriptTestFonts.CidType0(hex: hex) + PostScriptTestFonts.CMap()
            + "/EgapCIDT /EgapTest-H [/EgapCID] composefont 50 scalefont setfont 72 600 moveto (AB) show\n"
            + "/EgapCIDI /Identity-H [/EgapCID] composefont 50 scalefont setfont 72 500 moveto <00220023> show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("AB\nAB", Text(pdf).Replace("\r", "", StringComparison.Ordinal));
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 132, 792 - 600) > 300);
    }

    [Fact]
    public void HexStartDataEndsAtItsBracket()
    {
        (string output, PostScriptJobResult result, _, PdfDocument pdf) = Run(PostScriptTestFonts.CidType0(hex: true) + "(done) print\n");
        pdf.Dispose();
        Assert.True(result.Succeeded, $"{result.ErrorName} {result.Command} {output}");
    }

    [Fact]
    public void CidFontsAreCidFontResources()
    {
        Assert.Equal("true\n9\n", Output(PostScriptTestFonts.CidType0() + "/EgapCID /CIDFont resourcestatus { pop pop true } { false } ifelse = /EgapCID /CIDFont findresource /FontType get =\n"));
    }

    [Fact]
    public void VerticalCidTextRunsDownFromItsVerticalOrigin()
    {
        // PLRM 5.11.4: WMode 1 advances by w1 (0 -1000 by default), and glyphs hang from the vertical origin.
        string output = Output(PostScriptTestFonts.CidType0() + "/V /Identity-V [/EgapCID] composefont 50 scalefont setfont 100 600 moveto <00220023> show currentpoint exch = =\n");
        Assert.Equal("100.0\n500.0\n", output);
    }

    [Fact]
    public void ComposefontWithACMapDictionary()
    {
        string output = Output(PostScriptTestFonts.CidType0() + PostScriptTestFonts.CMap("EgapV-V", 1)
            + "/C /EgapV-V /CMap findresource [/EgapCID] composefont dup /WMode get = /FMapType get =\n");
        Assert.Equal("1\n9\n", output);
    }

    [Fact]
    public void Type0FontsOfFMapType2And8()
    {
        string program = PostScriptTestFonts.Type1() + "/T0 << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 2 /Encoding [0 1] /FDepVector [/EgapTest findfont /Helvetica findfont] >> definefont pop\n"
            + "/T8 << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 8 /Encoding [0 1] /FDepVector [/EgapTest findfont /Helvetica findfont] >> definefont pop\n"
            + "/T0 10 selectfont <0041 0142> stringwidth pop =\n/T8 10 selectfont (A\\016B\\017A) stringwidth pop =\n";
        Assert.Equal("12.67\n18.67\n", Output(program));
    }

    // Helvetica's A is 6.67, Courier's 6, Symbol's 7.22 and Times' 7.22 wide at 10 points.
    private const string Composites = """
        /H /Helvetica findfont def /C /Courier findfont def /Y /Symbol findfont def /T /Times-Roman findfont def
        /mk { dup /FontType 0 put dup /FontMatrix known not { dup /FontMatrix [1 0 0 1 0 0] put } if definefont pop } bind def
        /w { { exch 10 selectfont stringwidth exch 100 mul round 100 div = pop } stopped { clear $error /errorname get = } if } bind def
        /F2 << /FMapType 2 /Encoding [0 1] /FDepVector [H C] >> mk
        /F3 << /FMapType 3 /Encoding [0 1 2] /FDepVector [H C Y] >> mk
        /F3E << /FMapType 3 /EscChar 65 /Encoding [0 1] /FDepVector [H C] >> mk
        /F4 << /FMapType 4 /Encoding [0 1] /FDepVector [H C] >> mk
        /F5 << /FMapType 5 /Encoding [0 1 2] /FDepVector [H C Y] >> mk
        /F6 << /FMapType 6 /SubsVector <00 41 10> /Encoding [0 1 2] /FDepVector [H C Y] >> mk
        /F62 << /FMapType 6 /SubsVector <01 0100 0040> /Encoding [0 1 2] /FDepVector [H C Y] >> mk
        /F7 << /FMapType 7 /Encoding 258 array 0 1 257 { 1 index exch 0 put } for dup 1 1 put dup 257 2 put /FDepVector [H C Y] >> mk
        /F8 << /FMapType 8 /ShiftIn 60 /ShiftOut 62 /Encoding [0 1] /FDepVector [H C] >> mk
        /N22 << /FMapType 2 /Encoding [0 1] /FDepVector [Y /F2 findfont] >> mk
        /N24 << /FMapType 2 /Encoding [0 1] /FDepVector [Y /F4 findfont] >> mk
        /N33 << /FMapType 3 /Encoding [0 1 2] /FDepVector [T /F3 findfont C] >> mk
        /N32 << /FMapType 3 /Encoding [0 1] /FDepVector [T /F2 findfont] >> mk
        /N82 << /FMapType 8 /Encoding [0 1] /FDepVector [T /F2 findfont] >> mk
        /Nm << /FMapType 2 /FontMatrix [2 0 0 2 0 0] /Encoding [0 1] /FDepVector [Y /F2 findfont] >> mk

        """;

    [Theory]
    [InlineData("/F2 <0041 0141>", "12.67")] // 8/8 (PLRM table 5.9)
    [InlineData("/F2 <0341>", "rangecheck")] // past the Encoding
    [InlineData("/F2 <00>", "rangecheck")] // cut short
    [InlineData("/F3 <41 FF01 41 41 FF02 41>", "25.89")] // escape: the font stays selected
    [InlineData("/F3 <FF03 41>", "rangecheck")]
    [InlineData("/F3 <41 FF>", "rangecheck")]
    [InlineData("/F3E <42 41 01 42>", "12.67")] // EscChar
    [InlineData("/F4 <41 C1 C2>", "18.67")] // 1/7
    [InlineData("/F5 <0041 00C1 0141>", "19.89")] // 9/7
    [InlineData("/F5 <0041 00>", "rangecheck")]
    [InlineData("/F5 <0201>", "rangecheck")]
    [InlineData("/F6 <40 41 50 51 61>", "27.15")] // SubsVector, one byte
    [InlineData("/F62 <0041 0101 0181>", "19.89")] // SubsVector, two bytes
    [InlineData("/F62 <0041 01>", "rangecheck")]
    [InlineData("/F7 <41 FF01 41 FFFF01 41>", "19.89")] // double escape: 1 + 256
    [InlineData("/F7 <FFFF>", "rangecheck")]
    [InlineData("/F8 <41 3E 41 3C 41>", "19.34")] // shift, with codes of its own
    [InlineData("/N22 <0041 010041 010141>", "19.89")] // nested: the code stands for the descendant's first byte (5.10.3)
    [InlineData("/N22 <0100>", "rangecheck")]
    [InlineData("/N24 <0041 0141 01C1>", "19.89")]
    [InlineData("/N33 <41 FF01 41>", "13.89")]
    [InlineData("/N33 <41 FF01 FF01 41>", "13.22")] // an escape selects in the nearest escape-mapped font
    [InlineData("/N33 <41 FF01 FF01 41 FFFF02 41>", "19.22")] // two ascend to its parent
    [InlineData("/N32 <41 FF01 0041 0141>", "19.89")]
    [InlineData("/N82 <41 0E 0041 0141 0F 41>", "27.11")]
    [InlineData("/Nm <0041 010041 010141>", "39.78")]
    public void EveryFMapTypeSelectsItsDescendants(string fontAndText, string expected)
    {
        Assert.Equal(expected + "\n", Output(Composites + fontAndText + " w\n"));
    }

    [Fact]
    public void TwoEscapesWithoutAParentShowTheEscapeCodeInFontZero()
    {
        // PLRM 5.10.3: font 0 is chosen and the byte passed down to it. Helvetica has no code 255, so its .notdef is shown.
        Assert.Equal("15.45\n", Output(Composites + "/F3 <FF01 41 FF FF 41> w\n"));
    }

    [Fact]
    public void CompositeFontsPassTheirMatrixDownAndGetTheirCodes()
    {
        // PLRM 5.10.2 and 5.10.3: definefont and makefont transform composite descendants, not base fonts.
        Assert.Equal("[2.0 0.0 0.0 2.0 0.0 0.0]\n[6.0 0.0 0.0 6.0 0.0 0.0]\n[0.001 0.0 0.0 0.001 0.0 0.0]\n255\n15\n14\n", Output(Composites + """
            /m { /FontMatrix get == } def
            /Nm findfont /FDepVector get 1 get m
            /Nm findfont 3 scalefont /FDepVector get 1 get m
            /Nm findfont 3 scalefont /FDepVector get 0 get /FontMatrix get [ exch { 1000 mul round 1000 div } forall ] ==
            /F3 findfont /EscChar get =
            /D8 << /FMapType 8 /Encoding [0 1] /FDepVector [H C] >> mk /D8 findfont dup /ShiftIn get = /ShiftOut get =

            """));
    }

    [Fact]
    public void FontsNestToFiveLevelsAndNotIntoThemselves()
    {
        Assert.Equal("6.67\ninvalidfont\ninvalidfont\n", Output(Composites + """
            /L1 << /FMapType 4 /Encoding [0] /FDepVector [H] >> mk
            /L2 << /FMapType 4 /Encoding [0] /FDepVector [/L1 findfont] >> mk
            /L3 << /FMapType 4 /Encoding [0] /FDepVector [/L2 findfont] >> mk
            /L4 << /FMapType 4 /Encoding [0] /FDepVector [/L3 findfont] >> mk
            /L5 << /FMapType 4 /Encoding [0] /FDepVector [/L4 findfont] >> mk
            /L5 (A) w
            { /L6 << /FMapType 4 /Encoding [0] /FDepVector [/L5 findfont] >> mk /L6 findfont 10 scalefont setfont (A) stringwidth } stopped { clear $error /errorname get = } if
            { /LL << /FMapType 4 /Encoding [0] /FDepVector 1 array >> dup dup /FDepVector get 0 3 -1 roll put mk /LL findfont 10 scalefont setfont (A) stringwidth } stopped { clear $error /errorname get = } if

            """));
    }

    // The CMap example of PLRM 5.11.4, with a base font in the CIDFont's place.
    private const string TwoFontCMap = """
        /CIDInit /ProcSet findresource begin 12 dict begin begincmap
        /CIDSystemInfo [null null] def /CMapName /EC def /CMapVersion 1 def /CMapType 1 def /WMode 0 def
        3 begincodespacerange <00> <80> <8140> <9FFC> <A0> <DF> endcodespacerange
        0 usefont 1 beginbfrange <20> <7e> <20> endbfrange
        1 usefont 1 beginusematrix [0 1 -1 0 0 0] endusematrix
        2 beginbfrange <C1> <C3> <63> <A1> <A3> [/A /B /C] endbfrange
        3 beginbfchar <CA> /j <CB> <6B> <CC> <6C> endbfchar
        endcmap currentdict CMapName exch /CMap defineresource pop end end
        /EF /EC [/Helvetica /Times-Roman] composefont pop
        /xy { /EF 10 selectfont stringwidth exch 100 mul round 100 div =only ( ) print 100 mul round 100 div = } bind def

        """;

    [Fact]
    public void CMapsMapCodesToOtherFontsByCodeAndName()
    {
        Assert.Equal("6.67 0\n0 4.44\n0 7.22\n0 2.78\n13.34 6.67\n2.78 0\n", Output(TwoFontCMap.Replace("=only", "20 string cvs print", StringComparison.Ordinal) + "(A) xy <C1> xy <A1> xy <CA> xy <41 A2 41> xy <C4> xy\n").Replace(".0", "", StringComparison.Ordinal));
        using PdfDocument pdf = Convert(TwoFontCMap + "72 700 moveto /EF 20 selectfont <41 42> show 72 600 moveto <A1> show showpage\n");
        string text = Text(pdf);
        Assert.Contains("AB", text);
        Assert.Equal(2, text.Count(c => c == 'A'));
    }

    [Fact]
    public void NotdefMappingsStandInForGlyphsTheCidFontLacks()
    {
        // PLRM 5.11.4, Handling Undefined Characters: <43> maps to a CID without a glyph, so its notdef mapping is used.
        string program = PostScriptTestFonts.CidType0() + """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            /CIDSystemInfo 3 dict dup begin /Registry (Egap) def /Ordering (Test) def /Supplement 0 def end def
            /CMapName /ND def /CMapType 1 def
            1 begincodespacerange <00> <FF> endcodespacerange
            2 begincidchar <41> 1 <43> 60000 endcidchar
            1 beginnotdefrange <42> <43> 1 endnotdefrange
            endcmap currentdict CMapName exch /CMap defineresource pop end end

            """ + $"/NF /ND [/EgapCID] composefont 10 scalefont setfont\n"
            + "<41> stringwidth pop <43> stringwidth pop eq = <41> stringwidth pop <42> stringwidth pop eq = <41> stringwidth pop <44> stringwidth pop eq =\n";
        Assert.Equal("true\ntrue\nfalse\n", Output(program));
    }

    [Fact]
    public void RearrangedFontsPutGlyphsOverATemplate()
    {
        // 5014 section 6: the mappings and matrix are the component's, all other codes the template's.
        string program = TwoFontCMap + """
            /CIDInit /ProcSet findresource begin
            /RF [/EF /Courier] beginrearrangedfont
            1 beginusematrix [2 0 0 1 0 0] endusematrix
            1 usefont 1 beginbfchar <41> /A endbfchar 1 beginbfrange <61> <7a> <61> endbfrange
            { 2 usefont } stopped { pop $error /errorname get = } if
            endrearrangedfont end
            /w { /RF 10 selectfont stringwidth 2 { 100 mul round 100 div exch } repeat exch 20 string cvs print ( ) print = } bind def
            (A) w (B) w (aB) w <A1> w

            """;
        Assert.Equal("rangecheck\n12.0 0.0\n6.67 0.0\n18.67 0.0\n0.0 7.22\n", Output(program));
        Assert.Equal("syntaxerror\n", Output("/CIDInit /ProcSet findresource begin { endrearrangedfont } stopped { $error /errorname get = } if\n"));
    }

    [Fact]
    public void UnencodedCodesInStandardFontsShowNothing()
    {
        // .notdef of the standard fonts is blank and as wide as a space; a substitute's own is a box.
        Assert.Equal("2.78\n2.5\n6.0\n", Output("/w { 10 selectfont (\\001) stringwidth pop 100 mul round 100 div = } def /Helvetica w /Times-Roman w /Courier w\n"));
        using PdfDocument pdf = Convert("/Helvetica 40 selectfont 72 600 moveto (\\001\\002) show /Symbol 40 selectfont /nosuchglyph glyphshow showpage\n");
        Assert.Equal(0, DarkPixels(pdf, 60, 792 - 660, 300, 792 - 560));
    }

    [Fact]
    public void CompositeFontsWithType3DescendantsShowWithoutText()
    {
        string program = Type3 + "/C << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 2 /Encoding [0] /FDepVector [/T3 findfont] >> definefont 20 scalefont setfont\n"
            + "72 600 moveto <00410041> show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("", Text(pdf));
        Assert.True(DarkPixels(pdf, 72, 792 - 620, 100, 792 - 600) > 50);
    }

    // ----- Type 3 (PLRM 5.7) -----

    [Fact]
    public void Type3GlyphsWithColourSpacesAndGraphicsStatesConvert()
    {
        // A coloured glyph that sets a spot colour and overprint gets resources of its own (PLRM 5.7, setcharwidth).
        const string program = "/S << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 500 0 setcharwidth true setoverprint [/Separation /Gold /DeviceCMYK { dup .5 mul exch 0 0 } ] setcolorspace\n"
            + "1 setcolor 50 0 400 400 rectfill } >> definefont pop /S 50 selectfont 72 600 moveto (AB) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Empty(pdf.Warnings);
        Assert.Equal("Type3", FontSubtypes(pdf));
        Assert.True(DarkPixels(pdf, 60, 160, 130, 200) > 0);
    }

    [Fact]
    public void Type3GlyphsWithNumberNamesGiveTheirCodesAsText()
    {
        // dvips names bitmap glyphs by number; the codes of TeX's text fonts are ASCII for letters.
        const string program = "/N << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000]\n"
            + "/Encoding 256 array dup 72 /CA put dup 105 /CX put dup 1 /A1 put\n"
            + "/BuildChar { pop pop 500 0 0 0 400 400 setcachedevice 50 0 300 400 rectfill } >> definefont pop\n"
            + "/N 20 selectfont 72 600 moveto (Hi\\001) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("Hi", Text(pdf));
    }

    [Fact]
    public void KernedBitmapFontWordsStayWhole()
    {
        // As dvips sets TeX: pixel glyph units, each kerned piece its own show; text extraction needs the em in text space.
        const string program = "/P << /FontType 3 /FontMatrix [1 0 0 -1 0 0] /FontBBox [0 0 0 0] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 20 0 0 -30 18 0 setcachedevice 0 -30 18 30 rectfill } >> definefont pop\n"
            + "/P findfont [.12 0 0 -.12 0 0] makefont setfont 72 600 moveto (Univ) show -.24 0 rmoveto (ersit) show\n"
            + "-.24 0 rmoveto (y) show 1.5 0 rmoveto (of) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal("University of", Text(pdf));
    }

    [Fact]
    public void Type3GlyphsBecomeAPdfType3Font()
    {
        using PdfDocument pdf = Convert(Type3 + "/T3 50 selectfont 72 600 moveto (ABA) show showpage\n");
        Assert.Equal("Type3", FontSubtypes(pdf));
        PdfDictionary fonts = pdf.Pages[0].Dictionary.Get<PdfDictionary>(PdfName.Get("Resources"))!.Get<PdfDictionary>(PdfName.Get("Font"))!;
        PdfDictionary font = fonts.Get<PdfDictionary>(fonts.Keys.Single())!;
        PdfDictionary procs = font.Get<PdfDictionary>(PdfName.Get("CharProcs"))!;
        Assert.Equal(2, procs.Keys.Count());
        string uncolored = Encoding.Latin1.GetString(procs.Get<PdfStream>(PdfName.Get("A"))!.GetDecodedBytes());
        string colored = Encoding.Latin1.GetString(procs.Get<PdfStream>(PdfName.Get("B"))!.GetDecodedBytes());
        Assert.StartsWith("600 0 0 0 500 700 d1", uncolored, StringComparison.Ordinal);
        Assert.StartsWith("500 0 d0", colored, StringComparison.Ordinal);
        Assert.Contains("rg", colored, StringComparison.Ordinal);
        Assert.DoesNotContain("rg", uncolored, StringComparison.Ordinal);
        Assert.Equal("ABA", Text(pdf));
    }

    [Fact]
    public void CachedType3GlyphsAreBuiltOncePerGlyph()
    {
        string program = "/n 0 def /T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop /n n 1 add store 500 0 0 0 100 100 setcachedevice 0 0 100 100 rectfill } >> definefont 20 scalefont setfont\n"
            + "72 600 moveto (AAAA) show (A) stringwidth pop pop n =\n";
        Assert.Equal("1\n", Output(program));

        // A setcharwidth glyph may not be cached (PLRM 8.2): its procedure runs for every show.
        Assert.Equal("5\n", Output(program.Replace("0 0 100 100 setcachedevice", "setcharwidth", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("/Helvetica-Bold 60 selectfont")]
    [InlineData("/Helvetica-Bold findfont dup length 2 add dict copy begin /PaintType 2 def /StrokeWidth 200 def /FB currentdict end definefont 60 scalefont setfont")]
    public void TextTakesTheStateOfEachShow(string font)
    {
        // One show after another with nothing painted between: another colour or clip starts new text.
        string program = font + " 1 0 0 setrgbcolor 100 600 moveto (H) show 0 0 1 setrgbcolor 200 600 moveto (H) show\n"
            + "gsave 0 0 1 1 rectclip 300 600 moveto (H) show grestore 0 1 0 setrgbcolor 400 600 moveto (H) show showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Rgba8[] expected = [new(255, 0, 0, 255), new(0, 0, 255, 255), new(255, 255, 255, 255), new(0, 255, 0, 255)];
        for (int i = 0; i < 4; i++)
        {
            Dictionary<Rgba8, int> seen = [];
            for (int y = 792 - 640; y < 792 - 600; y++)
            {
                for (int x = 100 + (i * 100); x < 150 + (i * 100); x++)
                {
                    Rgba8 c = page.GetPixel(x, y);
                    seen[c] = seen.GetValueOrDefault(c) + 1;
                }
            }

            Assert.True(seen.GetValueOrDefault(expected[i]) > 50);
            Assert.True(i == 2 ? seen.Count == 1 : expected.All(c => c == expected[i] || c == expected[2] || !seen.ContainsKey(c)));
        }
    }

    [Theory]
    [InlineData("/Helvetica-Bold", "", "show")]
    [InlineData("/Helvetica-Bold", "", "false charpath fill")]
    [InlineData("/T3", "", "show")]
    [InlineData("/T3", "", "false charpath fill")]
    [InlineData("/CF", "/CF /Identity-H [ << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding /BuildGlyph { pop pop 500 0 0 0 500 700 setcachedevice 0 0 500 700 rectfill } >> /CF3 exch definefont ] composefont pop", "show")]
    public void AFontMatrixMovesItsGlyphs(string name, string define, string show)
    {
        // As Windows drivers select fonts, for text placed by its top: the glyph moves, the advance does not (PLRM 5.4).
        string text = name == "/CF" ? "<00410041>" : "(AA)";
        string moved = Type3 + define + $"\n{name} findfont [50 0 0 50 10 -100] makefont setfont 72 600 moveto {text} {show} showpage\n";
        string plain = Type3 + define + $"\n{name} findfont 50 scalefont setfont 82 500 moveto {text} {show} showpage\n";
        using PdfDocument a = Convert(moved), b = Convert(plain);
        int dark = DarkPixels(b, 82, 792 - 540, 160, 792 - 500);
        Assert.True(dark > 300);
        Assert.Equal(dark, DarkPixels(a, 82, 792 - 540, 160, 792 - 500));
        Assert.Equal(DarkPixels(b, 0, 0, 612, 792), DarkPixels(a, 0, 0, 612, 792));
        Assert.Equal("true\n", Output(Type3 + define + $"\n{name} findfont [50 0 0 50 10 -100] makefont setfont {text} stringwidth pop {name} findfont 50 scalefont setfont {text} stringwidth pop sub abs .001 lt =\n"));
    }

    [Fact]
    public void OneRunKeepsTextInTheSameState()
    {
        using PdfDocument pdf = Convert("/Helvetica 20 selectfont 72 600 moveto 1 0 0 setrgbcolor (one) show gsave 1 0 0 setrgbcolor grestore ( line) show 1 0 0 setrgbcolor ( here) show showpage\n");
        Assert.Equal(1, pdf.Pages[0].GetContent().Count(op => op.Operator == "BT"));
    }

    /// <summary>The colour in the middle of the 20-point square whose lower left corner is at x, 600.</summary>
    private static Rgba8 ColorAt(PdfDocument pdf, int x)
    {
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        return page.GetPixel(x + 10, 792 - 610);
    }

    private static int Type3GlyphCount(PdfDocument pdf)
    {
        PdfDictionary fonts = pdf.Pages[0].Dictionary.Get<PdfDictionary>(PdfName.Get("Resources"))!.Get<PdfDictionary>(PdfName.Get("Font"))!;
        return fonts.Keys.Sum(k => fonts.Get<PdfDictionary>(k)!.Get<PdfDictionary>(PdfName.Get("CharProcs"))!.Count);
    }

    [Theory]
    [InlineData("/BuildChar", "500 0 setcharwidth", 2)]
    [InlineData("/BuildChar { 1 index /Encoding get exch get 1 index /BuildGlyph get exec } /BuildGlyph", "500 0 setcharwidth", 2)]
    [InlineData("/BuildChar", "500 0 0 0 500 500 setcachedevice", 1)]
    [InlineData("/BuildChar", "500 0 0 0 500 500 setcachedevice 0 1 0 setrgbcolor", 1)]
    [InlineData("/BuildChar", "500 0 0 0 500 500 0 0 0 0 setcachedevice2", 1)]
    public void Type3GlyphsTakeTheColourOfEachShow(string build, string width, int glyphs)
    {
        // Red, blue and red again: two glyphs when the colour is the glyph's own, one when it is the text's.
        string program = $"/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding {build} {{ pop pop {width} 0 0 500 500 rectfill }} >> definefont 40 scalefont setfont\n"
            + "1 0 0 setrgbcolor 100 600 moveto (A) show 0 0 1 setrgbcolor 200 600 moveto (A) show 1 0 0 setrgbcolor 300 600 moveto (A) show 400 600 moveto (AA) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Empty(pdf.Warnings);
        Assert.Equal(new Rgba8(255, 0, 0, 255), ColorAt(pdf, 100));
        Assert.Equal(new Rgba8(0, 0, 255, 255), ColorAt(pdf, 200));
        Assert.Equal(new Rgba8(255, 0, 0, 255), ColorAt(pdf, 300));
        Assert.Equal(glyphs, Type3GlyphCount(pdf));
        Assert.Equal("AAAAA", string.Concat(Text(pdf).Where(char.IsLetter)));
    }

    [Fact]
    public void Type3GlyphsThatChangeBetweenShowsAreDrawnAsTheyAreThen()
    {
        // The second use of setcharwidth PLRM 8.2 gives: a glyph that depends on where it is run.
        const string program = "/w 0 def /T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop /w w 1 add store 500 0 setcharwidth 0 0 500 w 2 eq { 500 } { 100 } ifelse rectfill } >> definefont 40 scalefont setfont\n"
            + "100 600 moveto (A) show 200 600 moveto (A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal(new Rgba8(255, 255, 255, 255), ColorAt(pdf, 100));
        Assert.Equal(new Rgba8(0, 0, 0, 255), ColorAt(pdf, 200));
    }

    [Fact]
    public void GlyphsShownInACachedGlyphTakeItsColour()
    {
        const string program = "/In << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding /BuildChar { pop pop 500 0 setcharwidth 0 0 500 500 rectfill } >> definefont pop\n"
            + "/Out << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding /BuildChar { pop pop 500 0 0 0 500 500 setcachedevice /In 1000 selectfont 0 0 moveto (A) show } >> definefont 40 scalefont setfont\n"
            + "1 0 0 setrgbcolor 100 600 moveto (A) show 0 0 1 setrgbcolor 200 600 moveto (A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal(new Rgba8(255, 0, 0, 255), ColorAt(pdf, 100));
        Assert.Equal(new Rgba8(0, 0, 255, 255), ColorAt(pdf, 200));
    }

    [Fact]
    public void StrokedType3GlyphsSetTheirOwnLineStyle()
    {
        // The page's dashes are not the glyph's: the glyph's middle is stroked whole.
        const string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 500 0 setcharwidth [] 0 setdash 400 setlinewidth 0 250 moveto 500 250 lineto stroke } >> definefont 40 scalefont setfont\n"
            + "[2 200] 0 setdash 5 setlinewidth 100 500 moveto 300 500 lineto stroke 100 600 moveto (A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal(new Rgba8(0, 0, 0, 255), ColorAt(pdf, 100));
    }

    [Fact]
    public void LargeMasksInType3GlyphsAreStoredOnce()
    {
        const string font = "/s 5000 string def 0 1 4999 { s exch 170 put } for\n/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 500 0 setcharwidth 500 500 scale 200 200 true [200 0 0 200 0 0] s imagemask } >> definefont 40 scalefont setfont 72 600 moveto\n";
        using PdfDocument one = Convert(font + "(A) show showpage\n"), many = Convert(font + "100 { (A) show } repeat showpage\n");
        Assert.Equal(1, Type3GlyphCount(many));
        Assert.Equal(one.Objects.Count, many.Objects.Count);
    }

    [Fact]
    public void Type3GlyphsDifferentOnEveryShowStopAtALimit()
    {
        StopsAtALimit("/w 0 def /T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop /w w 1 add store 500 0 setcharwidth 0 0 w 100 rectfill } >> definefont 40 scalefont setfont\n"
            + "{ 72 600 moveto (A) show } loop\n", "MaxSteps", maxSteps: 2_000_000);
    }

    [Fact]
    public void Type3GlyphPaintsAfterPriorOutlineGlyphs()
    {
        using PdfDocument pdf = Convert(PostScriptTestFonts.Type1() + Type3 + "/EgapTest 50 selectfont 72 600 moveto (A) show /T3 50 selectfont (A) show showpage\n");
        List<string> ops = [.. pdf.Pages[0].GetContent().Select(op => op.Operator)];
        int first = ops.IndexOf("Tf"), second = ops.LastIndexOf("Tf");
        Assert.True(first >= 0 && second > first);
        Assert.True(ops.IndexOf("Tj") is int tj && tj > first && tj < second || ops.IndexOf("TJ") is int tJ && tJ > first && tJ < second);
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 160, 792 - 600) > 600);
    }

    [Fact]
    public void Type3MeasurementSuppressesNestedOutlinePainting()
    {
        string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 500 0 setcharwidth /Helvetica 100 selectfont 0 0 moveto (x) show } >> definefont 20 scalefont setfont\n"
            + "(A) stringwidth pop = 0 0 1 1 rectfill showpage\n";
        (string output, _, PostScriptPdfDevice device, PdfDocument pdf) = Run(program);
        using (pdf)
        {
            Assert.Equal("10.0\n", output);
            Assert.DoesNotContain("Tj", Encoding.Latin1.GetString(device.Pages[0].Content), StringComparison.Ordinal);
            Assert.DoesNotContain("TJ", Encoding.Latin1.GetString(device.Pages[0].Content), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NestedShowInBuildGlyphPaintsIntoTheGlyph()
    {
        string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding\n"
            + "/BuildGlyph { pop pop 700 0 setcharwidth /Helvetica 1000 selectfont 0 0 moveto (H) show } /BuildChar { 1 index /Encoding get exch get 1 index /BuildGlyph get exec } >> definefont 50 scalefont setfont\n"
            + "72 600 moveto (A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.True(DarkPixels(pdf, 72, 792 - 640, 110, 792 - 600) > 200);
    }

    [Fact]
    public void ActualTextStartsAfterPersistentClip()
    {
        // A clip set before the text stays in force: the clip path is written before the text object begins.
        using PdfDocument pdf = Convert(PostScriptTestFonts.Type1() + "0 0 300 700 rectclip /EgapTest 50 selectfont 72 600 moveto (AB) show showpage\n");
        List<string> ops = [.. pdf.Pages[0].GetContent().Select(op => op.Operator)];
        Assert.True(ops.IndexOf("W") is >= 0 and int w && w < ops.IndexOf("BT"));
        Assert.Equal("AB", Text(pdf));
    }

    [Fact]
    public void TextPaintKeepsCompletedGlyphsWhenALaterGlyphHitsTheWorkLimit()
    {
        string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding\n"
            + "/BuildChar { exch pop 66 eq { { } loop } if 500 0 setcharwidth 0 0 400 400 rectfill } >> definefont 20 scalefont setfont\n"
            + "72 600 moveto (AAB) show\n";
        (_, _, PostScriptPdfDevice device, PdfDocument pdf) = (default(string)!, default(PostScriptJobResult)!, default(PostScriptPdfDevice)!, PdfDocument.Create());
        pdf.Dispose();
        pdf = PdfDocument.Create();
        device = new(pdf);
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = 200_000 }) { Device = device };
        interpreter.InitGraphics();
        Assert.Throws<PdfLimitException>(() => interpreter.Run(Encoding.Latin1.GetBytes(program)));
        Assert.False(device.Capturing);
        device.TransmitPage();
        string content = Encoding.Latin1.GetString(device.Pages[0].Content);
        Assert.Contains("BT", content, StringComparison.Ordinal);
        Assert.Contains("ET", content, StringComparison.Ordinal);
        Assert.Equal(System.Text.RegularExpressions.Regex.Count(content, @"\bq\b"), System.Text.RegularExpressions.Regex.Count(content, @"\bQ\b"));
        pdf.Dispose();
    }

    [Fact]
    public void CharpathOfType3GlyphsGathersWhatTheyPaint()
    {
        string output = Output(Type3 + "/T3 10 selectfont 0 0 moveto (A) false charpath pathbbox 4 { 4 1 roll } repeat = = = = newpath 0 0 moveto (B) true charpath pathbbox = = = =\n");
        Assert.Equal("7.0\n5.0\n0.0\n0.0\n4.0\n4.5\n0.0\n0.5\n", output);
    }

    [Fact]
    public void CharpathOutlinesFillAndClip()
    {
        // PLRM 8.2 charpath (p.540): the outlines are an ordinary path that fill, stroke and clip use.
        string program = PostScriptTestFonts.Type1() + "/EgapTest 200 selectfont 72 400 moveto (B) true charpath gsave 0 0 1 setrgbcolor fill grestore clip 1 0 0 setrgbcolor 0 0 612 792 rectfill showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.True(DarkPixels(pdf, 82, 792 - 520, 152, 792 - 400) > 4000);
        Assert.Equal("", Text(pdf));
    }

    [Fact]
    public void KshowAndCshowRunTheirProcedures()
    {
        string output = Output(Type3 + "/T3 10 selectfont 0 0 moveto { exch = = } (AB) kshow { = = = } (A) cshow\n");
        Assert.Equal("65\n66\n0.0\n6.0\n65\n", output);
    }

    [Fact]
    public void XyshowWithANumberString()
    {
        // PLRM 3.14.5: a number string, here 16-bit integers (header 149 32).
        Assert.Equal("30.0\n0.0\n", Output(Type3 + "/T3 10 selectfont 0 0 moveto (AB) <9520 0002 000a 0014> xshow currentpoint exch = =\n"));
    }

    [Fact]
    public void GlyphshowByNameAndCid()
    {
        Assert.Equal("6.0\n", Output(PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont 0 0 moveto /A glyphshow currentpoint pop =\n"));
        Assert.Equal("30.0\n", Output(PostScriptTestFonts.CidType0() + "/EgapCID /CIDFont findresource 50 scalefont setfont 0 0 moveto 34 glyphshow currentpoint pop =\n"));
    }

    // ----- Encodings (PLRM Appendix E) -----

    [Fact]
    public void IsoLatin1EncodingDiffersFromStandardWhereAppendixESays()
    {
        Assert.Equal("quoteright\nminus\nquoteleft\ndotlessi\neacute\n", Output("ISOLatin1Encoding dup 39 get = dup 45 get = dup 96 get = dup 144 get = 233 get =\n"));
    }

    [Fact]
    public void SymbolAndDingbatsKeepTheirOwnEncodings()
    {
        using PdfDocument pdf = Convert("/Symbol 30 selectfont 72 600 moveto (abg) show /ZapfDingbats 30 selectfont 72 500 moveto (3) show showpage\n");
        string text = Text(pdf);
        Assert.Contains("\u03b1\u03b2\u03b3", text, StringComparison.Ordinal);
        Assert.Contains("\u2713", text, StringComparison.Ordinal);
    }

    // ----- Fonts derived from others (PLRM 5.9) -----

    /// <summary><c>put=</c> prints a value and a space.</summary>
    private const string Prints = "/put= { 100 string cvs print ( ) print } def\n";

    /// <summary>
    /// What printing programs do to a standard font before they use it: copy its dictionary under another name, give it
    /// another encoding, and copy its CharStrings to add a glyph as a procedure. DeriveFont takes the new name and the old.
    /// </summary>
    private const string AddsAGlyph = Prints + """
        /Bar { 7 1 roll pop pop pop pop pop pop pop 700 0 100 0 600 700 setcachedevice 100 0 500 700 rectfill } def
        /DeriveFont { findfont dup length 8 add dict begin { 1 index /FID ne { def } { pop pop } ifelse } forall
          /FontName 1 index def
          /Encoding Encoding 256 array copy dup 128 /Bar put dup 233 /eacute put def
          CharStrings /Bar known not { /CharStrings CharStrings dup length 1 add dict begin { def } forall /Bar { 1 2 3 4 5 6 Bar } def currentdict end def } if
          currentdict end definefont pop } def

        """;

    /// <summary>The same text in a font as it is and in a copy of it: the copy must draw it at the same place with the same ink.</summary>
    private static void AssertDrawsAs(string define, string copy, string original, string text)
    {
        using PdfDocument want = Convert($"/{original} 40 selectfont 72 600 moveto ({text}) show showpage\n"), got = Convert($"{define}\n/{copy} 40 selectfont 72 600 moveto ({text}) show showpage\n");
        Assert.DoesNotContain(got.Warnings, w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
        Assert.Equal(Text(want), Text(got));
        Assert.True(DarkPixels(want, 0, 0, 612, 792) > 100);
        using Raster<Rgba8> a = want.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }), b = got.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        for (int y = 0; y < a.Height; y++)
        {
            Assert.True(a.Row(y).SequenceEqual(b.Row(y)), $"row {y}");
        }
    }

    [Theory]
    [InlineData("Times-Roman", "Body text")]
    [InlineData("Helvetica-Bold", "Body text")]
    [InlineData("Helvetica-Narrow", "Body text")]
    [InlineData("Courier-Oblique", "Body text")]
    [InlineData("Palatino-Roman", "Body text")] // no metrics of its own in Egap
    [InlineData("Garamond-Light", "Body text")] // not a standard font
    [InlineData("Symbol", "abg")]
    [InlineData("ZapfDingbats", "34a")]
    public void ACopiedFontWithAnAddedGlyphKeepsItsOthers(string font, string text)
    {
        AssertDrawsAs(AddsAGlyph + $"/Copy /{font} DeriveFont", "Copy", font, text);
        AssertDrawsAs(AddsAGlyph + $"/{font} /{font} DeriveFont", font, font, text);

        // A copy of the copy, which has the glyph already.
        AssertDrawsAs(AddsAGlyph + $"/Copy /{font} DeriveFont /Again /Copy DeriveFont", "Again", font, text);
    }

    [Theory]
    [InlineData("/Private 4 dict def")]
    [InlineData("/Encoding Encoding 256 array copy def")]
    [InlineData("/CharStrings CharStrings dup length dict copy def")]
    [InlineData("/CharStrings CharStrings dup length dict copy dup /Extra <> put def")]
    [InlineData("/CharStrings CharStrings dup length dict copy dup /space undef def")]
    [InlineData("/UniqueID 5000000 def /XUID [1000000 1] def /FontInfo 1 dict def")]
    [InlineData("/FontMatrix [.001 0 0 .001 0 0] def /FontBBox [0 0 0 0] def /PaintType 0 def /StrokeWidth 0 def")]
    public void EveryWayOfCopyingAStandardFontKeepsItsGlyphs(string change)
    {
        string derive = $"/Copy /Times-Roman findfont dup length 8 add dict begin {{ 1 index /FID ne {{ def }} {{ pop pop }} ifelse }} forall {change} currentdict end definefont pop";
        AssertDrawsAs(derive, "Copy", "Times-Roman", "Copied");

        // Level 2 programs copy the FID with the rest.
        AssertDrawsAs($"/Copy /Times-Roman findfont dup length 8 add dict copy begin {change} currentdict end definefont pop", "Copy", "Times-Roman", "Copied");
        AssertDrawsAs($"true setglobal {derive} false setglobal save restore", "Copy", "Times-Roman", "Copied");
    }

    [Fact]
    public void AnAddedGlyphIsDrawnByItsProcedure()
    {
        // The glyph is 700 units wide and fills 100 to 600; the letters around it stay text in the copied font.
        using PdfDocument pdf = Convert(AddsAGlyph + "/Copy /Times-Roman DeriveFont /Copy 100 selectfont 72 600 moveto (\\200A\\351) show showpage\n");
        Assert.Empty(pdf.Warnings);
        Assert.Contains("A\u00e9", Text(pdf), StringComparison.Ordinal);
        Assert.True(DarkPixels(pdf, 82, 792 - 670, 132, 792 - 600) > 48 * 68);
        Assert.Equal("Type3 Type0", FontSubtypes(pdf));
        Assert.Equal("70 72.2 44.4\n", Output(AddsAGlyph + "/Copy /Times-Roman DeriveFont /Copy 100 selectfont (\\200) stringwidth pop round cvi put= (A) stringwidth pop put= (\\351) stringwidth pop =\n"));
    }

    [Fact]
    public void ACharStringsProcedureRunsWithItsFontOnTheDictionaryStack()
    {
        // PLRM 5.9.3: systemdict and the font are on the dictionary stack, the operand is the code for show and the name for
        // glyphshow, Metrics does not count, and the dictionaries are taken off again.
        const string Define = "/F /Helvetica findfont dup length 8 add dict copy begin /Mine 42 def /Metrics << /A 900 /B 900 >> def /CharStrings CharStrings dup length 1 add dict copy dup /A { == Mine == currentdict /FontType get == 500 0 setcharwidth } put def currentdict end definefont pop /F 10 selectfont 0 0 moveto countdictstack\n";
        Assert.Equal("65\n42\n1\n5.0\ntrue\n", Output(Define + "(A) stringwidth pop = countdictstack eq =\n"));
        Assert.Equal("/A\n42\n1\n5.0\ntrue\n", Output(Define + "/A glyphshow currentpoint pop = countdictstack eq =\n"));
        Assert.Equal("9.0\ntrue\n", Output(Define + "(B) stringwidth pop = countdictstack eq =\n"));
        Assert.Equal("65\n42\n1\n5.0\ntrue\n", Output(Define + "{ pop exch pop = } (A) cshow countdictstack eq =\n"));
    }

    [Fact]
    public void CharpathTakesTheOutlineOfAnAddedGlyph()
    {
        Assert.Equal("10.0 0.0 60.0 70.0\n", Output(AddsAGlyph + "/Copy /Times-Roman DeriveFont /Copy 100 selectfont 0 0 moveto (\\200) true charpath pathbbox 4 -1 roll put= 3 -1 roll put= exch put= =\n"));
    }

    [Fact]
    public void GlyphsCanBeRenamedRemovedAndMixed()
    {
        const string Copy = "/Copy /Times-Roman findfont dup length 8 add dict copy begin /CharStrings CharStrings dup length 4 add dict copy def CharStrings begin ";
        const string Done = " end currentdict end definefont pop";

        // A has B's outline and B Helvetica's; C is gone, so it shows the empty .notdef, and an eacute the program never mentions stays.
        Assert.Equal("66.7 55.6 25.0 44.4\n", Output(Prints + Copy + "/A /B load def /B /Helvetica findfont /CharStrings get /a get def currentdict /C undef" + Done
            + " /Copy dup findfont dup length dict copy dup /Encoding ISOLatin1Encoding put definefont pop /Copy 100 selectfont (A) stringwidth pop put= (B) stringwidth pop put= (C) stringwidth pop put= (\\351) stringwidth pop =\n"));
        AssertDrawsAs(Copy + "/A /B load def /B /C load def" + Done + " /Swap { } def", "Copy", "Times-Roman", "xyz");
        using PdfDocument pdf = Convert(Copy + "/A /B load def" + Done + " /Copy 40 selectfont 72 600 moveto (A) show /Times-Roman 40 selectfont 72 500 moveto (B) show showpage\n");
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        for (int y = 792 - 635; y < 792 - 595; y++)
        {
            Assert.True(page.Row(y).SequenceEqual(page.Row(y + 100)), $"row {y}");
        }

        // Both show one embedded font.
        Assert.Equal("Type0", FontSubtypes(pdf));
    }

    [Fact]
    public void ACharstringAddedToAStandardFontIsDrawn()
    {
        string charString = System.Convert.ToHexString(PostScriptTestFonts.EncryptCharString(PostScriptTestFonts.Glyphs.Single(g => g.Name == "A").CharString, 4));
        using PdfDocument pdf = Convert($"/Copy /Times-Roman findfont dup length 8 add dict copy begin /CharStrings CharStrings dup length 1 add dict copy dup /A <{charString}> put def currentdict end definefont pop /Copy 50 selectfont 72 600 moveto (AB) show showpage\n");
        using PdfDocument own = Convert(PostScriptTestFonts.Type1() + "/EgapTest 50 selectfont 72 600 moveto (A) show showpage\n");
        Assert.Equal("AB", Text(pdf));
        Assert.True(DarkPixels(own, 72, 792 - 640, 100, 792 - 600) > 100);
        Assert.Equal(DarkPixels(own, 72, 792 - 640, 100, 792 - 600), DarkPixels(pdf, 72, 792 - 640, 100, 792 - 600));
    }

    [Theory]
    [InlineData("EgapTest")]
    [InlineData("EgapCff")]
    [InlineData("NotoT42")]
    [InlineData("Resolved")]
    public void CopiesOfTheJobsOwnFontsKeepTheirGlyphs(string font)
    {
        Func<string, byte[]?> resolver = name => name == "Resolved" ? PostScriptTestFonts.NotoSans : null;
        string fonts = PostScriptTestFonts.Type1() + PostScriptTestFonts.CffFontSet("EgapCff") + PostScriptTestFonts.Type42() + AddsAGlyph;
        PdfPostScriptOptions options = new() { FontResolver = resolver };
        using PdfDocument want = Convert($"{fonts}/{font} 50 selectfont 72 600 moveto (AB) show showpage\n", options);

        // TrueType glyph space is an em wide, not a thousand.
        fonts += font is "NotoT42" or "Resolved" ? "/Bar { pop pop pop pop pop pop pop .7 0 .1 0 .6 .7 setcachedevice .1 0 .5 .7 rectfill } def\n" : "";
        using PdfDocument got = Convert($"{fonts}/Copy /{font} DeriveFont /Copy 50 selectfont 72 600 moveto (AB) show (\\200) show showpage\n", options);
        Assert.Empty(got.Warnings);
        Assert.StartsWith("AB", Text(got), StringComparison.Ordinal);
        int dark = DarkPixels(want, 0, 0, 612, 792);
        Assert.True(dark > 100);
        Assert.True(DarkPixels(got, 0, 0, 612, 792) > dark + 500, "the added glyph is drawn after them");
    }

    [Fact]
    public void CopiesInACompositeFontKeepTheirGlyphs()
    {
        // FMapType 2: the byte before each character picks the font.
        const string Composite = "/Comp << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /Encoding [0 1] /FDepVector [/Copy findfont /Symbol findfont] >> definefont pop\n";
        using PdfDocument pdf = Convert(AddsAGlyph + "/Copy /Times-Roman DeriveFont " + Composite + "/Comp 40 selectfont 72 600 moveto <004100420161> show <0080> show showpage\n");
        Assert.Empty(pdf.Warnings);
        Assert.StartsWith("AB\u03b1", Text(pdf), StringComparison.Ordinal);
        Assert.True(DarkPixels(pdf, 0, 0, 612, 792) > 900);
    }

    [Theory]
    [InlineData("/T3 findfont dup length dict copy dup /BuildChar { pop pop 800 0 setcharwidth } put")]
    [InlineData("/Times-Roman findfont dup length dict copy dup /CharStrings 2 dict dup /.notdef {} put dup /A { pop 800 0 setcharwidth } put put")]
    public void AChangedCopyIsAnotherFontThoughItKeepsTheFid(string copy)
    {
        // Level 2 interpreters ignore the FID in a font being defined (PLRM 5.9.1), so the glyphs shown before are not its glyphs.
        string first = Prints + Type3 + "/Other /Times-Roman findfont dup length dict copy dup /CharStrings 2 dict dup /.notdef {} put dup /A { pop 600 0 setcharwidth } put put definefont pop\n";
        Assert.Equal("6.0 6.0 8.0\n", Output(first + $"/T3 10 selectfont 0 0 moveto (A) show currentpoint pop put= /Other 10 selectfont 0 0 moveto (A) show currentpoint pop put= /Copy {copy} definefont pop /Copy 10 selectfont 0 0 moveto (A) show currentpoint pop =\n"));
    }

    [Fact]
    public void CshowGivesType3WidthsBeforeTheGlyphIsShown()
    {
        Assert.Equal("6.0\n5.0\n", Output(Type3 + "/T3 10 selectfont 0 0 moveto { pop = pop } (AB) cshow\n"));
    }

    [Fact]
    public void StandardFontsListTheGlyphsThatTheirEncodingLacks()
    {
        Assert.Equal("true\ntrue\ntrue\nfalse\n", Output("/Times-Roman findfont /CharStrings get dup /eacute known = dup /Eth known = dup /Euro known = /nosuchglyph known =\n"));
        Assert.Equal("true\ntrue\n", Output("/Palatino-Roman findfont /CharStrings get dup /eacute known = /Eth known =\n"));
    }

    [Fact]
    public void ARedefinedStandardFontIsTheSameAfterRestore()
    {
        // Jobs that re-encode a font under its own name on every page find the same substitute each time.
        Assert.Equal("true\nfalse\ntrue\n", Output("/Times-Roman findfont /F exch def save /Times-Roman F dup length dict copy dup /Encoding ISOLatin1Encoding put definefont pop "
            + "/Times-Roman findfont /CharStrings get F /CharStrings get eq = /Times-Roman findfont F eq = restore /Times-Roman findfont F eq =\n"));
    }

    // ----- Missing fonts -----

    [Fact]
    public void Base35FontsAreSubstitutedWithoutAWarning()
    {
        using PdfDocument pdf = Convert("/Palatino-Roman 20 selectfont 72 600 moveto (Base) show /Times-Bold 20 selectfont (Text) show showpage\n");
        Assert.DoesNotContain(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptFontSubstituted);
        Assert.Equal("BaseText", Text(pdf));
    }

    [Fact]
    public void OtherFontsAreSubstitutedWithAWarning()
    {
        using PdfDocument pdf = Convert("/CMR10 20 selectfont 72 600 moveto (Computer Modern) show showpage\n");
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptFontSubstituted && w.Message.Contains("CMR10", StringComparison.Ordinal));
        Assert.Equal("Computer Modern", Text(pdf));
    }

    [Fact]
    public void SubstitutedFontsKeepThePostScriptAdvances()
    {
        // A font the program defines with a Metrics entry keeps those advances (PLRM 5.9.2); a substitute for a standard
        // 14 font has Adobe's widths, and Helvetica-Narrow 82 % of Helvetica's.
        Assert.Equal("6.0\n", Output("/Helvetica findfont dup length dict copy dup /Metrics << /a 600 >> put /HM exch definefont 10 scalefont setfont (a) stringwidth pop =\n"));
        Assert.Equal("6.0\n", Output("/Courier 10 selectfont (a) stringwidth pop =\n"));
        Assert.Equal("5.56\n", Output("/Helvetica 10 selectfont (a) stringwidth pop =\n"));
        Assert.Equal("456\n", Output("/Helvetica-Narrow 1000 selectfont (a) stringwidth pop round cvi =\n"));
        Assert.Equal("500\n", Output("/Helvetica-Narrow-Bold 1000 selectfont (b) stringwidth pop round cvi 1 sub =\n"));
    }

    [Fact]
    public void FontResolverSuppliesMissingFonts()
    {
        byte[] type1 = Encoding.Latin1.GetBytes(PostScriptTestFonts.Type1("Resolved"));
        byte[] noto = PostScriptTestFonts.NotoSans;
        List<string> asked = [];
        PdfPostScriptOptions options = new()
        {
            FontResolver = name =>
            {
                asked.Add(name);
                return name switch { "Resolved" => type1, "NotoSans" => noto, _ => null };
            },
        };
        string program = "/Resolved 40 selectfont 72 600 moveto (AB) show /NotoSans 40 selectfont 72 500 moveto (Noto) show /Resolved 40 selectfont (A) show /Unknown-Font 20 selectfont (x) show showpage\n";
        using PdfDocument pdf = Convert(program, options);
        Assert.Equal(["Resolved", "NotoSans", "Unknown-Font"], asked);
        Assert.Contains("AB", Text(pdf), StringComparison.Ordinal);
        Assert.Contains("Noto", Text(pdf), StringComparison.Ordinal);
        Assert.Single(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptFontSubstituted);
    }

    [Fact]
    public void FontResolverExceptionsBecomeWarnings()
    {
        PdfPostScriptOptions options = new() { FontResolver = _ => throw new IOException("disk gone") };
        using PdfDocument pdf = Convert("/Odd-Font 20 selectfont 72 600 moveto (x) show showpage\n", options);
        Assert.Contains(pdf.Warnings, w => w.Message.Contains("disk gone", StringComparison.Ordinal));
        Assert.Equal("x", Text(pdf));
    }

    [Fact]
    public void FontResolverGarbageIsSubstituted()
    {
        PdfPostScriptOptions options = new() { FontResolver = _ => [1, 2, 3, 4, 5] };
        using PdfDocument pdf = Convert("/Odd-Font 20 selectfont 72 600 moveto (x) show showpage\n", options);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptFontSubstituted);
        Assert.Equal("x", Text(pdf));
    }

    // ----- Operand and matrix edge cases -----

    [Fact]
    public void SingularFontMatrixShowsNothingAndMovesNothing()
    {
        Assert.Equal("72.0\n", Output(PostScriptTestFonts.Type1() + "/EgapTest findfont 0 scalefont setfont 72 600 moveto (AB) show currentpoint pop =\n"));
    }

    [Fact]
    public void SkewedAndRotatedFontMatricesKeepTheirAdvances()
    {
        Assert.Equal("0.0\n6.0\n", Output(PostScriptTestFonts.Type1() + "/EgapTest [0 10 -10 0 0 0] selectfont (A) stringwidth exch = =\n"));
    }

    [Fact]
    public void HugeStringsShowInBoundedWork()
    {
        Assert.Throws<PdfLimitException>(() => Run(Type3 + "/T3 10 selectfont 0 0 moveto 65535 string { dup show } loop\n", maxSteps: 3_000_000));
    }

    [Fact]
    public void EmptyStringsShowNothing()
    {
        using PdfDocument pdf = Convert(PostScriptTestFonts.Type1() + "/EgapTest 10 selectfont 72 600 moveto () show () stringwidth pop pop showpage\n");
        Assert.DoesNotContain(pdf.Pages[0].GetContent(), op => op.Operator == "BT");
    }

    [Fact]
    public void Type1FontsInStrokeModeStrokeTheirOutlines()
    {
        string program = PostScriptTestFonts.Type1() + "/EgapTest findfont dup length dict copy dup /PaintType 2 put dup /StrokeWidth 20 put /EgapOutline exch definefont 50 scalefont setfont 72 600 moveto (B) show showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Contains(pdf.Pages[0].GetContent(), op => op.Operator == "Tr");
        Assert.Equal("B", Text(pdf));
    }
}
