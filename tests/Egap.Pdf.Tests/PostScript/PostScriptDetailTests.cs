using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>Limits on work, fonts in VM, and glyph, clip and colour details of PostScript conversion.</summary>
public sealed class PostScriptDetailTests
{
    private static byte[] Bytes(string program) => Encoding.Latin1.GetBytes(program);

    private static PdfDocument Convert(string program)
    {
        PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n" + program));
        Assert.Empty(pdf.Warnings);
        return pdf;
    }

    private static Raster<Rgba8> Render(PdfDocument pdf) => pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });

    /// <summary>The pixel at a point given in the default user space of a letter page.</summary>
    private static Rgba8 At(Raster<Rgba8> page, int x, int y) => page.GetPixel(x, 792 - y);

    private static readonly Rgba8 Black = new(0, 0, 0, 255);

    private static readonly Rgba8 White = new(255, 255, 255, 255);

    private static string LimitOf(string program, long steps = 5_000_000, long memory = 64 << 20)
    {
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = steps, MaxMemory = memory });
        return Assert.Throws<PdfLimitException>(() => interpreter.Run(Bytes(program))).Limit;
    }

    [Fact]
    public void RearrangedFontsCountTheCMapTheyCopy()
    {
        const string program = """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            /CIDSystemInfo [null] def /CMapName /Wide def /CMapType 1 def
            1 begincodespacerange <00> <FF> endcodespacerange
            1 beginbfrange <20> <7e> <20> endbfrange
            0 1 5000 { dup def } for
            endcmap currentdict CMapName exch /CMap defineresource pop end end
            /EF /Wide [/Helvetica] composefont pop
            /CIDInit /ProcSet findresource begin 10 dict begin
            100 { /RF [/EF] beginrearrangedfont endrearrangedfont } repeat
            """;
        Assert.Equal("MaxMemory", LimitOf(program, memory: 16 << 20));
    }

    [Theory]
    [InlineData("cvi")]
    [InlineData("cvr")]
    public void ConvertingAStringToANumberCountsItsLength(string operation)
    {
        Assert.Equal("MaxSteps", LimitOf($"/s 1000000 string def 100 {{ {{ s {operation} }} stopped {{ pop }} if }} repeat", steps: 1_000_000));
    }

    [Fact]
    public void AStringTooLongForCvsIsNotCopied()
    {
        PostScriptInterpreter interpreter = new();
        byte[] program = Bytes("/s 65535 string def 1000 { { s () cvs } stopped { pop pop } if } repeat");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(interpreter.Run(program).Succeeded);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 << 20);
    }

    // PLRM and Type 1 Font Format 7.2: ciphertext may start with NUL or form feed, only blank, tab, CR and LF cannot.
    [Theory]
    [InlineData(0xD9)]
    [InlineData(0xD5)]
    public void EexecReadsCiphertextThatStartsWithNulOrFormFeed(int first)
    {
        byte[] plain = [(byte)first, 1, 2, 3, .. Bytes("userdict /marker 42 put currentfile closefile\n")];
        int r = 55665;
        for (int i = 0; i < plain.Length; i++)
        {
            plain[i] = (byte)(plain[i] ^ (r >> 8));
            r = (((plain[i] + r) * 52845) + 22719) & 0xFFFF;
        }

        Assert.True(plain[0] is 0 or 12);
        Assert.Equal("42", PostScriptTestRunner.Stack("currentfile eexec\n" + Encoding.Latin1.GetString(plain) + "\nmarker"));
    }

    // PLRM 3.7: an object made in global VM, or after a restore, is not the local one made before.
    [Theory]
    [InlineData("/Helvetica findfont 12 scalefont setfont true setglobal globaldict /F /Helvetica findfont 12 scalefont put")]
    [InlineData("save /Helvetica findfont 12 scalefont setfont restore /Helvetica findfont 12 scalefont save exch pop restore")]
    public void ScaledFontsFollowTheVmTheyAreMadeIn(string program)
    {
        Assert.Equal("", PostScriptTestRunner.Stack(program));
    }

    // PLRM 8.2, arct: where the two tangent lines are collinear, a line to (x1, y1) is all that is added.
    [Fact]
    public void ArctThroughPointsOnOneLineIsALine()
    {
        const string program = "0.9 0.9 scale 1 1 500 { /i exch def newpath 0 30 moveto i i 0.6 mul 30 add i 3 mul i 1.8 mul 30 add 10 arct "
            + "currentpoint i 0.6 mul 30 add sub abs 0.01 gt exch i sub abs 0.01 gt or { (off) print } if } for";
        Assert.Equal("", PostScriptTestRunner.Output(program));
    }

    // PLRM 5.9.3: CDevProc's results replace the metrics in either writing mode.
    [Fact]
    public void CDevProcChangesHorizontalWidths()
    {
        const string program = "/Helvetica findfont dup length 1 add dict copy dup /FID undef dup /CDevProc { pop 10 -1 roll pop 500 10 1 roll } put "
            + "/G exch definefont 10 scalefont setfont (AB) stringwidth pop =";
        Assert.Equal("10.0\n", PostScriptTestRunner.Output(program));
    }

    // PLRM 5.4: written vertically, a glyph's origin lies v before the current point, and it advances by w1.
    [Fact]
    public void VerticalType3GlyphsHangFromTheirVerticalOriginAlsoWhenCached()
    {
        const string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildGlyph { pop pop 1000 0 0 0 1000 1000 0 -1000 500 880 setcachedevice2 0 0 1000 1000 rectfill } >> definefont pop\n"
            + "/V << /FontType 0 /FMapType 2 /WMode 1 /Encoding [0] /FDepVector [/T findfont] /FontMatrix [1 0 0 1 0 0] >> definefont 40 scalefont setfont\n"
            + "100 600 moveto (\\000A\\000A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = Render(pdf);
        Assert.Equal(Black, At(page, 85, 580));
        Assert.Equal(Black, At(page, 85, 540));
        Assert.Equal(White, At(page, 130, 620));
    }

    [Fact]
    public void GsavesLeftOpenByAGlyphProcedureGoWithIt()
    {
        const string program = "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 600 600] /Encoding StandardEncoding\n"
            + "/BuildChar { pop pop 600 0 0 0 600 600 setcachedevice gsave 0 0 600 600 rectfill } >> definefont 20 scalefont setfont\n"
            + "100 100 moveto (A) show 200 200 50 50 rectfill showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = Render(pdf);
        Assert.Equal(Black, At(page, 225, 225));
    }

    [Fact]
    public void SearchingADeepDictionaryStackCountsMoreThanOneStep()
    {
        Assert.Equal("MaxSteps", LimitOf("200 { userdict begin } repeat 100000 { mark pop } repeat", steps: 2_000_000));
    }

    [Fact]
    public void AnImageWhoseMaskHasNoPixelsIsLeftOut()
    {
        const string program = "<< /ImageType 3 /InterleaveType 3 /DataDict << /ImageType 1 /Width 1 /Height 1 /ImageMatrix [1 0 0 1 0 0] /BitsPerComponent 8 /Decode [0 1] /DataSource <00> >>\n"
            + "/MaskDict << /ImageType 1 /Width 0 /Height 1 /ImageMatrix [1 0 0 1 0 0] /BitsPerComponent 1 /Decode [0 1] /DataSource <00> >> >> image showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.DoesNotContain(pdf.Pages[0].GetContent(), o => o.Operator == "Do");
    }

    [Fact]
    public void ARectangleClippedInsideAGlyphStaysWithTheGlyph()
    {
        const string program = "0 0 500 500 rectclip /T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 1000 1000] /Encoding StandardEncoding\n"
            + "/BuildGlyph { pop pop 1000 0 setcharwidth 0 0 500 500 rectclip 0 0 1000 1000 rectfill } >> definefont 100 scalefont setfont\n"
            + "100 100 moveto (A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = Render(pdf);
        Assert.Equal(Black, At(page, 125, 125));
        Assert.Equal(White, At(page, 175, 175));
    }

    // ISO 32000-1 8.5.4: W follows a path.
    [Fact]
    public void AnEmptyClipIsWrittenWithAPath()
    {
        using PdfDocument pdf = Convert("gsave newpath clip 100 100 200 200 rectfill grestore showpage\n");
        List<string> operators = [.. pdf.Pages[0].GetContent().Select(o => o.Operator)];
        int clip = operators.IndexOf("W");
        Assert.True(clip > 0);
        Assert.Equal("re", operators[clip - 1]);
        using Raster<Rgba8> page = Render(pdf);
        Assert.Equal(White, At(page, 200, 200));
    }

    [Fact]
    public void TintFunctionsOverDifferentCieSpacesAreDifferentSpaces()
    {
        static string Space(string red) => $"/CIEBasedABC << /WhitePoint [.95 1 1.09] /MatrixLMN [{red} .21 .02 .36 .72 .12 .18 .07 .95] >>";
        string program = "/t { dup dup } def "
            + $"[/Separation /X [{Space(".41")}] /t load] setcolorspace 1 setcolor 0 0 9 9 rectfill "
            + $"[/Separation /X [{Space(".21")}] /t load] setcolorspace 1 setcolor 20 0 9 9 rectfill showpage\n";
        using PdfDocument pdf = Convert(program);
        Assert.Equal(2, pdf.Pages[0].Resources!.Get<PdfDictionary>("ColorSpace")!.Count);
    }

    [Fact]
    public void AMadeUpType3GlyphNameIsNotOneTheFontUses()
    {
        const string program = "/E 256 array def 0 1 255 { E exch /.notdef put } for E 3 /g65 put E 4 /A put E 65 /A put\n"
            + "/T << /FontType 3 /FontMatrix [.001 0 0 .001 0 0] /FontBBox [0 0 500 500] /Encoding E\n"
            + "/BuildGlyph { exch pop 500 0 0 0 500 500 setcachedevice /g65 eq { 0 0 200 200 rectfill } { 200 200 200 200 rectfill } ifelse } >> definefont 100 scalefont setfont\n"
            + "100 100 moveto (\\003\\004A) show showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = Render(pdf);
        Assert.Equal(Black, At(page, 110, 110));
        Assert.Equal(White, At(page, 130, 130));
        Assert.Equal(Black, At(page, 180, 130));
    }

    // PLRM 4.8: a decoded value is clipped to 0 to 1 before the transfer function.
    [Theory]
    [InlineData("{ 1 exch sub }", 255, 255, 0)]
    [InlineData("{ .5 mul .25 add }", 64, 64, 191)]
    public void ATransferFunctionMeetsDecodedValuesClipped(string function, int low, int middle, int high)
    {
        string program = $"{function} settransfer /DeviceGray setcolorspace 100 100 translate 300 100 scale\n"
            + "<< /ImageType 1 /Width 3 /Height 1 /BitsPerComponent 8 /ImageMatrix [3 0 0 1 0 0] /Decode [-1 1] /DataSource <0080FF> >> image showpage\n";
        using PdfDocument pdf = Convert(program);
        using Raster<Rgba8> page = Render(pdf);
        Assert.InRange(At(page, 150, 150).R, low - 3, low + 3);
        Assert.InRange(At(page, 250, 150).R, middle - 3, middle + 3);
        Assert.InRange(At(page, 350, 150).R, high - 3, high + 3);
    }
}
