using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Pdf.PostScript;

using static Egap.Pdf.Tests.PostScript.PostScriptTestRunner;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// What a PostScript job may keep and do stays inside its limits, and programs that reach the edges of what operators take
/// end with a PostScript error or a <see cref="PdfLimitException"/>.
/// </summary>
public sealed class PostScriptLimitTests
{
    private static PostScriptLimits Limits(long steps = 5_000_000, long memory = 64 << 20) => new() { MaxSteps = steps, MaxMemory = memory };

    // On the PDF device, as conversion runs a program: without a device painting reads and keeps nothing.
    private static PostScriptInterpreter Interpreter(PdfDocument pdf, PostScriptLimits? limits)
    {
        PostScriptPdfDevice device = new(pdf);
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(limits ?? Limits()) { Device = device };
        interpreter.InitGraphics();
        return interpreter;
    }

    private static string ErrorOf(string program, PostScriptLimits? limits = null)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptJobResult result = Interpreter(pdf, limits).Run(Encoding.Latin1.GetBytes(program));
        Assert.False(result.Succeeded, "The program succeeded.");
        return result.ErrorName!;
    }

    private static PostScriptInterpreter Succeed(string program, PostScriptLimits? limits = null)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptInterpreter interpreter = Interpreter(pdf, limits);
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        Assert.True(result.Succeeded, $"The program failed with {result.ErrorName} in {result.Command}.");
        return interpreter;
    }

    private static PdfDocument Convert(string program) => PdfDocument.FromPostScript(Encoding.Latin1.GetBytes(program));

    private static string LimitOf(string program, long steps = 5_000_000, long memory = 64 << 20)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptInterpreter interpreter = Interpreter(pdf, Limits(steps, memory));
        return Assert.Throws<PdfLimitException>(() => interpreter.Run(Encoding.Latin1.GetBytes(program))).Limit;
    }

    // ----- procedures that change the operand stack under an operator -----

    [Theory]
    [InlineData("{ clear (4142) } /ASCIIHexDecode filter read")]
    [InlineData("{ clear 10 string } /ASCIIHexEncode filter 65 write 1")]
    [InlineData("{ clear () } /ReusableStreamDecode filter")]
    [InlineData("1 setobjectformat /f { clear 10 string } /NullEncode filter def f 5 0 writeobject 1 pop")]
    public void ADataProcedureThatTakesOperandsUnderflows(string program)
    {
        Assert.Equal("stackunderflow", ErrorOf(program));
    }

    [Fact]
    public void AMaskedImageDataProcedureMayClearTheStack()
    {
        PostScriptInterpreter interpreter = Succeed("/DeviceGray setcolorspace << /ImageType 3 /InterleaveType 1 /DataDict << /ImageType 1 /Width 1 /Height 1 "
            + "/BitsPerComponent 8 /ImageMatrix [1 0 0 1 0 0] /DataSource { clear (ab) } >> /MaskDict << /ImageType 1 /Width 1 /Height 1 "
            + "/BitsPerComponent 8 /ImageMatrix [1 0 0 1 0 0] >> >> image 1");
        Assert.Equal(1, interpreter.OperandCount);
    }

    [Fact]
    public void APaintProcedureDoesNotTakeTheOperandsOfImageMask()
    {
        PostScriptInterpreter interpreter = Succeed("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 "
            + "/PaintProc { clear } >> matrix makepattern setpattern 8 1 true [8 0 0 1 0 0] <80> imagemask");
        Assert.Equal(0, interpreter.OperandCount);
    }

    [Fact]
    public void AnImageProcedureMayNotUnbalanceAWriteWhileAFilterCloses()
    {
        Assert.Equal("ioerror", ErrorOf("/arm false def /T { pop pop arm { /arm false def F (x) writestring } if 100 string } def "
            + "/F /T load /FlateEncode filter def F (abc) writestring /arm true def F closefile"));
    }

    // ----- errors instead of other exceptions -----

    [Fact]
    public void ACodePastTheIntegerRangeIsARangeCheck()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptPdfDevice device = new(pdf);
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(Limits()) { Device = device };
        interpreter.InitGraphics();
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes("/Low /Identity-H [/Helvetica] composefont pop "
            + "/T << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 6 /SubsVector <03> /Encoding [0] /FDepVector [/Low findfont] >> definefont "
            + "10 scalefont setfont 0 0 moveto <FFFFFFFF> show"));
        Assert.Equal("rangecheck", result.ErrorName);
    }

    [Fact]
    public void ImageRowsPastTheRangeOfALengthAreALimitCheck()
    {
        Assert.Equal("limitcheck", ErrorOf("/DeviceRGB setcolorspace /d << /ImageType 1 /Width 2147483647 /Height 2147483647 /BitsPerComponent 16 "
            + "/ImageMatrix [1 0 0 1 0 0] /DataSource (x) >> def /m d dup length dict copy def m /DataSource undef << /ImageType 3 /InterleaveType 1 /DataDict d /MaskDict m >> image"));
    }

    [Theory]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /RangeABC [1 0 0 1 0 1] >>] setcolorspace")]
    [InlineData("[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /RangeA [1 0] >>] setcolorspace")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /RangeLMN [0 1 1 0 0 1] >>] setcolorspace")]
    public void ARangeWithItsEndsSwappedIsARangeCheck(string program)
    {
        Assert.Equal("rangecheck", ErrorOf(program));
    }

    [Fact]
    public void FlateDataThatAsksForADictionaryIsAnIOError()
    {
        Assert.Equal("ioerror", ErrorOf("<782000000001000000000000> /FlateDecode filter read"));
    }

    [Theory]
    [InlineData("/Courier findfont 1e38 scalefont setfont (MMMMMMMMMM) stringwidth")]
    public void AWidthPastARealIsAnUndefinedResult(string program)
    {
        Assert.Equal("undefinedresult", ErrorOf(program));
    }

    [Fact]
    public void FunctionsNestedPastWhatCanBeSampledAreALimitCheck()
    {
        Assert.Equal("limitcheck", ErrorOf("/f << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> def "
            + "10 { /f << /FunctionType 3 /Domain [0 1] /Functions [f] /Bounds [] /Encode [0 1] >> def } repeat "
            + "<< /ShadingType 2 /ColorSpace [/CIEBasedA << /WhitePoint [0.95 1 1.09] >>] /Coords [0 0 100 0] /Function f >> shfill"));
    }

    [Fact]
    public void AnIndexedImageFromJpegDataDraws()
    {
        using PdfDocument pdf = Convert("[/Indexed /DeviceRGB 255 768 string] setcolorspace /s 5000 string def "
            + "/e s << /Columns 8 /Rows 8 /Colors 1 >> /DCTEncode filter def e 64 string writestring e closefile "
            + "<< /ImageType 1 /Width 8 /Height 8 /BitsPerComponent 8 /Decode [0 255] /ImageMatrix [8 0 0 8 0 0] "
            + "/DataSource s /DCTDecode filter >> image showpage");
        Assert.Single(pdf.Pages);
    }

    [Theory]
    [InlineData("/a [612 792] def << /PageSize a >> setpagedevice a 0 0 put << /Duplex false >> setpagedevice showpage")]
    [InlineData("<< /PageSize [612 792] >> setpagedevice currentpagedevice /PageSize get 0 0 put << /Duplex false >> setpagedevice showpage")]
    public void WritingAPageSizeArrayLaterLeavesThePageAsItWas(string program)
    {
        using PdfDocument pdf = Convert(program);
        Assert.Equal(612, pdf.Pages[0].MediaBox.Width, 3);
    }

    [Fact]
    public void AnEncapsulatedBoxPastAnyPageGivesTheDefaultSize()
    {
        using PdfDocument pdf = Convert("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: -1e308 -1e308 1e308 1e308\n%%EndComments\n0 0 10 10 rectfill showpage\n");
        Assert.Equal(612, pdf.Pages[0].MediaBox.Width, 3);
        Assert.Equal(792, pdf.Pages[0].MediaBox.Height, 3);
    }

    [Fact]
    public void APatternMadeBeforeThePageSizeIsSetKeepsWhatIsOnThePage()
    {
        using PdfDocument pdf = Convert("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 "
            + "/PaintProc { pop 0 0 5 5 rectfill } >> matrix makepattern /P exch def << /PageSize [595 842] >> setpagedevice "
            + "100 100 50 50 rectfill P setpattern 200 200 50 50 rectfill showpage");
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal(new Rgba8(0, 0, 0, 255), page.GetPixel(125, 842 - 125));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void StartingAJobOverASaveMadeByEndPageIsRefused()
    {
        // On a thread of its own, so a job that does not end cannot hold up the other tests.
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptInterpreter interpreter = Interpreter(pdf, null);
        PostScriptJobResult? result = null;
        Thread job = new(() => result = interpreter.Run("gsave << /EndPage { pop pop save pop false } >> setpagedevice true (x) startjob"u8.ToArray()))
        {
            IsBackground = true,
        };
        job.Start();
        Assert.True(job.Join(TimeSpan.FromSeconds(10)), "The job did not end.");
        Assert.Equal("invalidaccess", result?.ErrorName);
    }

    [Fact]
    public void AHugeArcIsDrawnWithFewCurves()
    {
        Assert.Equal("true", Stack("0 0 1 0 1e21 arc /n 0 def { pop pop } { pop pop } { 6 { pop } repeat /n n 1 add def } { } pathforall n 13 lt", Limits()));
    }

    // ----- chains, nesting and names -----

    [Theory]
    [InlineData("(41) 200 { /ASCIIHexDecode filter } repeat read")]
    [InlineData("10 string 200 { /NullEncode filter } repeat dup (a) writestring flushfile")]
    public void AChainOfFiltersPastTheLimitIsALimitCheck(string program)
    {
        Assert.Equal("limitcheck", ErrorOf(program));
    }

    [Fact]
    public void NamesMadeToShareAHashDoNot()
    {
        PsNameTable names = new();
        string[] blocks = ["l9OnH8aa", "mCCnq2aa"];
        HashSet<int> hashes = [];
        for (int i = 0; i < 64; i++)
        {
            StringBuilder name = new();
            for (int bit = 0; bit < 6; bit++)
            {
                name.Append(blocks[0].AsSpan(((i >> bit) & 1) * 4, 4)).Append(blocks[1].AsSpan(((i >> bit) & 1) * 4, 4));
            }

            hashes.Add(names.Get(name.ToString()).Hash);
        }

        Assert.True(hashes.Count > 60, $"{hashes.Count} hashes for 64 names.");
    }

    // ----- work counted in steps -----

    [Theory]
    [InlineData("/s 100000 string def 100 { currentdict s known pop } repeat", 100_000)]
    [InlineData("mark 0 1 9000 {} for 100 { counttomark pop } repeat", 60_000)]
    [InlineData("/f { dup 0 gt { 1 sub f 0 pop } { pop 1000 { save restore } repeat } ifelse } def 900 f", 100_000)]
    [InlineData("0 0 moveto 100000 { 1 1 rlineto } repeat 100 { pathbbox pop pop pop pop } repeat", 1_000_000)]
    [InlineData("0 0 moveto 20000 { 1 0 rlineto } repeat 100 { gsave 0 0 rlineto grestore } repeat", 300_000)]
    [InlineData("0 0 moveto 20000 { 1 0 rlineto } repeat 100 { gsave clip grestore } repeat", 300_000)]
    [InlineData("/Helvetica findfont setfont 0 0 moveto /n 100000 array def 0 1 99999 { n exch 0 put } for 100 { () n xshow } repeat", 1_000_000)]
    [InlineData("1 1 200 { 10 string cvs cvn 0 /Generic defineresource pop } for 100000 string { pop } 100 string /Generic resourceforall", 50_000)]
    public void RepeatedWorkOverLargeObjectsCountsAsSteps(string program, long steps)
    {
        Assert.Equal("MaxSteps", LimitOf(program, steps));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SearchingForALongStringTakesTimeInProportion()
    {
        Stopwatch watch = Stopwatch.StartNew();
        Succeed("/h 4000000 string def h 2000000 2 put /k 1 def { k 1000000 ge { exit } if h 2000000 k add h 2000000 k getinterval putinterval /k k 2 mul def } loop "
            + "h 2000000 k add h 2000000 2000000 k sub getinterval putinterval /n 2000000 string def n 1000000 1 put n 1999999 2 put "
            + "h n search pop", Limits(20_000_000, 64 << 20));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"The search took {watch.Elapsed}.");
    }

    [Fact]
    public void ALongSearchFindsWhatAShortOneWould()
    {
        Random random = new(1);
        for (int round = 0; round < 3000; round++)
        {
            byte[] text = new byte[random.Next(0, 600)];
            byte[] word = new byte[random.Next(65, 200)];
            int letters = random.Next(1, 4);
            int period = random.Next(1, 90);
            for (int i = 0; i < word.Length; i++)
            {
                word[i] = i >= period && round % 2 == 0 ? word[i - period] : (byte)random.Next(letters);
            }

            for (int i = 0; i < text.Length; i++)
            {
                text[i] = round % 3 == 0 ? word[i % word.Length] : (byte)random.Next(letters);
            }

            if (text.Length > word.Length && round % 4 < 2)
            {
                word.CopyTo(text.AsSpan(random.Next(text.Length - word.Length)));
            }

            Assert.Equal(text.AsSpan().IndexOf(word), PsSearch.IndexOf(text, word));
        }
    }

    // ----- memory counted -----

    [Theory]
    [InlineData("0 1 99 { pop 100000 dict } for", 2 << 20)]
    [InlineData("0 0 moveto 20000 { 1 0 rlineto } repeat 100 { gsave 0 0 rlineto } repeat", 8 << 20)]
    [InlineData("300 { 10 10 100 100 rectfill } repeat 1000 { copypage } repeat", 2 << 20)]
    [InlineData("0 0 moveto 0 1 9999 { dup 613 mod exch 791 mod lineto } for 150 { gsave fill grestore } repeat", 8 << 20)]
    [InlineData("3000 { save [/Separation /X /DeviceRGB {dup dup} dup length array copy cvx] setcolorspace 1 setcolor 0 0 1 1 rectfill restore } repeat", 1 << 20)]
    [InlineData("/Helvetica findfont 10 scalefont setfont 1000000 string stringwidth", 32 << 20)]
    [InlineData("/C << /CIDFontType 4 /FontMatrix [25 0 0 25 0 0] /FontBBox [0 0 0 0] >> /CIDFont defineresource /c exch def "
        + "/b 100000 string def /BitmapFontInit /ProcSet findresource begin 0 1 99 { save exch [0 0 0 0 8000 100] b 3 -1 roll c addglyph restore } for", 4 << 20)]
    [InlineData("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /n 100000 string cvn def 1 beginbfchar 100 { /n load } repeat endbfchar", 4 << 20)]
    public void WhatAJobKeepsCountsAsMemory(string program, long memory)
    {
        Assert.Equal("MaxMemory", LimitOf(program, memory: memory));
    }

    [Fact]
    public void FunctionsSharedManyTimesCountEachTime()
    {
        Assert.Equal("MaxMemory", LimitOf("/f << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> def "
            + "3 { /f << /FunctionType 3 /Domain [0 1] /Functions [ 50 { f } repeat ] /Bounds [ 49 { 0 } repeat ] /Encode [ 50 { 0 1 } repeat ] >> def } repeat "
            + "<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function f >> shfill", steps: 100_000_000));
    }

    [Fact]
    public void ImageSourcesShareTheMemoryLeft()
    {
        // Four sources of 4 MB each where 10 MB is left: refused at the third, not after all four are held.
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptInterpreter interpreter = Interpreter(pdf, Limits(memory: 10 << 20));
        long before = GC.GetAllocatedBytesForCurrentThread();
        PostScriptJobResult result = interpreter.Run("2000 2000 8 [2000 0 0 2000 0 0] (a) (b) (c) (d) true 4 colorimage"u8.ToArray());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("limitcheck", result.ErrorName);
        Assert.True(allocated < 12 << 20, $"{allocated:N0} bytes were allocated.");
    }

    [Fact]
    public void ManyColorantsSampledPointByPointAreALimit()
    {
        StringBuilder names = new();
        for (int i = 0; i < 32; i++)
        {
            names.Append(CultureInfo.InvariantCulture, $"/A{i} ");
        }

        LimitOf($"[/DeviceN [{names}] /DeviceRGB {{ 32 {{ pop }} repeat 0 0 0 }}] setcolorspace 0 0 100 100 rectfill showpage");
    }

    [Fact]
    public void ProceduresSharedManyTimesAreNotWrittenOut()
    {
        PostScriptInterpreter interpreter = Succeed("/p { } def 3 { /p [ 100 { true /p load /if cvx } repeat ] cvx def } repeat /p load");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.False(PsCalculator.TryWrite(interpreter.Peek(), out _));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
    }

    [Theory]
    [InlineData("/s 100000 string def /CIDInit /ProcSet findresource begin begincmap 1 beginbfrange <0000> <00FF> [ 256 { s cvn } repeat ] endbfrange", 80 << 20)]
    [InlineData("/s 196608 string def /t 256 array def 0 1 255 { t exch s put } for [/CIEBasedDEF << /WhitePoint [0.9505 1 1.089] /Table [256 256 256 t] >>] setcolorspace", 10 << 20)]
    public void RepeatedLargeValuesAreCopiedOnce(string program, int most)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        Succeed(program);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < most, $"{allocated:N0} bytes were allocated.");
    }

    [Fact]
    public void AFlattenedPathIsMeasuredBeforeItIsBuilt()
    {
        PostScriptInterpreter interpreter = Succeed("0 0 moveto 6000 { 100000 0 0 100000 100000 100000 curveto } repeat");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("limitcheck", interpreter.Run("flattenpath"u8.ToArray()).ErrorName);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 20 << 20, $"{allocated:N0} bytes were allocated.");
    }

    [Fact]
    public void TablesThatOverlapCountEachTimeTheyAreCopied()
    {
        byte[] font = WithSharedTables(PostScriptTestFonts.Incremental().Font, count: 100, length: 1 << 20);
        ushort a = PostScriptTestFonts.GlyphOf(PostScriptTestFonts.NotoSans, 'A');
        Assert.Equal("MaxMemory", LimitOf("/F << /FontType 42 /FontName /F /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0] "
            + "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 65 /A put "
            + string.Create(CultureInfo.InvariantCulture, $"/CharStrings << /.notdef 0 /A {a} >> /GlyphDirectory 100 dict ")
            + $"/sfnts {PostScriptTestFonts.Sfnts(font)} >> definefont pop /F 50 selectfont 10 10 moveto (A) show showpage", steps: 100_000_000, memory: 32 << 20));
    }

    // A copy of the font with a number of further tables, each the same stretch of bytes.
    private static byte[] WithSharedTables(byte[] font, int count, int length)
    {
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        int directory = 12 + (tables * 16), added = count * 16;
        byte[] made = new byte[font.Length + added + length];
        font.AsSpan(0, directory).CopyTo(made);
        font.AsSpan(directory).CopyTo(made.AsSpan(directory + added));
        BinaryPrimitives.WriteUInt16BigEndian(made.AsSpan(4), (ushort)(tables + count));
        for (int i = 0; i < tables; i++)
        {
            Span<byte> offset = made.AsSpan(12 + (i * 16) + 8, 4);
            BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)added);
        }

        for (int i = 0; i < count; i++)
        {
            Span<byte> record = made.AsSpan(directory + (i * 16), 16);
            Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"z{i:000}"), record);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)(font.Length + added));
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)length);
        }

        return made;
    }
}

/// <summary>Measures what stays on the heap, so it runs with nothing beside it.</summary>
[Collection(nameof(PostScriptRetentionTests))]
[CollectionDefinition(nameof(PostScriptRetentionTests), DisableParallelization = true)]
public sealed class PostScriptRetentionTests
{
    [Fact]
    public void RestoreFreesACMapAndItsDictionary()
    {
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = 20_000_000 });
        long before = GC.GetTotalMemory(forceFullCollection: true);
        PostScriptJobResult result = interpreter.Run("/CIDInit /ProcSet findresource begin 10 { save 3 dict begin /s 30000000 string def endcmap end restore } repeat"u8.ToArray());
        Assert.True(result.Succeeded, $"The program failed with {result.ErrorName} in {result.Command}.");
        long held = GC.GetTotalMemory(forceFullCollection: true) - before;
        GC.KeepAlive(interpreter);
        Assert.True(held < 150_000_000, $"{held:N0} bytes are still held.");
    }
}
