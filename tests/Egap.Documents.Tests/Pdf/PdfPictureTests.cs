using Egami.Drawing;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Documents.Reports;
using Egap.Pdf;

using Path = System.IO.Path;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Pages of PDF files placed in documents as pictures, and how a PDF export writes them.</summary>
public sealed class PdfPictureTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>A page that says Hello at (72, 700) in Helvetica, which the file does not embed.</summary>
    private static byte[] Hello(Action<PdfDocument, PdfPage>? change = null, string content = "BT /F1 24 Tf 72 700 Td (Hello) Tj ET")
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") });
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 800));
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
        change?.Invoke(pdf, page);
        using MemoryStream stream = new();
        pdf.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A PDF Egap writes from a document of <paramref name="count"/> pages, its font embedded.</summary>
    private static byte[] Pages(int count, bool tagged = false)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 1; i <= count; i++)
        {
            Paragraph paragraph = body.AddParagraph($"Source page {i} with some text to set.");
            if (i < count)
            {
                paragraph.AddBreak(BreakKind.Page);
            }
        }

        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated, Tagged = tagged });
        return stream.ToArray();
    }

    private static byte[] Save(Document document, PdfExportOptions? options = null)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, (options ?? new PdfExportOptions()) with { Layout = (options?.Layout ?? Isolated) });
        return stream.ToArray();
    }

    private static Document WithMargins(out Paragraph paragraph)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.MarginTop = 72;
        section.PageSetup.MarginLeft = 72;
        paragraph = section.Body.AddParagraph();
        paragraph.Format.SpaceBefore = 0;
        paragraph.Format.LineSpacingRule = LineSpacingRule.Multiple;
        paragraph.Format.LineSpacing = 1;
        return document;
    }

    [Theory]
    [InlineData(null, "image/jpeg")]
    [InlineData(1, "image/jpeg")]
    [InlineData(0, "image/png")]
    public void AStoredJpegWhoseColorTransformIsOffIsDecoded(int? transform, string type)
    {
        using Egami.Raster<Egami.Pixels.Rgb8> raster = Egami.Raster.Create<Egami.Pixels.Rgb8>(8, 8, new Egami.Pixels.Rgb8(200, 40, 40));
        using MemoryStream jpeg = new();
        raster.Save(jpeg, Egami.Formats.Jpeg.JpegFormat.Info);
        byte[] bytes = Hello(
            (pdf, page) =>
            {
                PdfStream image = new();
                image.SetDecodedBytes(jpeg.ToArray(), compress: false);
                image.Dictionary["Type"] = PdfName.Get("XObject");
                image.Dictionary["Subtype"] = PdfName.Get("Image");
                image.Dictionary["Width"] = new PdfInteger(8);
                image.Dictionary["Height"] = new PdfInteger(8);
                image.Dictionary["ColorSpace"] = PdfName.Get("DeviceRGB");
                image.Dictionary["BitsPerComponent"] = new PdfInteger(8);
                image.Dictionary["Filter"] = PdfName.Get("DCTDecode");
                if (transform is int value)
                {
                    image.Dictionary["DecodeParms"] = new PdfDictionary { ["ColorTransform"] = new PdfInteger(value) };
                }

                page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };
            },
            "q 100 0 0 100 100 100 cm /Im Do Q");
        using PdfDocument made = PdfDocument.Open(new MemoryStream(bytes));
        PdfImage stored = made.Pages[0].GetImages()[0].Image;

        Assert.Equal(type, Egap.Documents.Pdf.ScenePictures.Stored(stored)?.ContentType);
    }

    /// <summary>Every XObject a page draws, forms' own included, with its subtype.</summary>
    private static List<PdfStream> XObjects(PdfDictionary? resources, HashSet<PdfStream>? seen = null)
    {
        seen ??= [];
        List<PdfStream> found = [];
        if (resources?.Get<PdfDictionary>("XObject") is { } xobjects)
        {
            foreach ((PdfName _, PdfObject value) in xobjects.Entries)
            {
                if (value.Resolve() is PdfStream stream && seen.Add(stream))
                {
                    found.Add(stream);
                    found.AddRange(XObjects(stream.Dictionary.Get<PdfDictionary>("Resources"), seen));
                }
            }
        }

        return found;
    }

    private static bool IsImage(PdfStream stream) => stream.Dictionary.GetName("Subtype")?.Value == "Image";

    private static bool IsForm(PdfStream stream) => stream.Dictionary.GetName("Subtype")?.Value == "Form";

    [Fact]
    public void FromPdfNamesThePageAndBox()
    {
        byte[] pdf = Hello();
        Assert.Equal("application/pdf; page=1", ImageData.FromPdf(pdf).ContentType);
        Assert.Equal("application/pdf; page=3", ImageData.FromPdf(pdf, 3).ContentType);
        Assert.Equal("application/pdf; box=trim; page=2", ImageData.FromPdf(pdf, 2, PdfPageBox.TrimBox).ContentType);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageData.FromPdf(pdf, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageData.FromPdf(pdf, 1, (PdfPageBox)42));

        // The box goes first, so a reader that looks for page= alone still finds the page.
        Assert.Equal(1, PictureDrawers.PdfPage("application/pdf; box=trim; page=2"));
        Assert.Equal(PdfPageBox.TrimBox, PictureDrawers.PdfBox("application/pdf; box=trim; page=2"));
        Assert.Equal(PdfPageBox.CropBox, PictureDrawers.PdfBox("application/pdf"));
    }

    [Fact]
    public void PicturesReadTheirPageBack()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Picture page = paragraph.AddPicture(ImageData.FromPdf(Hello(), 1, PdfPageBox.MediaBox), 60, 80);
        Picture plain = paragraph.AddPicture(new ImageData(Hello(), "application/pdf"), 60, 80);
        Picture png = paragraph.AddPicture(new ImageData(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png"), 60, 80);

        Assert.True(page.IsPdfPage);
        Assert.Equal(1, page.PdfPageNumber);
        Assert.True(plain.IsPdfPage);
        Assert.Equal(1, plain.PdfPageNumber);
        Assert.False(png.IsPdfPage);
        Assert.Null(png.PdfPageNumber);
    }

    [Theory]
    [InlineData(0, 1.0, PdfPageBox.CropBox, 600, 800)]
    [InlineData(90, 1.0, PdfPageBox.CropBox, 800, 600)]
    [InlineData(270, 1.0, PdfPageBox.TrimBox, 700, 500)]
    [InlineData(0, 2.0, PdfPageBox.CropBox, 1200, 1600)]
    [InlineData(0, 1.0, PdfPageBox.TrimBox, 500, 700)]
    [InlineData(0, 1.0, PdfPageBox.BleedBox, 540, 740)]
    [InlineData(0, 1.0, PdfPageBox.ArtBox, 600, 800)]
    public void APageIsPlacedAtItsOwnSize(int rotate, double unit, PdfPageBox box, double width, double height)
    {
        byte[] pdf = Hello((_, page) =>
        {
            page.TrimBox = new PdfRectangle(50, 50, 550, 750);
            page.BleedBox = new PdfRectangle(30, 30, 570, 770);
            page.Dictionary["Rotate"] = new PdfInteger(rotate);
            page.Dictionary["UserUnit"] = new PdfReal(unit);
        });
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();

        Picture natural = paragraph.AddPdfPage(pdf, box: box);
        Assert.Equal((width, height), (natural.Width, natural.Height));

        Picture wide = paragraph.AddPdfPage(pdf, width: 100, box: box);
        Assert.Equal(100, wide.Width);
        Assert.Equal(100 * height / width, wide.Height, 6);

        Picture tall = paragraph.AddPdfPage(pdf, height: 100, box: box);
        Assert.Equal(100 * width / height, tall.Width, 6);

        Picture both = paragraph.AddPdfPage(pdf, 1, 30, 40, box);
        Assert.Equal((30.0, 40.0), (both.Width, both.Height));

        Assert.Equal((width, height), ImageSize.Intrinsic(ImageData.FromPdf(pdf, 1, box)));
    }

    [Fact]
    public void HelpersCheckThePage()
    {
        byte[] pdf = Hello();
        DocumentBuilder builder = new(new Document());
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.InsertPdfPage(pdf, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.InsertPdfPage(pdf, 0));
        Assert.Throws<InvalidDataException>(() => builder.InsertPdfPage("%PDF-1.7 not really"u8.ToArray()));
        Picture picture = builder.InsertPdfPage(pdf, width: 300);
        Assert.Equal((300.0, 400.0), (picture.Width, picture.Height));
    }

    [Fact]
    public void InsertingFromAPathReadsTheFileOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egap-pdf-picture-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Pages(2));
        try
        {
            DocumentBuilder builder = new(new Document());
            Picture first = builder.InsertPdfPage(path, 1, width: 200);
            Picture second = builder.InsertPdfPage(path, 2, width: 200);
            Assert.Equal(2, second.PdfPageNumber);
            Assert.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(first.Image.Bytes, out ArraySegment<byte> a));
            Assert.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(second.Image.Bytes, out ArraySegment<byte> b));
            Assert.Same(a.Array, b.Array);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReportsPlaceAPageAtItsSize()
    {
        byte[] pdf = Hello();
        Picture? held = null, given = null, image = null;
        Report.Create(r => r.Page(p =>
        {
            p.Size(PdfPageSize.A4).Margins(Length.Mm(15));
            p.Content().Column(col =>
            {
                held = col.Item().PdfPage(pdf);
                given = col.Item().PdfPage(pdf, 1, width: 150);
                image = col.Item().Image(ImageData.FromPdf(pdf));
            });
        }));

        // A4 less 15 mm a side leaves about 510 points: the page is held to it, in proportion.
        double inner = 595.28 - (2 * 15 * 72 / 25.4);
        Assert.Equal(inner, held!.Width, 0);
        Assert.Equal(inner * 800 / 600, held.Height, 0);
        Assert.Equal((150.0, 200.0), (given!.Width, given.Height));
        Assert.Equal(held.Width, image!.Width, 6);
        Assert.Equal(held.Height, image.Height, 6);
    }

    [Fact]
    public void ThePageGoesInAsVectorsWithItsText()
    {
        Document document = WithMargins(out Paragraph paragraph);
        paragraph.AddPdfPage(Hello(), width: 300);

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        List<PdfStream> drawn = XObjects(pdf.Pages[0].Resources as PdfDictionary);
        Assert.DoesNotContain(drawn, IsImage);
        Assert.Contains(drawn, IsForm);

        // Placed at half size from the margins' corner: (72, 700) on the source page is 36 and 50 points in.
        PdfTextWord hello = pdf.Pages[0].GetText().Lines.SelectMany(l => l.Words).Single(w => w.Text == "Hello");
        double top = pdf.Pages[0].MediaBox.Top;
        Assert.Equal(72 + 36, hello.Box.Left, 1);
        Assert.InRange(hello.Box.Bottom, top - 72 - 50 - 4, top - 72 - 50 + 1);
    }

    [Fact]
    public void TheBoxBecomesTheFormsBounds()
    {
        byte[] source = Hello((_, page) => page.TrimBox = new PdfRectangle(50, 50, 550, 750));
        Document document = new();
        document.AddSection().Body.AddParagraph().AddPdfPage(source, width: 250, box: PdfPageBox.TrimBox);

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        PdfStream form = Assert.Single(XObjects(pdf.Pages[0].Resources as PdfDictionary), IsForm);
        Assert.Equal([50.0, 50.0, 550.0, 750.0], form.Dictionary.Get<PdfArray>("BBox")!.Select((_, i) => form.Dictionary.Get<PdfArray>("BBox")!.GetNumber(i)!.Value));
    }

    [Fact]
    public void PagesOfOneFileShareTheirFonts()
    {
        byte[] source = Pages(20);
        Document empty = new();
        empty.AddSection().Body.AddParagraph();
        int baseline = Save(empty).Length;

        Document every = new();
        Paragraph paragraph = every.AddSection().Body.AddParagraph();
        for (int i = 1; i <= 20; i++)
        {
            paragraph.AddPdfPage(source, i, width: 20);
        }

        Document same = new();
        Paragraph again = same.AddSection().Body.AddParagraph();
        for (int i = 0; i < 20; i++)
        {
            again.AddPdfPage(source, 1, width: 20);
        }

        // Twenty pages of one file add about the file, not twenty copies of its font.
        int everyGrowth = Save(every).Length - baseline, sameGrowth = Save(same).Length - baseline;
        Assert.InRange(everyGrowth, 1, source.Length * 3 / 2);
        Assert.InRange(sameGrowth, 1, source.Length);

        using PdfDocument pdf = PdfDocument.Open(Save(same));
        Assert.Single(XObjects(pdf.Pages[0].Resources as PdfDictionary), IsForm);
    }

    [Fact]
    public void PdfAConvertsAPageItCanFix()
    {
        // Helvetica is not embedded, which PDF/A does not allow: the copy placed has it embedded.
        Document document = WithMargins(out Paragraph paragraph);
        paragraph.AddPdfPage(Hello(), width: 300);
        List<LayoutWarning> warnings = [];

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions
        {
            Conformance = PdfAConformance.PdfA2b,
            Layout = new LayoutOptions { Fonts = Isolated.Fonts, OnWarning = warnings.Add },
        }));

        Assert.DoesNotContain(warnings, w => w.Kind == LayoutWarningKind.PdfPictureRasterized);
        Assert.DoesNotContain(XObjects(pdf.Pages[0].Resources as PdfDictionary), IsImage);
        Assert.Contains("Hello", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA2b);
        Assert.True(report.Succeeded, string.Join("\n", report.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void PdfA1DrawsATransparentPageAsAnImage()
    {
        byte[] source = Hello(
            (pdf, page) => ((PdfDictionary)page.Resources!)["ExtGState"] = new PdfDictionary { ["G1"] = new PdfDictionary { ["ca"] = new PdfReal(0.5) } },
            "/G1 gs 0 0 1 rg 100 100 200 200 re f BT /F1 24 Tf 72 700 Td (Hello) Tj ET");
        Document document = WithMargins(out Paragraph paragraph);
        Picture first = paragraph.AddPdfPage(source, width: 150);
        paragraph.AddPdfPage(source, width: 150);
        List<LayoutWarning> warnings = [];

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions
        {
            Conformance = PdfAConformance.PdfA1b,
            Layout = new LayoutOptions { Fonts = Isolated.Fonts, OnWarning = warnings.Add },
        }));

        LayoutWarning warning = Assert.Single(warnings, w => w.Kind == LayoutWarningKind.PdfPictureRasterized);
        Assert.Same(first, warning.Node);
        Assert.Equal(0, warning.PageIndex);
        List<PdfStream> drawn = XObjects(pdf.Pages[0].Resources as PdfDictionary);
        PdfStream image = Assert.Single(drawn, IsImage);
        Assert.DoesNotContain(drawn, IsForm);

        // 150 points at 300 dots per inch.
        Assert.Equal(625, image.Dictionary.GetInt("Width"));
        Assert.Null(image.Dictionary["SMask"]);
        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA1b);
        Assert.True(report.Succeeded, string.Join("\n", report.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void ATaggedPageIsOneFigure()
    {
        Document document = new();
        document.Properties.Title = "Placed page";
        Picture picture = document.AddSection().Body.AddParagraph().AddPdfPage(Pages(1, tagged: true), width: 300);
        picture.Description = "The source page";

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions { UniversalAccessibility = true, Language = "en" }));

        PdfStructureElement[] all = [.. pdf.Structure.Root!.DescendantsAndSelf()];
        PdfStructureElement figure = Assert.Single(all, e => e.Type == PdfStructureType.Figure);
        Assert.Equal("The source page", figure.AlternateText);

        // The source's own marked content stays, with neither MCIDs into its own structure tree nor artifacts inside the Figure.
        PdfStream form = Assert.Single(XObjects(pdf.Pages[0].Resources as PdfDictionary), IsForm);
        PdfContent content = PdfContent.Read(form);
        Assert.Contains(content, o => o.Operator is "BDC" or "BMC");
        Assert.DoesNotContain(content, o => o.Operator == "BDC" && o.Operands[1] is PdfDictionary d && d["MCID"] is not null);
        Assert.DoesNotContain(content, o => o.GetName(0)?.Value == "Artifact");
        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void RasterModeHoldsNothingFromTheFile()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph().AddPdfPage(Hello(), width: 144);

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions { PdfPictures = PdfPictureMode.Raster, PdfPictureDpi = 100 }));

        List<PdfStream> drawn = XObjects(pdf.Pages[0].Resources as PdfDictionary);
        PdfStream image = Assert.Single(drawn, IsImage);
        Assert.DoesNotContain(drawn, IsForm);
        Assert.Equal(200, image.Dictionary.GetInt("Width"));
        Assert.DoesNotContain("Hello", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfExportOptions { PdfPictureDpi = 0 });
    }

    [Fact]
    public void OtherFormatsGetTheBoxAsAPng()
    {
        byte[] source = Hello((_, page) => page.TrimBox = new PdfRectangle(0, 0, 300, 800));
        ImageData png = PictureDrawers.Portable(ImageData.FromPdf(source, 1, PdfPageBox.TrimBox));
        Assert.Equal("image/png", png.ContentType);
        Egami.Formats.RasterInfo info = Egami.Raster.Probe(png.Bytes, Imaging.Context);

        // 300 by 800 points at 150 dots per inch.
        Assert.Equal((625, 1667), (info.Width, info.Height));
    }
}
