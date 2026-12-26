using System.Buffers.Binary;
using System.Text;

using Egami;
using Egami.Formats.Tiff;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;

namespace Egap.Documents.Tests;

/// <summary>EPS pictures, each made here: drawn by their PostScript, red on the left half and blue on the right, else by their previews.</summary>
public sealed class EpsPictureTests
{
    private const string Header = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 40 20\n%%Creator: (Egap tests)\n%%EndComments\n";

    private const string Body = "1 0 0 setrgbcolor 0 0 20 20 rectfill 0 0 1 setrgbcolor 20 0 20 20 rectfill\n%%EOF\n";

    private static readonly Rgba8 Red = new(255, 0, 0, 255), Blue = new(0, 0, 255, 255);

    /// <summary>An EPS file with a DOS binary header pointing at a TIFF or WMF preview.</summary>
    private static byte[] WithBinaryHeader(byte[]? tiff, byte[]? wmf, string body = Body)
    {
        byte[] postScript = Encoding.ASCII.GetBytes(Header + body);
        using MemoryStream file = new();
        byte[] header = new byte[30];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0xC5D0D3C6);
        int at = 30;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), at);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), postScript.Length);
        at += postScript.Length;
        if (wmf is not null)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), at);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), wmf.Length);
            at += wmf.Length;
        }

        if (tiff is not null)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), at);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), tiff.Length);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFF);
        file.Write(header);
        file.Write(postScript);
        file.Write(wmf ?? []);
        file.Write(tiff ?? []);
        return file.ToArray();
    }

    private static byte[] Tiff()
    {
        using Raster<Rgba8> raster = Raster.Create(40, 20, Red);
        for (int y = 0; y < 20; y++)
        {
            raster.Row(y)[20..].Fill(Blue);
        }

        using MemoryStream stream = new();
        raster.Save(stream, TiffFormat.Info);
        return stream.ToArray();
    }

    /// <summary>A Windows metafile: a 400 by 200 window, its left half a red rectangle and its right half a blue one.</summary>
    private static byte[] Wmf()
    {
        List<ushort[]> records =
        [
            [0x020B, 0, 0], // SetWindowOrg(y, x)
            [0x020C, 200, 400], // SetWindowExt(height, width)
            [0x02FC, 0, 0x00FF, 0x0000, 0], // CreateBrushIndirect: solid, red (COLORREF 0x000000FF)
            [0x012D, 0], // SelectObject
            [0x041B, 200, 200, 0, 0], // Rectangle(bottom, right, top, left)
            [0x01F0, 0], // DeleteObject
            [0x02FC, 0, 0x0000, 0x00FF, 0], // CreateBrushIndirect: solid, blue (COLORREF 0x00FF0000)
            [0x012D, 0],
            [0x041B, 200, 400, 0, 200],
            [0x01F0, 0],
            [0x0000], // EOF
        ];
        using MemoryStream stream = new();
        byte[] word = new byte[2];
        int size = 9 + records.Sum(r => r.Length + 2), largest = records.Max(r => r.Length + 2);
        foreach (ushort value in new ushort[] { 1, 9, 0x0300, (ushort)size, (ushort)(size >> 16), 1, (ushort)largest, (ushort)(largest >> 16), 0 })
        {
            Write(value);
        }

        foreach (ushort[] record in records)
        {
            int words = record.Length + 2;
            Write((ushort)words);
            Write((ushort)(words >> 16));
            foreach (ushort value in record)
            {
                Write(value);
            }
        }

        return stream.ToArray();

        void Write(ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(word, value);
            stream.Write(word);
        }
    }

    /// <summary>Photoshop's EPS: the full image as <c>%ImageData</c> RGB hex.</summary>
    private static byte[] Photoshop()
    {
        StringBuilder text = new(Header.Replace("%%EndComments\n", "", StringComparison.Ordinal));
        text.Append("%%EndComments\n%ImageData: 40 20 8 3 0 40 2 \"beginimage\"\nbeginimage\n");
        for (int y = 0; y < 20; y++)
        {
            // A row holds each channel's 40 samples in turn: the block size is a row's samples.
            foreach ((string Left, string Right) channel in new[] { ("FF", "00"), ("00", "00"), ("00", "FF") })
            {
                for (int x = 0; x < 40; x++)
                {
                    text.Append(x < 20 ? channel.Left : channel.Right);
                }
            }

            text.Append('\n');
        }

        text.Append("%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>An EPSI bitmap preview: 8-bit, where 0 is white, black on the left and white on the right.</summary>
    private static byte[] Epsi(string body = Body)
    {
        StringBuilder text = new(Header);
        text.Append("%%BeginPreview: 40 20 8 20\n");
        for (int y = 0; y < 20; y++)
        {
            text.Append('%');
            for (int x = 0; x < 40; x++)
            {
                text.Append(x < 20 ? "FF" : "00");
            }

            text.Append('\n');
        }

        text.Append("%%EndPreview\n").Append(body);
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>A program that draws the left half green, then stops with an error.</summary>
    private const string Broken = "0 1 0 setrgbcolor 0 0 20 20 rectfill nosuchoperator\n%%EOF\n";

    private static readonly Rgba8 Green = new(0, 255, 0, 255);

    public static TheoryData<string> Kinds => ["tiff", "wmf", "photoshop", "epsi"];

    /// <summary>An EPS file with a preview of the kind given, and a body: the photoshop kind has its own, which stops with an error.</summary>
    private static byte[] Eps(string kind, string body = Body) => kind switch
    {
        "tiff" => WithBinaryHeader(Tiff(), null, body),
        "wmf" => WithBinaryHeader(null, Wmf(), body),
        "photoshop" => Photoshop(),
        "epsi" => Epsi(body),
        _ => Encoding.ASCII.GetBytes(Header + body),
    };

    private static Document WithPicture(byte[] eps, out Picture picture)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.MarginLeft = section.PageSetup.MarginRight = section.PageSetup.MarginTop = section.PageSetup.MarginBottom = 72;
        picture = section.Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(eps), 80, 40));
        return document;
    }

    /// <summary>Whether a column of the page has a pixel close to <paramref name="color"/>.</summary>
    private static bool ColumnHas(Raster<Rgba8> page, int x, Rgba8 color)
    {
        for (int y = 0; y < page.Height; y++)
        {
            Rgba8 pixel = page.Row(y)[x];
            if (Math.Abs(pixel.R - color.R) < 40 && Math.Abs(pixel.G - color.G) < 40 && Math.Abs(pixel.B - color.B) < 40)
            {
                return true;
            }
        }

        return false;
    }

    private static Raster<Rgba8> Drawn(Document document, List<LayoutWarning> warnings) =>
        document.Layout(new LayoutOptions { Fonts = FontSettings.Portable, OnWarning = warnings.Add }).Pages[0].Render(dpi: 72);

    [Theory]
    [MemberData(nameof(Kinds))]
    public void ThePreviewIsDrawnWhenThePostScriptFails(string kind)
    {
        Document document = WithPicture(Eps(kind, Broken), out Picture picture);
        Assert.Equal("application/postscript", picture.Image.ContentType);
        List<LayoutWarning> warnings = [];
        using Raster<Rgba8> page = Drawn(document, warnings);
        LayoutWarning warning = Assert.Single(warnings, w => w.Kind == LayoutWarningKind.EpsPictureFallback);
        Assert.Same(picture, warning.Node);
        Assert.Contains("preview: its PostScript stopped with an error", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(warnings, w => w.Kind == LayoutWarningKind.PictureNotDrawn);

        // The picture is 80 points wide from the left margin: its left and right quarters.
        (Rgba8 left, Rgba8 right) = kind == "epsi" ? (new Rgba8(0, 0, 0, 255), new Rgba8(255, 255, 255, 255)) : (Red, Blue);
        Assert.True(ColumnHas(page, 72 + 20, left), "left half");
        Assert.True(ColumnHas(page, 72 + 60, right) || kind == "epsi", "right half");
        Assert.False(ColumnHas(page, 72 + 20, Green), "nothing of the PostScript's drawing");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("tiff")]
    [InlineData("wmf")]
    [InlineData("epsi")]
    public void ThePostScriptIsDrawnFirst(string kind)
    {
        // The EPSI preview is black and white, so its colours show which of the two is drawn.
        Document document = WithPicture(Eps(kind), out _);
        List<LayoutWarning> warnings = [];
        using Raster<Rgba8> page = Drawn(document, warnings);
        Assert.Empty(warnings);
        Assert.True(ColumnHas(page, 72 + 20, Red), "left half");
        Assert.True(ColumnHas(page, 72 + 60, Blue), "right half");
    }

    [Theory]
    [InlineData("nosuchoperator\n", "its PostScript stopped with an error")]
    [InlineData("1 0 0 setrgbcolor 100 100 20 20 rectfill\n", "its PostScript drew nothing")] // outside the bounding box
    [InlineData("\n", "its PostScript drew nothing")]
    [InlineData("{} loop\n", "its PostScript passed a limit")]
    [InlineData("[ { 1000000 string } loop\n", "its PostScript passed a limit")]
    public void AnEpsNothingShowsIsAnEmptyBoxWithAWarning(string body, string reason)
    {
        Document document = WithPicture(Eps("none", body), out Picture picture);
        List<LayoutWarning> warnings = [];
        using Raster<Rgba8> page = Drawn(document, warnings);
        LayoutWarning warning = Assert.Single(warnings);
        Assert.Equal(LayoutWarningKind.PictureNotDrawn, warning.Kind);
        Assert.Same(picture, warning.Node);
        Assert.Contains(reason, warning.Message, StringComparison.Ordinal);
        Assert.False(ColumnHas(page, 72 + 20, Red));
    }

    [Fact]
    public void WithoutAPreviewABrokenEpsIsDrawnAsFarAsItCame()
    {
        Document document = WithPicture(Eps("none", Broken), out _);
        List<LayoutWarning> warnings = [];
        using Raster<Rgba8> page = Drawn(document, warnings);
        Assert.Equal(LayoutWarningKind.EpsPictureFallback, Assert.Single(warnings).Kind);
        Assert.Contains("only as far as its PostScript came", warnings[0].Message, StringComparison.Ordinal);
        Assert.True(ColumnHas(page, 72 + 20, Green));
    }

    [Fact]
    public void AFileNotMarkedAsEpsIsCutToItsBoundingBox()
    {
        // Many programs write an EPS file whose first line is a plain %!PS-Adobe.
        const string Text = "%!PS-Adobe-2.0\n%%BoundingBox: 100 100 140 120\n%%EndComments\n1 0 0 setrgbcolor 100 100 20 20 rectfill 0 0 1 setrgbcolor 120 100 20 20 rectfill 0 1 0 setrgbcolor 0 0 90 90 rectfill showpage\n";
        Document document = WithPicture(Encoding.ASCII.GetBytes(Text), out _);
        List<LayoutWarning> warnings = [];
        using Raster<Rgba8> page = Drawn(document, warnings);
        Assert.Empty(warnings);
        Assert.True(ColumnHas(page, 72 + 20, Red));
        Assert.True(ColumnHas(page, 72 + 60, Blue));
        Assert.Equal((40.0, 20.0), ImageSize.Intrinsic(Encoding.ASCII.GetBytes(Text)));
    }

    [Fact]
    public void ManyEpsPicturesThatPassALimitAreNotAllRun()
    {
        Document document = new();
        Section section = document.AddSection();
        for (int i = 0; i < 6; i++)
        {
            section.Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(Eps("tiff", $"{{{i} pop}} loop\n")), 80, 40));
        }

        // One that would draw, after the others.
        section.Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(Eps("epsi")), 80, 40));
        List<LayoutWarning> warnings = [];
        document.Layout(new LayoutOptions { Fonts = FontSettings.Portable, OnWarning = warnings.Add });
        Assert.Equal(7, warnings.Count(w => w.Kind == LayoutWarningKind.EpsPictureFallback));
        Assert.Equal(3, warnings.Count(w => w.Message.Contains("its PostScript passed a limit", StringComparison.Ordinal)));
        Assert.Equal(4, warnings.Count(w => w.Message.Contains("so its PostScript was not run", StringComparison.Ordinal)));

        // Another document still runs it.
        warnings.Clear();
        using Raster<Rgba8> page = Drawn(WithPicture([.. Eps("epsi")], out _), warnings);
        Assert.Empty(warnings);
    }

    [Fact]
    public void PicturesThatTogetherRunPastTheirAllowanceAreNotAllRun()
    {
        Document document = new();
        EpsPictures.Allow(document, 150_000);
        Section section = document.AddSection();
        for (int i = 0; i < 3; i++)
        {
            section.Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(Eps("tiff", $"{i} pop 100000 {{ }} repeat\n{Body}")), 80, 40));
        }

        List<LayoutWarning> warnings = [];
        document.Layout(new LayoutOptions { Fonts = FontSettings.Portable, OnWarning = warnings.Add });
        LayoutWarning warning = Assert.Single(warnings);
        Assert.Contains("so its PostScript was not run", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACancelledLayoutStopsThePostScriptAndIsNotRemembered()
    {
        byte[] eps = Eps("tiff", "{} loop\n");
        using CancellationTokenSource source = new();
        source.Cancel();
        Document document = WithPicture(eps, out Picture picture);
        Assert.ThrowsAny<OperationCanceledException>(() => EpsPictures.Get(picture.Image.Bytes, document, source.Token));
        Assert.True(EpsPictures.Get(picture.Image.Bytes, document, TestContext.Current.CancellationToken).PassedLimit);
    }

    [Theory]
    [InlineData("application/postscript")]
    [InlineData("image/x-eps")]
    [InlineData("application/eps")]
    public void EveryEpsTypeIsDrawn(string type)
    {
        Document document = WithPicture(Eps("tiff"), out Picture picture);
        picture.Image = new ImageData(picture.Image.Bytes, type);
        using Raster<Rgba8> page = document.Layout(new LayoutOptions { Fonts = FontSettings.Portable }).Pages[0].Render(dpi: 72);
        Assert.True(ColumnHas(page, 72 + 20, Red));
    }

    [Fact]
    public void FormatsKeepTheEpsAndPdfDrawsItsPreview()
    {
        byte[] eps = Eps("wmf");
        Document document = WithPicture(eps, out _);

        using MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        Docx.OpcPackage package = Docx.OpcPackage.Read(new MemoryStream(docx.ToArray()), new DocumentLimits());
        Docx.OpcPart part = Assert.Single(package.Parts, p => p.Name.EndsWith(".eps", StringComparison.Ordinal));
        Assert.Equal("application/postscript", part.ContentType);
        Assert.Equal(eps, part.Data);
        docx.Position = 0;
        Picture fromDocx = DocxFormat.Load(docx).Descendants<Picture>().Single();
        Assert.Equal("application/postscript", fromDocx.Image.ContentType);
        Assert.Equal(eps, fromDocx.Image.Bytes.ToArray());

        using MemoryStream odt = new();
        OdtFormat.Save(document, odt);
        odt.Position = 0;
        Assert.Equal(eps, OdtFormat.Load(odt).Descendants<Picture>().Single().Image.Bytes.ToArray());

        using MemoryStream pdf = new();
        document.SaveAsPdf(pdf, new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        using Egap.Pdf.PdfDocument opened = Egap.Pdf.PdfDocument.Open(pdf.ToArray());
        using Raster<Rgba8> page = opened.Pages[0].Render(new Egap.Pdf.PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        Assert.True(ColumnHas(page, 72 + 20, Red));
        Assert.True(ColumnHas(page, 72 + 60, Blue));
    }

    [Theory]
    [InlineData(Egap.Pdf.PdfAConformance.None)]
    [InlineData(Egap.Pdf.PdfAConformance.PdfA2b)]
    public void APdfHoldsTheEpsOnceAsVectors(Egap.Pdf.PdfAConformance conformance)
    {
        const string Text = "/Helvetica findfont 12 scalefont setfont 2 5 moveto (Vector) show\n";
        Document document = WithPicture(Eps("tiff", Text), out Picture picture);
        document.Sections[0].Body.AddParagraph("").Inlines.Add(new Picture(document, picture.Image, 80, 40));
        List<LayoutWarning> warnings = [];
        using MemoryStream pdf = new();
        document.SaveAsPdf(pdf, new PdfExportOptions { Conformance = conformance, Layout = new LayoutOptions { Fonts = FontSettings.Portable, OnWarning = warnings.Add } });
        Assert.Empty(warnings);
        using Egap.Pdf.PdfDocument opened = Egap.Pdf.PdfDocument.Open(pdf.ToArray());
        Assert.Equal(2, opened.Pages[0].ExtractText().Split("Vector").Length - 1);
        Assert.Empty(opened.Pages[0].GetImages());
        Egap.Pdf.PdfDictionary forms = opened.Pages[0].Resources!.Get<Egap.Pdf.PdfDictionary>("XObject")!;
        Assert.Single(forms.Keys);
    }

    [Fact]
    public void ATransparentEpsShowsWhatIsBehindIt()
    {
        // The right half is not painted: the page's colour shows through it.
        Document document = WithPicture(Eps("none", "1 0 0 setrgbcolor 0 0 20 20 rectfill\n"), out _);
        document.PageColor = DocumentColor.FromRgb(Green);
        using Raster<Rgba8> page = Drawn(document, []);
        Assert.True(ColumnHas(page, 72 + 20, Red));
        Assert.Equal(Green, page.Row(72 + 20)[72 + 60]);
    }

    [Fact]
    public void RtfWritesTheEpsAsAnEmfWithAPng()
    {
        // RTF has no EPS: its drawing is written as an EMF, with a PNG for readers without EMF.
        Document document = WithPicture(Eps("wmf"), out _);
        using MemoryStream rtf = new();
        IReadOnlyList<ConversionWarning> warnings = RtfFormat.Save(document, rtf);
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.PictureDropped);
        string text = Encoding.ASCII.GetString(rtf.ToArray());
        Assert.Contains(@"\emfblip", text, StringComparison.Ordinal);
        Assert.Contains(@"\pngblip", text, StringComparison.Ordinal);
        rtf.Position = 0;
        using Raster<Rgba8> page = Drawn(RtfFormat.Load(rtf), []);
        Assert.True(ColumnHas(page, 72 + 20, Red));
        Assert.True(ColumnHas(page, 72 + 60, Blue));
    }

    [Theory]
    [InlineData("/Helvetica findfont 12 scalefont setfont 0 1 2000 { pop 0 5 moveto (Figure) show } for", false)]
    [InlineData("0 1 5000 { pop 0 0 moveto 9 0 rlineto 0 9 9 9 5 5 rcurveto closepath } for fill", true)]
    public async Task ThousandsOfMarksInOnePlaceAreWrittenQuickly(string program, bool small)
    {
        // Found by fuzzing, as an RTF save without end: the EMF writer resolved overlaps pair by pair. It now writes vectors.
        byte[] eps = Eps("none", program + "\n");
        Document document = WithPicture(eps, out _);
        using MemoryStream rtf = new(), emf = new();
        Task write = Task.Run(() =>
        {
            RtfFormat.Save(document, rtf);

            // As a drawing with the picture in it is written.
            using Egami.Metafiles.EmfCanvas canvas = new(emf, 40, 20);
            PictureDrawers.For("application/postscript")!.Draw(eps, canvas, new Egami.Drawing.RectF(0, 0, 40, 20));
        });
        await write.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(emf.Length > 0);

        // One path of copies is a small EMF. 2,001 words, each its own glyph outlines, make an EMF of about 4 MB, at the limit
        // past which the picture goes in as a PNG.
        string text = Encoding.ASCII.GetString(rtf.ToArray());
        Assert.True(text.Contains(@"\emfblip", StringComparison.Ordinal) || (!small && text.Contains(@"\pngblip", StringComparison.Ordinal)));
    }

    [Fact]
    public void APictureWithoutASizeTakesTheBoundingBoxs()
    {
        Assert.Equal((40.0, 20.0), ImageSize.Intrinsic(Eps("tiff")));
        Assert.Equal((40.0, 20.0), ImageSize.Intrinsic(Eps("none")));
    }

    [Fact]
    public void EpsIsRecognisedByItsBytes()
    {
        Assert.Equal("application/postscript", ImageData.GuessContentType(Eps("tiff")));
        Assert.Equal("application/postscript", ImageData.GuessContentType(Eps("none")));
        Assert.Equal("application/postscript", ImageData.GuessContentType(Encoding.ASCII.GetBytes("  \n%!PS-Adobe-3.0 EPSF-3.0\n")));
        Assert.Equal("application/octet-stream", ImageData.GuessContentType("%PDF-1.7"u8));
    }
}
