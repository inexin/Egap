using System.Text;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>What copies, walks and kept text count against the step and memory limits of PostScript conversion.</summary>
public sealed class PostScriptAccountingTests
{
    private static byte[] Bytes(string program) => Encoding.Latin1.GetBytes(program);

    private static string LimitOf(string program, long steps = 5_000_000, long memory = 64 << 20)
    {
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = steps, MaxMemory = memory });
        return Assert.Throws<PdfLimitException>(() => interpreter.Run(Bytes(program))).Limit;
    }

    private static long StepsOf(string program)
    {
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = 50_000_000, MaxMemory = 256 << 20 });
        Assert.True(interpreter.Run(Bytes(program)).Succeeded);
        return interpreter.Steps;
    }

    private static PdfDocument Convert(string program, long steps = 50_000_000) =>
        PdfDocument.FromPostScript(Bytes("%!PS\n" + program), new PdfPostScriptOptions { MaxSteps = steps });

    [Fact]
    public void ColorantStringsCountTheirLength()
    {
        const string program = "/s 1000000 string def [/DeviceN [ 30 { s } repeat ] /DeviceGray { 30 { pop } repeat 0 }] setcolorspace";
        Assert.Equal("MaxMemory", LimitOf(program, memory: 16 << 20));
    }

    [Theory]
    [InlineData("[/DeviceN [ 30 { n } repeat ] /DeviceGray { 30 { pop } repeat 0 }] setcolorspace")]
    [InlineData("30 { { [ n ] setcolorspace } stopped { clear } if } repeat")]
    public void ALongNameIsNotMadeIntoTextForEveryUse(string use)
    {
        PostScriptInterpreter interpreter = new();
        byte[] program = Bytes("/n 1000000 string cvn def " + use);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(interpreter.Run(program).Succeeded);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 << 20);
    }

    [Fact]
    public void ReadingAColorTableCountsEveryString()
    {
        const string program = """
            /s 12 string def /L 65536 array def 0 1 65535 { L exch s put } for
            /cs [/CIEBasedDEFG << /WhitePoint [0.95 1 1.09] /Table [256 256 2 2 L] >>] def
            100 { cs setcolorspace } repeat
            """;
        Assert.Equal("MaxSteps", LimitOf(program, steps: 2_000_000, memory: 256 << 20));
    }

    [Fact]
    public void CvsCountsTheLengthOfAName()
    {
        const string program = "/s 1000000 string def /n s cvn def 100 { n s cvs pop } repeat";
        Assert.Equal("MaxSteps", LimitOf(program, steps: 1_000_000));
    }

    [Theory]
    [InlineData("/s 1000000 string def 0 1 63 { s exch 48 put } for 100 { s eexec } repeat")]
    [InlineData("/s 65535 string def 0 1 65534 { s exch 32 put } for /f s /ReusableStreamDecode filter def 1000 { f 0 setfileposition f eexec } repeat")]
    public void EexecCountsWhatItCopiesAndSkips(string program)
    {
        Assert.Equal("MaxSteps", LimitOf(program, steps: 1_000_000));
    }

    [Fact]
    public void ScalingAFontCountsEveryEntryOfItsCopy()
    {
        const string program = """
            8 dict dup begin
              /FontType 3 def /FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 1000 1000] def
              /Encoding StandardEncoding def /BuildGlyph { pop pop } def
              0 1 20000 { dup def } for
            end
            /F exch definefont /f exch def
            1 1 100 { f exch scalefont pop } for
            """;
        Assert.Equal("MaxMemory", LimitOf(program));
    }

    [Fact]
    public void CopyingASharedPathCountsTheStatesAndClipsLookedAt()
    {
        const string setup = """
            newpath 0 0 moveto 500 0 lineto 0 500 lineto closepath clip newpath
            100 { clipsave } repeat
            /a 100 array def 0 1 99 { a exch gstate put } for
            0 0 moveto 5000 { 1 1 rlineto } repeat
            """;
        const string rounds = " 100 { gsave 1 1 rlineto grestore } repeat";

        // 100 rounds over 100 gstates of 100 saved clips each: a million clips.
        Assert.True(StepsOf(setup + rounds) - StepsOf(setup) > 400_000);
    }

    [Fact]
    public void MergingPageDeviceDictionariesCountsEveryEntry()
    {
        const string program = """
            /d 5000 dict def 0 1 4999 { d exch 0 put } for
            200 { << /Policies d >> setpagedevice gsave } repeat
            """;
        Assert.Equal("MaxMemory", LimitOf(program, memory: 32 << 20));
    }

    // A DeviceN space of a CIE-based alternative with a table of 65,536 strings.
    private const string TableSpace = """
        /s 12 string def /L 65536 array def 0 1 65535 { L exch s put } for
        /cs [/Separation /Spot [/CIEBasedDEFG << /WhitePoint [0.95 1 1.09] /Table [256 256 2 2 L] >>] { dup dup dup }] def
        cs setcolorspace

        """;

    [Fact]
    public void WritingAColorSpaceCountsItsTable()
    {
        using PdfDocument unpainted = Convert(TableSpace);
        using PdfDocument painted = Convert(TableSpace + "0 0 1 1 rectfill");
        Assert.True(painted.PostScriptSteps - unpainted.PostScriptSteps > 65_536);
    }

    [Fact]
    public void ImagesWithATransferFunctionReadTheTableOfTheirSpaceOnce()
    {
        const string image = "<< /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /ImageMatrix [1 0 0 1 0 0] /Decode [0 1] /DataSource (a) >> image ";
        const string setup = TableSpace + "{ 1 exch sub dup mul } settransfer " + image;
        using PdfDocument warm = Convert(setup);
        long start = GC.GetAllocatedBytesForCurrentThread();
        using PdfDocument one = Convert(setup);
        long middle = GC.GetAllocatedBytesForCurrentThread();
        using PdfDocument many = Convert(setup + "20 { " + image + "} repeat");
        long end = GC.GetAllocatedBytesForCurrentThread();

        // What the twenty further images allocate, beyond what the job with one does.
        Assert.Empty(many.Warnings);
        Assert.True(end - middle - (middle - start) < 32 << 20);
    }

    [Fact]
    public void CMapSectionsCountTheirWords()
    {
        const string program = """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            { 0 begincodespacerange endcodespacerange } loop
            """;
        Assert.Equal("MaxMemory", LimitOf(program, memory: 16 << 20));
    }

    [Fact]
    public void APageThatReachesALimitAsItIsShownIsThereOnce()
    {
        const string program = "0 0 10 10 rectfill showpage";
        using PdfDocument whole = Convert(program);
        using PdfDocument stopped = Convert(program, whole.PostScriptSteps - 500);
        Assert.Contains(stopped.Warnings, w => w.Code == PdfWarningCode.PostScriptLimitReached);
        Assert.Single(stopped.Pages);
    }
}
