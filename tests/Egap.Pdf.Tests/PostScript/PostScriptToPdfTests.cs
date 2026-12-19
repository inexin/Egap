using System.Text;

using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Tests.PostScript;

/// <summary><see cref="PdfDocument.FromPostScript(ReadOnlyMemory{byte}, PdfPostScriptOptions?, CancellationToken)"/> and <see cref="PostScriptInfo"/>.</summary>
public sealed class PostScriptToPdfTests
{
    private static ReadOnlyMemory<byte> Bytes(string text) => Encoding.Latin1.GetBytes(text);

    [Fact]
    public void EachShowPageIsAPage()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n0 0 72 72 rectfill showpage 1 0 0 setrgbcolor 0 0 72 72 rectfill showpage\n"));
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(new PdfRectangle(0, 0, 612, 792), pdf.Pages[0].MediaBox);
        Assert.Contains(pdf.Pages[1].GetContent(), op => op.Operator == "rg");
    }

    [Fact]
    public void PrintJobsWrappedInPjlRunTheirPostScript()
    {
        const string job = "\u001b%-12345X@PJL JOB\r\n@PJL SET RET=MEDIUM\r\n@PJL ENTER LANGUAGE=POSTSCRIPT\r\n"
            + "%!PS-Adobe-3.0\r\n%%Title: Wrapped\r\n%%EndComments\r\n0 0 72 72 rectfill showpage\r\n\u001b%-12345X@PJL EOJ\r\n\u001b%-12345X";
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes(job));
        Assert.Single(pdf.Pages);
        Assert.Empty(pdf.Warnings);
        Assert.Equal("Wrapped", PostScriptInfo.Read(Bytes(job)).Title);
    }

    [Fact]
    public void MarksWithoutShowPageMakeAPage()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n0 0 72 72 rectfill\n"));
        Assert.Single(pdf.Pages);
    }

    [Theory]
    [InlineData("1 setgray clippath fill")]
    [InlineData("1 1 1 setrgbcolor 0 0 612 792 rectfill")]
    [InlineData("0 0 0 0 setcmykcolor 0 0 612 792 rectfill 5 setlinewidth 0 0 moveto 9 9 lineto stroke")]
    [InlineData("gsave 0 0 99 99 rectfill grestore erasepage 1 setgray 0 0 612 792 rectfill")]
    [InlineData("9 9 99 99 rectclip 1 setgray 0 0 612 792 rectfill")]
    [InlineData("true setoverprint 0 0 0 0 setcmykcolor 0 0 612 792 rectfill")]
    public void WhitePaintAfterTheLastPageMakesNoPage(string rest)
    {
        // Programs that put several pages on a sheet clear the next one before they know there is none.
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes($"%!PS\n9 9 72 72 rectfill copypage erasepage {rest}\n"));
        Assert.Single(pdf.Pages);
        using PdfDocument shown = PdfDocument.FromPostScript(Bytes($"%!PS\n9 9 72 72 rectfill showpage {rest}\n"));
        Assert.Single(shown.Pages);
    }

    [Theory]
    [InlineData("1 setgray clippath fill showpage")]
    [InlineData("1 1 1 setrgbcolor 0 0 612 792 rectfill copypage")]
    [InlineData("showpage")]
    public void AWhitePageTheProgramShowsIsAPage(string last)
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes($"%!PS\n9 9 72 72 rectfill showpage {last}\n"));
        Assert.Equal(2, pdf.Pages.Count);
    }

    [Theory]
    [InlineData("1 setgray clippath fill 0 setgray 9 9 72 72 rectfill")]
    [InlineData("0 setgray 9 9 72 72 rectfill 1 setgray 99 99 72 72 rectfill")]
    [InlineData("0.99 setgray clippath fill")]
    [InlineData("{1 exch sub} settransfer 1 setgray clippath fill")]
    [InlineData("[/Separation /Spot /DeviceGray {pop 1}] setcolorspace 1 setcolor 9 9 72 72 rectfill")]
    [InlineData("1 setgray 72 72 moveto /Helvetica 20 selectfont (white text) show")]
    [InlineData("1 setgray 72 72 scale 1 1 true [1 0 0 1 0 0] {<80>} imagemask")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setpattern 0 0 612 792 rectfill")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setpattern 20 setlinewidth 0 0 moveto 612 792 lineto stroke")]
    [InlineData("1 setgray clippath fill << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setpattern clippath fill")]
    [InlineData("[/Pattern /DeviceGray] setcolorspace 0 << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setcolor 0 0 612 792 rectfill")]
    [InlineData("[/Pattern /DeviceGray] setcolorspace 1 << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setcolor 0 0 612 792 rectfill")]
    [InlineData("[/Pattern /DeviceCMYK] setcolorspace 0 0 0 0 << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc {pop 0 0 5 5 rectfill} >> matrix makepattern setcolor 0 0 612 792 rectfill")]
    [InlineData("<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 612 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> >> matrix makepattern setpattern 0 0 612 792 rectfill")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 612 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> shfill")]
    [InlineData("612 792 scale 1 1 8 [1 0 0 1 0 0] {<80>} image")]
    [InlineData("[/Indexed /DeviceRGB 0 <FF0000>] setcolorspace 0 setcolor 0 0 612 792 rectfill")]
    [InlineData("true setoverprint 0 0 0 0.5 setcmykcolor 0 0 612 792 rectfill")]
    [InlineData("9 9 99 99 rectclip 0 setgray 0 0 612 792 rectfill")]
    public void OtherPaintAfterTheLastPageIsKept(string rest)
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes($"%!PS\n9 9 72 72 rectfill showpage {rest}\n"));
        Assert.Equal(2, pdf.Pages.Count);
    }

    [Fact]
    public void WhitePaintAloneIsStillTheFilesOnlyPage()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n1 setgray clippath fill\n"));
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void EpsIsOnePageTheSizeOfItsBox()
    {
        const string eps = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 10 20 110 70\n%%HiResBoundingBox: 10.5 20 110 70.25\n%%EndComments\n"
            + "<< /PageSize [999 999] >> setpagedevice 10 20 100 50 rectfill\n%%EOF\n";
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes(eps));
        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Equal(99.5, page.MediaBox.Width, 3);
        Assert.Equal(50.25, page.MediaBox.Height, 3);
    }

    [Fact]
    public void EpsThatShowsNoPageStillMakesOne()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 10 10\n"));
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void DosEpsIsReadThroughItsHeader()
    {
        byte[] ps = Encoding.Latin1.GetBytes("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 50 40\n0 0 50 40 rectfill\n");
        byte[] file = new byte[30 + ps.Length];
        file[0] = 0xC5;
        file[1] = 0xD0;
        file[2] = 0xD3;
        file[3] = 0xC6;
        BitConverter.TryWriteBytes(file.AsSpan(4), 30);
        BitConverter.TryWriteBytes(file.AsSpan(8), ps.Length);
        file[28] = 0xFF;
        file[29] = 0xFF;
        ps.CopyTo(file, 30);

        PostScriptInfo info = PostScriptInfo.Read(file);
        Assert.True(info.HasBinaryHeader);
        Assert.True(info.IsEncapsulated);
        using PdfDocument pdf = PdfDocument.FromPostScript(file);
        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Equal(50, page.MediaBox.Width, 3);
    }

    [Fact]
    public void PageSizeComesFromSetPageDeviceThenTheBox()
    {
        using PdfDocument fromDevice = PdfDocument.FromPostScript(Bytes("%!PS\n<< /PageSize [200 300] >> setpagedevice showpage\n"));
        Assert.Equal(new PdfRectangle(0, 0, 200, 300), fromDevice.Pages[0].MediaBox);
        using PdfDocument fromBox = PdfDocument.FromPostScript(Bytes("%!PS-Adobe-3.0\n%%BoundingBox: 0 0 400 500\n%%EndComments\nshowpage\n"));
        Assert.Equal(new PdfRectangle(0, 0, 400, 500), fromBox.Pages[0].MediaBox);
        using PdfDocument letter = PdfDocument.FromPostScript(Bytes("%!PS\nshowpage\n"));
        Assert.Equal(new PdfRectangle(0, 0, 612, 792), letter.Pages[0].MediaBox);
    }

    [Fact]
    public void JobThatFailsKeepsItsFinishedPages()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n0 0 1 1 rectfill showpage 0 0 1 1 rectfill showpage nosuchoperator showpage\n"));
        Assert.Equal(2, pdf.Pages.Count);
        PdfWarning warning = Assert.Single(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptError);
        Assert.Contains("undefined", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoopingJobStopsAtTheStepLimitWithItsPages()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\nshowpage { } loop\n"), new PdfPostScriptOptions { MaxSteps = 100_000 });
        Assert.Single(pdf.Pages);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptLimitReached);
    }

    [Fact]
    public void MemoryHungryJobStopsAtTheMemoryLimit()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\nshowpage { 1000000 string } loop\n"), new PdfPostScriptOptions { MaxMemory = 8 << 20 });
        Assert.Single(pdf.Pages);
        Assert.Contains(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptLimitReached or PdfWarningCode.PostScriptError);
    }

    [Fact]
    public void PagesPicksPages()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(
            Bytes("%!PS\n1 1 5 { pop 0 0 1 1 rectfill showpage } for\n"),
            new PdfPostScriptOptions { Pages = PdfPageRange.Parse("2,4") });
        Assert.Equal(2, pdf.Pages.Count);
    }

    [Fact]
    public void CancellationStopsTheJob()
    {
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfDocument.FromPostScript(Bytes("%!PS\n{ } loop\n"), null, cancel.Token));
    }

    [Theory]
    [InlineData(0L, 1L)]
    [InlineData(1L, 0L)]
    [InlineData(-1L, 1L)]
    public void LimitsMustBePositive(long steps, long memory)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfPostScriptOptions { MaxSteps = steps == 0 ? 0 : steps, MaxMemory = memory == 0 ? 0 : memory });
    }

    [Fact]
    public void ProgramCannotReachTheDisk()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n(C:/Windows/win.ini) (r) file pop showpage\n"));
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptError);
    }

    [Fact]
    public void StreamAndPathOverloadsAgree()
    {
        byte[] data = Encoding.Latin1.GetBytes("%!PS\n%%Title: (Two)\n0 0 1 1 rectfill showpage showpage\n");
        string path = Path.Combine(Path.GetTempPath(), $"egap-ps-{Guid.NewGuid():N}.ps");
        File.WriteAllBytes(path, data);
        try
        {
            using PdfDocument fromPath = PdfDocument.FromPostScript(path);
            using MemoryStream stream = new(data);
            using PdfDocument fromStream = PdfDocument.FromPostScript(stream);
            Assert.Equal(2, fromPath.Pages.Count);
            Assert.Equal(2, fromStream.Pages.Count);
            Assert.Equal("Two", fromPath.Metadata.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ResultSavesAndOpens()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes("%!PS\n[/Separation /Spot /DeviceCMYK { 0 0 0 4 -1 roll }] setcolorspace 1 setcolor true setoverprint 0 0 100 100 rectfill showpage\n"));
        using MemoryStream saved = new();
        pdf.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        Assert.Single(reopened.Pages);
    }

    [Fact]
    public void InfoReadsTheComments()
    {
        PostScriptInfo info = PostScriptInfo.Read(Bytes("""
            %!PS-Adobe-3.0
            %%Title: (A \(b\) c)
            %%Creator: Tool 1.0
            %%CreationDate: 2026-12-11
            %%For: Someone
            %%Pages: (atend)
            %%BoundingBox: (atend)
            %%LanguageLevel: 2
            %%EndComments
            showpage
            %%Trailer
            %%Pages: 3
            %%BoundingBox: 0 0 100 200
            %%EOF
            """));
        Assert.False(info.IsEncapsulated);
        Assert.Equal("3.0", info.DscVersion);
        Assert.Equal("A (b) c", info.Title);
        Assert.Equal("Tool 1.0", info.Creator);
        Assert.Equal("2026-12-11", info.CreationDate);
        Assert.Equal("Someone", info.For);
        Assert.Equal(3, info.Pages);
        Assert.Equal(new PdfRectangle(0, 0, 100, 200), info.BoundingBox);
        Assert.Equal(2, info.LanguageLevel);
    }

    [Fact]
    public void InfoLeavesOutTheCommentsOfAnIncludedFile()
    {
        // DSC 3.0: what is between %%BeginDocument and %%EndDocument, however deep, is about the included file.
        const string included = "%%BeginDocument: a.eps\n%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: (atend)\n%%BeginDocument: b.eps\n%%Trailer\n%%BoundingBox: 0 0 1 1\n%%EndDocument\n"
            + "%%Trailer\n%%BoundingBox: 0 0 2 2\n%%Pages: 9\n%%EOF\n%%EndDocument\n";
        const string header = "%!PS-Adobe-3.0\n%%BoundingBox: (atend)\n%%Pages: (atend)\n%%EndComments\n";
        PostScriptInfo info = PostScriptInfo.Read(Bytes(header + included + "%%Trailer\n%%BoundingBox: 0 0 3 4\n%%Pages: 1\n%%EOF\n"));
        Assert.Equal(new PdfRectangle(0, 0, 3, 4), info.BoundingBox);
        Assert.Equal(1, info.Pages);
        info = PostScriptInfo.Read(Bytes(header + included + "%%EOF\n"));
        Assert.Null(info.BoundingBox);
        Assert.Null(info.Pages);
        info = PostScriptInfo.Read(Bytes(header + "(%%Trailer) pop\n%%EOF\n"));
        Assert.Null(info.BoundingBox);
    }

    [Theory]
    [InlineData("\u0004%!PS-Adobe-3.0 EPSF-3.0\r\n%%BoundingBox: 1 2 11 22\r\n%%EndComments\r\n1 2 10 20 rectfill\r\n\u0004")]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\r%%BoundingBox:\t1 2\t11 22 \r%%EndComments\r1 2 10 20 rectfill\r%%EOF\r")]
    [InlineData("%!PS-Adobe-2.0 EPSF-1.2\n%%BoundingBox:1 2 11 22\n1 2 10 20 rectfill\n")]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 1 2 11 22\n%%BoundingBox: 0 0 99 99\n%%EndComments\n%%BoundingBox: 0 0 98 98\n1 2 10 20 rectfill\n%%EOF\n")]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: (atend)\n%%EndComments\n1 2 10 20 rectfill\n%%Trailer\n%%BoundingBox: 1 2 11 22\n%%EOF\n")]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 1 2 11 22\n%%Orientation: Landscape\n%%EndComments\n%%Page: 1 1\n%%PageOrientation: Landscape\n1 2 10 20 rectfill\nshowpage\n%%EOF\n")]
    public void TheBoxIsReadFromAnyWayOfWritingIt(string eps)
    {
        Assert.True(PostScriptInfo.Read(Bytes(eps)).IsEncapsulated);
        Assert.Equal(new PdfRectangle(1, 2, 11, 22), PostScriptInfo.Read(Bytes(eps)).BoundingBox);
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes(eps));
        Assert.Empty(pdf.Warnings);
        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Equal((10.0, 20.0), (page.MediaBox.Width, page.MediaBox.Height));
        Assert.Equal(0, page.Rotate);
        using Raster<Rgba8> drawn = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.True(drawn.Row(0)[0].R < 10 && drawn.Row(19)[9].R < 10, "The box is not filled.");
    }

    [Fact]
    public void ResourcesAndDocumentsInsideTheFileRunAsTheProgramHasThem()
    {
        // The structuring comments are comments to the interpreter: what they bracket runs, and what follows %%EOF does too.
        const string job = "%!PS-Adobe-3.0\n%%Pages: 7\n%%EndComments\n%%BeginProlog\n%%BeginResource: procset P 1 0\n/Box { 0 0 20 20 rectfill } def\n%%EndResource\n%%EndProlog\n"
            + "%%Page: one 1\n/showpage load /showpage {} def\n%%BeginDocument: in.eps\n%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 5 5\nBox showpage\n%%Trailer\n%%EOF\n%%EndDocument\n/showpage exch def showpage\n"
            + "%%Page: two 2\n%%BeginData: 4 Binary Bytes\n(%%EOF) pop\n%%EndData\nBox showpage\n%%Trailer\n%%EOF\nBox showpage\n";
        using PdfDocument pdf = PdfDocument.FromPostScript(Bytes(job));
        Assert.Empty(pdf.Warnings);
        Assert.Equal(3, pdf.Pages.Count);
        Assert.All(pdf.Pages, page => Assert.Equal((612.0, 792.0), (page.MediaBox.Width, page.MediaBox.Height)));
        Assert.Equal(7, PostScriptInfo.Read(Bytes(job)).Pages);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(30, 0)]
    [InlineData(30, int.MaxValue)]
    [InlineData(int.MaxValue, 5)]
    [InlineData(-1, -1)]
    public void ADosHeaderWithWrongLengthsDoesNotStopTheReader(int offset, int length)
    {
        byte[] file = new byte[80];
        (file[0], file[1], file[2], file[3]) = (0xC5, 0xD0, 0xD3, 0xC6);
        BitConverter.TryWriteBytes(file.AsSpan(4), offset);
        BitConverter.TryWriteBytes(file.AsSpan(8), length);
        Encoding.Latin1.GetBytes("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 9 9\n", file.AsSpan(30));
        Assert.True(PostScriptInfo.Read(file).HasBinaryHeader);
        using PdfDocument pdf = PdfDocument.FromPostScript(file);
        Assert.InRange(pdf.Pages.Count, 0, 1);
    }

    [Fact]
    public void InfoOfNonPostScriptIsEmpty()
    {
        PostScriptInfo info = PostScriptInfo.Read(Bytes("not postscript"));
        Assert.Null(info.Pages);
        Assert.Null(info.BoundingBox);
        Assert.False(info.IsEncapsulated);
    }

    [Fact]
    public void InfoIgnoresABrokenBox()
    {
        PostScriptInfo info = PostScriptInfo.Read(Bytes("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 x 10\n%%HiResBoundingBox: 1e999 0 1 1\n"));
        Assert.True(info.IsEncapsulated);
        Assert.Null(info.BoundingBox);
        Assert.Null(info.HiResBoundingBox);
    }
}
