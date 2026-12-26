using System.Text;

namespace Egap.Pdf.Tests.Annotations;

/// <summary>What changing, flattening and importing annotations keeps.</summary>
public sealed class AnnotationRedrawTests
{
    private static readonly PdfRectangle Line = new(100, 700, 200, 712);

    private static (PdfDocument Pdf, PdfPage Page) NewPage()
    {
        PdfDocument pdf = PdfDocument.Create();
        return (pdf, pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 800)));
    }

    private static string Drawn(PdfAnnotation annotation)
    {
        return Encoding.Latin1.GetString(Assert.IsType<PdfStream>(annotation.GetAppearance()).GetDecodedBytes());
    }

    [Theory]
    [InlineData("highlight", false)]
    [InlineData("highlight", true)]
    [InlineData("underline", false)]
    [InlineData("underline", true)]
    [InlineData("strikeout", false)]
    [InlineData("squiggly", false)]
    public void QuadrilateralsGivenRoundTheirOutlineDrawTheSame(string kind, bool clockwise)
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            IReadOnlyList<PdfPoint> quad = PdfTextMarkupAnnotation.Quad(Line);
            PdfTextMarkupAnnotation markup = page.Annotations.Add<PdfTextMarkupAnnotation>(kind switch
            {
                "highlight" => new PdfHighlightAnnotation(quad),
                "underline" => new PdfUnderlineAnnotation(quad),
                "strikeout" => new PdfStrikeOutAnnotation(quad),
                _ => new PdfSquigglyAnnotation(quad),
            });
            string expected = Drawn(markup);

            // quad is upper left, upper right, lower left, lower right.
            markup.QuadPoints = clockwise ? [quad[0], quad[1], quad[3], quad[2]] : [quad[2], quad[3], quad[1], quad[0]];

            Assert.Equal(expected, Drawn(markup));
        }
    }

    [Fact]
    public void SettingQuadrilateralsMovesTheRectangle()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfHighlightAnnotation highlight = page.Annotations.Add(new PdfHighlightAnnotation(PdfTextMarkupAnnotation.Quad(Line)));
            PdfRectangle moved = new(100, 500, 200, 512);

            highlight.QuadPoints = PdfTextMarkupAnnotation.Quad(moved);

            Assert.Equal(moved, highlight.Rectangle);
            Assert.Equal(moved, PdfRectangle.FromArray(highlight.GetAppearance()!.Dictionary.Get<PdfArray>("BBox")));
        }
    }

    [Fact]
    public void ACalloutKeepsItsLineAndTheBoxOfItsText()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfFreeTextAnnotation callout = page.Annotations.Add(new PdfFreeTextAnnotation(new PdfRectangle(100, 100, 260, 160), "Note")
            {
                Color = new PdfRgbColor(1, 1, 0),
            });
            callout.Dictionary["RD"] = new PdfArray(new PdfObject[] { new PdfInteger(60), new PdfInteger(0), new PdfInteger(0), new PdfInteger(20) });
            callout.Intent = "FreeTextCallout";
            callout.CalloutLine = [new PdfPoint(110, 110), new PdfPoint(140, 140), new PdfPoint(160, 140)];
            callout.CalloutEnding = PdfLineEnding.OpenArrow;
            callout.Contents = "new";

            string drawn = Drawn(callout);
            Assert.Contains("160 120 100 40 re", drawn, StringComparison.Ordinal);
            Assert.Contains("110 110 m\n140 140 l\n160 140 l\nS", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("100 100 160 60 re", drawn, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ACalloutLineOutsideTheRectangleGrowsItAroundTheBox()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfFreeTextAnnotation callout = page.Annotations.Add(new PdfFreeTextAnnotation(new PdfRectangle(100, 100, 200, 150), "Note"));

            callout.CalloutLine = [new PdfPoint(20, 20), new PdfPoint(100, 125)];

            PdfRectangle grown = callout.Rectangle;
            PdfArray rd = callout.Dictionary.Get<PdfArray>("RD")!;
            Assert.True(grown.Left < 20 && grown.Bottom < 20);
            Assert.Equal(100, grown.Left + rd.GetNumber(0)!.Value, 6);
            Assert.Equal(150, grown.Top - rd.GetNumber(1)!.Value, 6);
            Assert.Equal(200, grown.Right - rd.GetNumber(2)!.Value, 6);
            Assert.Equal(100, grown.Bottom + rd.GetNumber(3)!.Value, 6);
            Assert.Contains("20 20 m", Drawn(callout), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FlatteningKeepsTheAnnotationInItsLayer()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfReference layer = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("OCG"), ["Name"] = PdfString.FromText("L") });
            pdf.Catalog["OCProperties"] = new PdfDictionary
            {
                ["OCGs"] = new PdfArray(new PdfObject[] { layer }),
                ["D"] = new PdfDictionary { ["OFF"] = new PdfArray(new PdfObject[] { layer }) },
            };
            PdfSquareAnnotation square = page.Annotations.Add(new PdfSquareAnnotation(new PdfRectangle(0, 0, 600, 800)) { InteriorColor = PdfRgbColor.Black });
            square.Dictionary["OC"] = layer;

            Assert.Equal(1, page.Annotations.Flatten());

            Assert.Empty(page.Annotations);
            Assert.Contains(page.GetContent(), o => o.Operator == "BDC" && o.GetName(0)?.Value == "OC");
            using Egami.Raster<Egami.Pixels.Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken);
            Assert.Equal(255, raster.GetPixel(raster.Width / 2, raster.Height / 2).R);
        }
    }

    [Fact]
    public void FlatteningSkipsAnAppearanceItCannotPlace()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfSquareAnnotation square = page.Annotations.Add(new PdfSquareAnnotation(new PdfRectangle(0, 0, 100, 10)) { Color = PdfRgbColor.Black });
            square.GetAppearance()!.Dictionary["BBox"] = new PdfArray(new PdfObject[] { new PdfInteger(0), new PdfInteger(0), new PdfReal(1e-320), new PdfInteger(10) });

            Assert.Equal(0, page.Annotations.Flatten());

            Assert.Empty(page.Annotations);
        }
    }

    [Fact]
    public void MovingAStampWithItsOwnPictureKeepsThePicture()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfStampAnnotation stamp = page.Annotations.Add(new PdfStampAnnotation(new PdfRectangle(10, 10, 110, 60), "Draft"));
            PdfStream picture = new(new PdfDictionary
            {
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfRectangle(0, 0, 100, 50).ToArray(),
                ["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary() },
            });
            picture.SetDecodedBytes("0 0 100 50 re f"u8.ToArray());
            PdfReference own = pdf.Objects.Add(picture);
            stamp.Dictionary["AP"] = new PdfDictionary { ["N"] = own };

            stamp.Rectangle = new PdfRectangle(200, 200, 300, 250);
            stamp.Opacity = 0.5;
            stamp.Color = PdfRgbColor.Black;

            Assert.Same(own.Resolve(), stamp.GetAppearance());

            // The icon is what Egap draws, so setting it replaces the picture.
            stamp.Icon = "Approved";
            Assert.Contains("Tj", Drawn(stamp), StringComparison.Ordinal);

            // And a stamp Egap drew is drawn again when it is moved.
            stamp.Rectangle = new PdfRectangle(0, 0, 50, 20);
            Assert.Equal(new PdfRectangle(0, 0, 50, 20), PdfRectangle.FromArray(stamp.GetAppearance()!.Dictionary.Get<PdfArray>("BBox")));
        }
    }

    [Fact]
    public void ChangingTheContentsRemovesTheOldRichText()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfTextAnnotation note = page.Annotations.Add(new PdfTextAnnotation(new PdfRectangle(10, 10, 30, 30), "old"));
            note.Dictionary["RC"] = PdfString.FromText("<p>old</p>");

            note.Contents = "old";
            Assert.NotNull(note.RichContents);

            note.Contents = "new";
            Assert.Null(note.RichContents);
        }
    }

    [Fact]
    public void ImportingCommentsWithPopupsDoesNotListThePageForEachOne()
    {
        const int Comments = 2_000;
        PdfFormData data = new();
        for (int i = 0; i < Comments; i++)
        {
            PdfFormData one = PdfFormData.Read(Encoding.UTF8.GetBytes(
                """<xfdf xmlns="http://ns.adobe.com/xfdf/"><annots><text page="0" rect="0,0,9,9"><popup rect="0,0,50,50"/></text></annots></xfdf>"""));
            data.Comments.Add(one.Comments[0]);
        }

        (PdfDocument pdf, _) = NewPage();
        using (pdf)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();

            PdfCommentImportResult result = pdf.ImportComments(data);

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(Comments, result.Added.Count);
            Assert.Equal(2 * Comments, pdf.Pages[0].Annotations.Count);
            Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes allocated");
        }
    }
}
