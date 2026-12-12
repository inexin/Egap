using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// The graphics operators (PLRM chapter 4) on the PDF device, at the edges the operator table does not reach: huge numbers,
/// degenerate paths, bounded work and state kept across <c>gsave</c>, <c>save</c> and colour procedures.
/// </summary>
public sealed class PostScriptGraphicsTests
{
    private sealed record Job(PostScriptInterpreter Interpreter, PostScriptPdfDevice Device, PostScriptJobResult Result) : IDisposable
    {
        public string Stack => Interpreter.DescribeStack();

        public void Dispose() => Device.ParentDocument.Dispose();

        /// <summary>The page's colour spaces, references resolved.</summary>
        public IEnumerable<PdfArray> ColorSpaces(int page = 0)
        {
            if (Device.Pages[page].Resources["ColorSpace"] is not PdfDictionary spaces)
            {
                yield break;
            }

            foreach (KeyValuePair<PdfName, PdfObject> entry in spaces)
            {
                PdfObject value = entry.Value is PdfReference r ? Device.ParentDocument.Objects.Get(r.ObjectNumber) : entry.Value;
                if (value is PdfArray array)
                {
                    yield return array;
                }
            }
        }

        public string Content(int page = 0) => Encoding.Latin1.GetString(Device.Pages[page].Content);
    }

    private static Job Run(string program, long maxSteps = 50_000_000, long maxMemory = 256 << 20)
    {
        PostScriptPdfDevice device = new(PdfDocument.Create());
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = maxSteps, MaxMemory = maxMemory }) { Device = device };
        interpreter.InitGraphics();
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        return new Job(interpreter, device, result);
    }

    private static string Stack(string program)
    {
        using Job job = Run(program);
        Assert.True(job.Result.Succeeded, $"The program failed with {job.Result.ErrorName} in {job.Result.Command}.");
        return job.Stack;
    }

    private static string ErrorOf(string program)
    {
        using Job job = Run(program);
        Assert.False(job.Result.Succeeded, $"The program succeeded, leaving {job.Stack}.");
        return job.Result.ErrorName!;
    }

    // craft-ps: a prolog that defines setcmykcolor only "where" it is missing must keep the built-in one.
    [Fact]
    public void SetCmykColorWherePrologKeepsTheBuiltIn()
    {
        Assert.Equal("true 0.1 0.2 0.3 0.4", Stack("""
            /setcmykcolor where { pop } { /setcmykcolor { pop pop pop 1 exch sub setgray } def } ifelse
            /setcmykcolor load type /operatortype eq
            0.1 0.2 0.3 0.4 setcmykcolor currentcmykcolor
            """));
    }

    [Theory]
    [InlineData("0.25 setgray currentgray", "0.25")]
    [InlineData("0.25 setgray currentrgbcolor", "0.25 0.25 0.25")]
    [InlineData("0 0 1 setrgbcolor currenthsbcolor 3 1 roll pop pop", "1.0")]
    [InlineData("1 0 0 0 setcmykcolor currentrgbcolor", "0.0 1.0 1.0")]
    [InlineData("0.2 0.4 0.6 setrgbcolor currentcmykcolor", "0.8 0.6 0.4 0.4")]
    public void ColorsConvertAsChapter7Says(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    // craft-ps: a dash far finer than the path is long must not cut the path into millions of pieces.
    [Fact]
    public void TinyDashOnLongPathDrawsSolidInBoundedWork()
    {
        using Job job = Run("[0.0001 0.0001] 0 setdash 0 0 moveto 100000 0 lineto 0 100000 lineto stroke showpage", maxSteps: 1_000_000);
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Single(job.Device.Pages);
        Assert.Contains(job.Interpreter.Warnings, w => w.Code == PdfWarningCode.PostScriptFeatureIgnored);
        Assert.Equal(0, CountOf(job.Content(), "d"));
        Assert.True(job.Device.Pages[0].Content.Length < 4096, $"{job.Device.Pages[0].Content.Length} bytes");
    }

    [Fact]
    public void ZeroDashPatternIsAnError()
    {
        // PLRM 8.2 setdash: the elements may not all be zero.
        Assert.Equal("rangecheck", ErrorOf("[0 0] 0 setdash"));
        Assert.Equal("rangecheck", ErrorOf("[-1] 0 setdash"));
        Assert.Equal("[] 0.0", Stack("[] 0 setdash currentdash"));
    }

    // craft-ps: an arc through a billion degrees is reduced, not built a quarter turn at a time.
    [Theory]
    [InlineData("0 0 10 0 1e9 arc")]
    [InlineData("0 0 10 0 -1e9 arc")]
    [InlineData("0 0 10 1e9 0 arcn")]
    [InlineData("0 0 10 -1e30 1e30 arc")]
    public void HugeArcAnglesAreReduced(string arc)
    {
        using Job job = Run($"{arc} 0 {{ pop pop 1 add }} {{ pop pop 1 add }} {{ 6 {{ pop }} repeat 1 add }} {{ }} pathforall", maxSteps: 100_000);
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        int segments = int.Parse(job.Stack, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(segments, 1, 12);
    }

    // craft-ps: a huge radius checks the memory before building curves and the coordinates before using them.
    [Fact]
    public void HugeArcRadiusIsALimitNotACrash()
    {
        Assert.Equal("limitcheck", ErrorOf("0 0 1e38 0 360 arc"));
        Assert.Equal("1", Stack("0 0 1e30 0 90 arc 0 { pop pop 1 add } { pop pop 1 add } { 6 { pop } repeat 1 add } { } pathforall 1 gt { 1 } { 0 } ifelse"));
    }

    [Fact]
    public void ArcPointCountIsChargedToTheJob()
    {
        using Job job = Run("0 1 100000000 { pop 0 0 10 0 360 arc } for", maxMemory: 4 << 20);
        Assert.False(job.Result.Succeeded);
        Assert.True(job.Result.ErrorName is "limitcheck" or "VMerror", job.Result.ErrorName);
    }

    // craft-ps: a tint transform that eats more operands than it is given must not reach the caller's.
    [Theory]
    [InlineData("[/Separation /Spot /DeviceCMYK { pop pop pop pop pop 0 0 0 0 }]")]
    [InlineData("[/Separation /Spot /DeviceGray { clear 0 }]")]
    [InlineData("[/DeviceN [/A /B] /DeviceGray { pop pop pop pop 0 }]")]
    public void TintTransformsLeaveTheCallersOperandsAlone(string space)
    {
        string setcolor = space.Contains("DeviceN", StringComparison.Ordinal) ? "0.5 0.5 setcolor" : "0.5 setcolor";
        using Job job = Run($"(a) (b) (c) {space} setcolorspace {setcolor} 0 0 10 10 rectfill showpage");
        Assert.True(job.Result.Succeeded || job.Result.ErrorName is not null);
        Assert.StartsWith("(a) (b) (c)", job.Stack, StringComparison.Ordinal);
    }

    [Fact]
    public void TintTransformRunsInThePdfFunction()
    {
        // A Separation drawn in CMYK keeps its own name and space, with the tint transform as a PDF function.
        using Job job = Run("[/Separation /Gold /DeviceCMYK { dup 0.2 mul exch 0 exch 0 }] setcolorspace 1 setcolor 0 0 10 10 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        PdfArray separation = Assert.Single(job.ColorSpaces());
        Assert.Equal("Separation", ((PdfName)separation[0]).Value);
        Assert.Equal("Gold", ((PdfName)separation[1]).Value);
        Assert.Equal("DeviceCMYK", ((PdfName)separation[2]).Value);
        Assert.Equal(1, CountOf(job.Content(), "scn"));
    }

    // craft-ps: spot inks keep their plates, and overprint reaches the PDF so the plates under them are kept too.
    [Fact]
    public void SpotInksKeepTheirPlatesWithOverprint()
    {
        using Job job = Run("""
            0 0 1 0 setcmykcolor 0 0 100 100 rectfill
            true setoverprint
            [/Separation (PANTONE 123) cvn /DeviceCMYK { dup 0.5 mul 0 0 }] setcolorspace 1 setcolor 50 50 100 100 rectfill
            showpage
            """);
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        PdfDictionary resources = job.Device.Pages[0].Resources;
        PdfDictionary states = Assert.IsType<PdfDictionary>(resources["ExtGState"]);
        Assert.Contains(states, s => (s.Value is PdfReference r ? job.Device.ParentDocument.Objects.Get(r.ObjectNumber) : s.Value) is PdfDictionary d
            && d.GetBool("OP") == true && d.GetBool("op") == true);
        Assert.Contains(job.ColorSpaces(), a => a[1] is PdfName n && n.Value == "PANTONE 123");
        Assert.Equal(1, CountOf(job.Content(), "k"));
    }

    // craft-ps: strokepath turns the stroke into the outline a fill would paint.
    [Theory]
    [InlineData("0 0 moveto 100 0 lineto 10 setlinewidth strokepath pathbbox", "0.0 -5.0 100.0 5.0")]
    [InlineData("0 0 moveto 100 0 lineto 10 setlinewidth 2 setlinecap strokepath pathbbox", "-5.0 -5.0 105.0 5.0")]
    [InlineData("0 0 moveto 100 0 lineto 10 setlinewidth 2 1 scale strokepath pathbbox", "0.0 -5.0 50.0 5.0")]
    [InlineData("10 setlinewidth 1 setlinecap 50 50 moveto 50 50 lineto strokepath pathbbox", "45.0 45.0 55.0 55.0")]
    public void StrokePathGivesTheOutline(string program, string expected)
    {
        string[] got = Stack(program).Split(' ');
        string[] want = expected.Split(' ');
        Assert.Equal(want.Length, got.Length);
        for (int i = 0; i < want.Length; i++)
        {
            Assert.Equal(double.Parse(want[i], System.Globalization.CultureInfo.InvariantCulture), double.Parse(got[i], System.Globalization.CultureInfo.InvariantCulture), 1);
        }
    }

    [Fact]
    public void StrokePathOfAnEmptyPathIsEmpty()
    {
        Assert.Equal("nocurrentpoint", ErrorOf("newpath strokepath pathbbox"));
    }

    // 1e300 does not fit a PostScript real (Appendix B); the largest that do must not overflow the device.
    [Theory]
    [InlineData("1e300", "limitcheck")]
    [InlineData("[1e38 0 0 1e38 0 0] setmatrix 10 10 moveto", "limitcheck")]
    [InlineData("1e38 1e38 scale 1e38 1e38 scale", "undefinedresult")]
    [InlineData("[1e38 0 0 1e38 0 0] [1e38 0 0 1e38 0 0] matrix concatmatrix", "undefinedresult")]
    [InlineData("[0 0 0 0 0 0] setmatrix 0 0 itransform", "undefinedresult")]
    [InlineData("[0 0 0 0 0 0] invertmatrix", "stackunderflow")]
    [InlineData("[0 0 0 0 0 0] matrix invertmatrix", "undefinedresult")]
    [InlineData("0 0 scale 1 1 itransform", "undefinedresult")]
    public void HugeAndSingularMatricesAreErrors(string program, string error)
    {
        Assert.Equal(error, ErrorOf(program));
    }

    [Fact]
    public void SingularMatrixStrokeIsSkipped()
    {
        using Job job = Run("0 0 moveto 100 0 lineto 0 1 scale stroke 1 0 scale 0 0 moveto 10 10 lineto stroke showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal(0, CountOf(job.Content(), "S"));
    }

    [Fact]
    public void ShearedStrokeIsDrawnUnderItsMatrix()
    {
        using Job job = Run("[1 0 0.5 1 0 0] concat 0 0 moveto 100 0 lineto 5 setlinewidth stroke showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Contains("10 0 5 10 0 0 cm", job.Content(), StringComparison.Ordinal);
        Assert.Equal(1, CountOf(job.Content(), "S"));
    }

    [Theory]
    [InlineData("gsave 5 setlinewidth gsave 7 setlinewidth grestore currentlinewidth grestore currentlinewidth", "5.0 1.0")]
    [InlineData("5 setlinewidth save 7 setlinewidth restore currentlinewidth", "5.0")]
    [InlineData("save gsave gsave 7 setlinewidth restore currentlinewidth", "1.0")]
    [InlineData("gsave 3 setlinewidth gsave 4 setlinewidth grestoreall currentlinewidth", "1.0")]
    [InlineData("save 3 setlinewidth gsave 4 setlinewidth grestoreall currentlinewidth exch restore currentlinewidth", "1.0 1.0")]
    [InlineData("grestore grestore currentlinewidth", "1.0")]
    [InlineData("0 0 moveto 10 10 lineto gsave newpath grestore pathbbox", "0.0 0.0 10.0 10.0")]
    [InlineData("gstate dup 9 setlinewidth currentgstate pop 1 setlinewidth setgstate currentlinewidth", "9.0")]
    [InlineData("0 0 10 10 rectclip clipsave initclip clippath pathbbox 4 { pop } repeat cliprestore clippath pathbbox", "0.0 0.0 10.0 10.0")]
    [InlineData("clipsave clipsave 0 0 1 1 rectclip gsave cliprestore cliprestore grestore clippath pathbbox", "0.0 0.0 1.0 1.0")]
    public void GraphicsStateSurvivesSaveAndRestore(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Fact]
    public void ManyGsavesAreALimit()
    {
        Assert.Equal("limitcheck", ErrorOf("{ gsave } loop"));
    }

    [Theory]
    [InlineData("newpath fill showpage")]
    [InlineData("0 0 moveto fill showpage")]
    [InlineData("0 0 moveto 0 0 lineto stroke showpage")]
    [InlineData("0 0 moveto closepath closepath stroke showpage")]
    [InlineData("0 0 0 0 rectfill 0 0 0 0 rectstroke showpage")]
    [InlineData("0 0 moveto 10 10 lineto 0 setlinewidth stroke showpage")]
    [InlineData("1 1 moveto 1 1 1 1 1 1 curveto flattenpath stroke showpage")]
    [InlineData("0 0 moveto 10 0 lineto reversepath reversepath stroke showpage")]
    [InlineData("newpath clip showpage")]
    [InlineData("0 0 moveto 10 0 0 0 5 arcto pop pop pop pop stroke showpage")]
    public void DegeneratePathsDoNotFail(string program)
    {
        using Job job = Run(program);
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Single(job.Device.Pages);
    }

    [Fact]
    public void RoundCappedZeroLengthStrokeIsADot()
    {
        using Job job = Run("10 setlinewidth 1 setlinecap 50 50 moveto 0 0 rlineto stroke showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal(1, CountOf(job.Content(), "S") + CountOf(job.Content(), "f"));
    }

    [Theory]
    [InlineData("0 0 moveto 1e30 0 lineto 0 1e30 lineto closepath fill showpage")]
    [InlineData("-1e30 -1e30 2e30 2e30 rectfill showpage")]
    [InlineData("1e30 1e30 moveto 1e30 1e30 1e20 0 360 arc stroke showpage")]
    [InlineData("0 0 moveto 1e35 1e35 rlineto 1 setlinewidth stroke showpage")]
    public void HugeCoordinatesAreDrawnOrRefused(string program)
    {
        using Job job = Run(program, maxSteps: 1_000_000);
        Assert.True(job.Result.Succeeded || job.Result.ErrorName is "limitcheck" or "undefinedresult", job.Result.ErrorName);
    }

    [Fact]
    public void ClipInsideGsaveIsUndoneByGrestore()
    {
        using Job job = Run("gsave 0 0 10 10 rectclip 0 0 100 100 rectfill grestore 0 0 100 100 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        // The first fill is inside q ... W n ... Q, the second after the Q.
        string[] ops = job.Content().Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        int clip = Array.IndexOf(ops, "W"), restore = Array.LastIndexOf(ops, "Q", ops.Length - 2), lastFill = Array.LastIndexOf(ops, "f");
        Assert.True(clip > 0 && restore > clip && lastFill > restore);
        Assert.Equal(CountOf(job.Content(), "q"), CountOf(job.Content(), "Q"));
    }

    [Fact]
    public void ErasePageDropsTheMarks()
    {
        using Job job = Run("0 0 10 10 rectfill erasepage showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal(0, CountOf(job.Content(), "f"));
    }

    [Fact]
    public void CopyPageKeepsTheMarks()
    {
        using Job job = Run("0 0 10 10 rectfill copypage 20 20 10 10 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal(2, job.Device.Pages.Count);
        Assert.Equal(1, CountOf(job.Content(0), "f"));
        Assert.Equal(2, CountOf(job.Content(1), "f"));
    }

    [Fact]
    public void EndPageCanSkipAPage()
    {
        using Job job = Run("<< /EndPage { pop 0 eq { false } { true } ifelse } >> setpagedevice 0 0 1 1 rectfill showpage 0 0 1 1 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Single(job.Device.Pages);
    }

    [Fact]
    public void BeginPageRunsWithThePageCount()
    {
        // setpagedevice runs BeginPage too (PLRM 6.2.6), with the count 0.
        Assert.Equal("1 2 3", Stack("<< /BeginPage { 1 add } >> setpagedevice showpage showpage"));
    }

    [Fact]
    public void PageProceduresRunWhenADeviceIsLeftAndComesBack()
    {
        // PLRM 6.2.6: EndPage with reason code 2 when setpagedevice or grestore leaves a device, and BeginPage with a count from 0 when one is back.
        // The stack has 100 n + 10 count for a BeginPage and -(100 n + 10 count + reason) for an EndPage.
        const string device = "/D { 100 mul /n exch def << /BeginPage [ 10 /mul cvx n /add cvx ] cvx /EndPage [ /exch cvx 10 /mul cvx /add cvx n /add cvx /neg cvx false ] cvx >> setpagedevice } def ";
        Assert.Equal("100 -102 200 -202 100 -100 110 -112 300 -300 310 -312 100", Stack(device + "1 D gsave 2 D grestore showpage gsave 3 D showpage grestore"));
    }

    [Theory]
    [InlineData("gsave << /PageSize [300 400] >> setpagedevice grestore")]
    [InlineData("save << /PageSize [300 400] >> setpagedevice restore")]
    [InlineData("gsave gsave << /PageSize [300 400] >> setpagedevice grestoreall")]
    [InlineData("gstate currentgstate << /PageSize [300 400] >> setpagedevice setgstate")]
    [InlineData("gsave nulldevice << /PageSize [300 400] >> setpagedevice grestore")]
    public void ThePageDeviceIsPartOfTheGraphicsState(string program)
    {
        // PLRM 6.1.1 and 4.2: restoring the graphics state brings the page device back, and its page size with it.
        using Job job = Run(program + " 0 0 10 10 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal((612.0, 792.0), (Assert.Single(job.Device.Pages).Width, job.Device.Pages[0].Height));
        Assert.Equal(1, CountOf(job.Content(), "f"));
    }

    [Theory]
    [InlineData("/Orientation 0", 300, 400, 10, 20)]
    [InlineData("/Orientation 1", 400, 300, 365, 10)] // 10 20 30 15 turned counterclockwise: x is 400 - y
    [InlineData("/Orientation 2", 300, 400, 260, 365)]
    [InlineData("/Orientation 3", 400, 300, 20, 260)]
    [InlineData("/PageOffset [7 8]", 300, 400, 17, 28)]
    [InlineData("/Install { 5 6 translate }", 300, 400, 15, 26)]
    public void ThePageDevicePlacesThePage(string entry, double width, double height, int left, int bottom)
    {
        // PLRM 6.2.3, 6.2.1 and 6.2.6; twice, as the second page starts from the default matrix again.
        const string draw = "10 20 30 15 rectfill showpage ";
        using PdfDocument pdf = PdfDocument.FromPostScript(System.Text.Encoding.Latin1.GetBytes($"%!PS\n<< /PageSize [300 400] {entry} >> setpagedevice {draw}{draw}"));
        Assert.Equal(2, pdf.Pages.Count);
        foreach (PdfPage page in pdf.Pages)
        {
            Assert.Equal((width, height), (page.MediaBox.Width, page.MediaBox.Height));
            using Raster<Rgba8> drawn = page.Render(new PdfRenderOptions { Dpi = 72 });
            (int minX, int maxY) = (int.MaxValue, -1);
            for (int y = 0; y < drawn.Height; y++)
            {
                for (int x = 0; x < drawn.Width; x++)
                {
                    if (drawn.Row(y)[x].R < 128)
                    {
                        (minX, maxY) = (Math.Min(minX, x), Math.Max(maxY, y));
                    }
                }
            }

            Assert.Equal((left, bottom), (minX, drawn.Height - 1 - maxY));
        }
    }

    [Fact]
    public void ADeviceLeftWithAPageItWantsToKeepTransmitsIt()
    {
        // Two pages to a sheet, as PLRM 6.2.6 shows: the sheet is sent at each second showpage, or when the device is left or the job ends.
        const string twoUp = "%!PS\n/U { << /PageSize [200 100] /BeginPage { 2 mod 100 mul 0 translate } /EndPage { dup 2 eq { pop 2 mod 1 eq } { pop 2 mod 1 eq } ifelse } >> setpagedevice } def\n";
        const string page = "0 0 50 50 rectfill showpage ";
        (string Program, int Pages)[] jobs =
        [
            (page + page, 1), (page + page + page, 2), (page + "U " + page, 2), (page + "<< /EndPage { exch pop 2 ne } >> setpagedevice " + page, 2),
            ("gsave U " + page + "grestore 0 0 9 9 rectfill", 2),
        ];
        foreach ((string program, int pages) in jobs)
        {
            using PdfDocument pdf = PdfDocument.FromPostScript(System.Text.Encoding.Latin1.GetBytes(twoUp + "U " + program));
            Assert.Empty(pdf.Warnings);
            Assert.Equal(pages, pdf.Pages.Count);
        }
    }

    [Theory]
    [InlineData("<< /EndPage { pop pop S restore false } >> setpagedevice /S save def gsave << >> setpagedevice grestore")]
    [InlineData("<< /EndPage { pop pop grestore grestore grestoreall false } >> setpagedevice gsave gsave << /Duplex true >> setpagedevice grestore grestore")]
    [InlineData("<< /EndPage { clear false } >> setpagedevice gstate currentgstate << >> setpagedevice << /EndPage { clear false } >> setpagedevice setgstate")]
    [InlineData("<< /Install { << >> setpagedevice } >> setpagedevice")]
    [InlineData("<< /BeginPage { pop << >> setpagedevice } >> setpagedevice")]
    [InlineData("<< /EndPage { pop pop quit } >> setpagedevice showpage")]
    [InlineData("<< /EndPage { pop pop { } loop } >> setpagedevice gsave << >> setpagedevice grestore")]
    [InlineData("<< /EndPage { pop pop /S save def 1 dict false } >> setpagedevice save << >> setpagedevice restore")]
    public void PageProceduresThatTakeTheStateApartDoNotBreakTheInterpreter(string program)
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(System.Text.Encoding.Latin1.GetBytes("%!PS\n/S save def\n" + program + "\n"), new PdfPostScriptOptions { MaxSteps = 200_000 });
        Assert.All(pdf.Warnings, w => Assert.True(w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached));
    }

    [Fact]
    public void PageSizeChangesTheNextPage()
    {
        using Job job = Run("<< /PageSize [300 400] >> setpagedevice showpage a4 showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal((300.0, 400.0), (job.Device.Pages[0].Width, job.Device.Pages[0].Height));
        Assert.Equal(595, job.Device.Pages[1].Width, 0);
        Assert.Equal(842, job.Device.Pages[1].Height, 0);
    }

    [Theory]
    [InlineData("100 setscreen")]
    [InlineData("60 45 { pop } setscreen << /HalftoneType 1 /Frequency 60 /Angle 0 /SpotFunction { pop } >> sethalftone { } settransfer { } setblackgeneration { } setundercolorremoval")]
    public void DeviceOnlyParametersAreIgnoredWithAWarning(string program)
    {
        using Job job = Run(program);
        if (program == "100 setscreen")
        {
            Assert.Equal("stackunderflow", job.Result.ErrorName);
            return;
        }

        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Contains(job.Interpreter.Warnings, w => w.Code == PdfWarningCode.PostScriptFeatureIgnored);
    }

    [Fact]
    public void CieColorBecomesLab()
    {
        using Job job = Run("[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] >>] setcolorspace 0.5 0.5 0.5 setcolor 0 0 1 1 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Contains(job.ColorSpaces(), a => a[0] is PdfName { Value: "Lab" });
    }

    [Fact]
    public void IndexedColorKeepsItsLookup()
    {
        using Job job = Run("[/Indexed /DeviceRGB 1 <ff000000ff00>] setcolorspace 1 setcolor currentrgbcolor 0 0 1 1 rectfill showpage");
        Assert.True(job.Result.Succeeded, job.Result.ErrorName);
        Assert.Equal("0.0 1.0 0.0", job.Stack);
    }

    [Theory]
    [InlineData("[/Indexed /DeviceRGB 1 <ff00>] setcolorspace", "rangecheck")]
    [InlineData("[/Indexed /DeviceRGB 4096 <>] setcolorspace", "rangecheck")]
    [InlineData("[/Separation /A /DeviceGray 5] setcolorspace", "typecheck")]
    [InlineData("/DeviceRGB setcolorspace 2 setcolor", "stackunderflow")]
    [InlineData("/DeviceGray setcolorspace (a) setcolor", "typecheck")]
    public void BadColorSpacesAreErrors(string program, string error)
    {
        Assert.Equal(error, ErrorOf(program));
    }

    [Fact]
    public void PathForAllCanExit()
    {
        Assert.Equal("1", Stack("0 0 moveto 1 1 lineto 2 2 lineto 0 { pop pop 1 add exit } { pop pop 1 add } { } { } pathforall"));
    }

    [Fact]
    public void ReversePathReversesEachSubpath()
    {
        Assert.Equal("10.0 0.0 0.0 0.0", Stack("0 0 moveto 10 0 lineto reversepath { } { } { } { } pathforall"));
    }

    private static int CountOf(string content, string op)
    {
        int n = 0;
        foreach (string token in content.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == op)
            {
                n++;
            }
        }

        return n;
    }
}
