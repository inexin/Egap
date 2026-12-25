using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>
/// Presentation.FromPdf keeps what a page shows: paint order inside form XObjects, clips, alpha and blend modes, fills over
/// full-page images, pictures in filled table cells, and reads each stored image once.
/// </summary>
public sealed class PdfToPresentationPaintTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;

    /// <summary>A red 4 by 4 pixel image (Im), a half-see-through state (Half) and a multiply state (Mul).</summary>
    private static void Resources(PdfDocument made, PdfDictionary resources, int side = 4)
    {
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(side),
            ["Height"] = new PdfInteger(side),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([.. Enumerable.Range(0, side * side).SelectMany(_ => new byte[] { 200, 0, 0 })]);
        resources["XObject"] = new PdfDictionary { ["Im"] = made.Objects.Add(image) };
        resources["ExtGState"] = new PdfDictionary
        {
            ["Half"] = new PdfDictionary { ["ca"] = new PdfReal(0.2) },
            ["Mul"] = new PdfDictionary { ["BM"] = PdfName.Get("Multiply") },
        };
    }

    /// <summary>A one-page 720 by 540 PDF of the content, or of a form XObject holding it, read back from its bytes.</summary>
    private static PdfDocument Page(string content, bool inForm = false, int side = 4)
    {
        using PdfDocument made = PdfDocument.Create();
        PdfPage page = made.Pages.AddBlank(new PdfRectangle(0, 0, 720, 540));
        PdfDictionary resources = [];
        Resources(made, resources, side);
        if (inForm)
        {
            PdfStream form = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(720), new PdfInteger(540) },
                ["Resources"] = resources,
            });
            form.SetDecodedBytes(Encoding.ASCII.GetBytes(content));
            resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Fm"] = made.Objects.Add(form) } };
            content = "/Fm Do";
        }

        page.Resources = resources;
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    private static Slide Convert(string content, bool inForm = false)
    {
        using PdfDocument pdf = Page(content, inForm);
        return Presentation.FromPdf(pdf).Slides[0];
    }

    private static List<XElement> Painted(Slide slide) =>
        [.. slide.ShapeTree.Elements().Where(e => e.Name == P + "sp" || e.Name == P + "pic" || e.Name == P + "grpSp" || e.Name == P + "graphicFrame")];

    private static string? Fill(XElement element) => (string?)element.Element(P + "spPr")?.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val");

    private static XElement? Background(Slide slide) => slide.ShapeTree.Parent!.Element(P + "bg")?.Element(P + "bgPr");

    private static string? BackgroundColor(Slide slide) => (string?)Background(slide)?.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val");

    [Fact]
    public void EarlierPageFillsAreNotDrawnOverTheSlideBackground()
    {
        Slide slide = Convert("1 g 0 0 720 540 re f 0 0 0.4 rg 0 0 720 540 re f");

        Assert.Equal("000066", BackgroundColor(slide));
        Assert.Empty(Painted(slide));
    }

    [Fact]
    public void AFormsDrawingsKeepTheirPaintOrder()
    {
        Slide slide = Convert("0.9 g 0 0 720 450 re f q 200 0 0 200 100 100 cm /Im Do Q", inForm: true);

        List<XElement> painted = Painted(slide);
        Assert.Equal(["sp", "pic"], painted.Select(e => e.Name.LocalName));
    }

    [Theory]
    [InlineData("/Half gs 0 g 0 0 720 540 re f", "sp")]
    [InlineData("1 g 0 0 720 540 re f", "sp")]
    public void AFillOverAFullPageImageIsKept(string overlay, string shape)
    {
        Slide slide = Convert("q 720 0 0 540 0 0 cm /Im Do Q q " + overlay + " Q");

        Assert.NotNull(Background(slide)?.Element(A + "blipFill"));
        Assert.Equal(shape, Assert.Single(Painted(slide)).Name.LocalName);
    }

    [Fact]
    public void ASeeThroughOrClippedFillIsNotTheSlideBackground()
    {
        Slide tint = Convert("/Half gs 0 g 0 0 720 540 re f");
        Slide clipped = Convert("q 0 0 100 50 re W n 0 g 0 0 720 540 re f Q");

        Assert.Null(Background(tint));
        Assert.Single(Painted(tint).Single().Descendants(A + "alpha"));
        Assert.Null(Background(clipped));
        Assert.Equal(12700 * 100, (long)Painted(clipped).Single().Descendants(A + "ext").First().Attribute("cx")!);
    }

    [Fact]
    public void ALoneImageIsCutByItsClipAndSeeThroughAsDrawn()
    {
        XElement cropped = Painted(Convert("q 100 300 100 100 re W n 300 0 0 300 50 200 cm /Im Do Q")).Single();
        XElement faint = Painted(Convert("q /Half gs 300 0 0 300 50 200 cm /Im Do Q")).Single();

        Assert.Equal(12700 * 100, (long)cropped.Descendants(A + "ext").Single().Attribute("cx")!);
        Assert.Equal(12700 * 100, (long)cropped.Descendants(A + "ext").Single().Attribute("cy")!);
        Assert.Single(cropped.Descendants(A + "srcRect"));
        Assert.Equal(20000, (long)faint.Descendants(A + "alphaModFix").Single().Attribute("amt")!);
    }

    [Fact]
    public void AShapeThePageHidesIsLeftOut()
    {
        Slide slide = Convert("q 0 0 50 50 re W n 1 0 0 rg 300 300 200 100 re f Q");

        Assert.Empty(Painted(slide));
    }

    [Theory]
    [InlineData("q 300 300 100 100 re W n 1 0 0 rg 0 0 0 RG 300 300 200 100 re B Q")]
    [InlineData("q /Mul gs 1 0 0 rg 300 300 100 60 re f Q")]
    public void AShapeThatCannotBeClippedOrBlendedIsAPicture(string content)
    {
        Assert.Equal("pic", Assert.Single(Painted(Convert(content))).Name.LocalName);
    }

    [Fact]
    public void ABlendedHairlineIsStillShown()
    {
        Assert.Equal("pic", Assert.Single(Painted(Convert("q /Mul gs 0 w 1 0 0 RG 100 100 m 300 100 l S Q"))).Name.LocalName);
    }

    [Fact]
    public void APictureInAFilledCellIsNotHiddenByTheTable()
    {
        StringBuilder content = new("0.8 g 100 400 200 30 re f 300 400 200 30 re f 0 g 1 w ");
        content.Append("100 370 m 500 370 l S 100 400 m 500 400 l S 100 430 m 500 430 l S ");
        content.Append("100 370 m 100 430 l S 300 370 m 300 430 l S 500 370 m 500 430 l S ");
        content.Append("q 20 0 0 20 260 405 cm /Im Do Q ");
        using PdfDocument made = TableOver(content.ToString());

        Slide slide = Presentation.FromPdf(made).Slides[0];

        XElement table = Assert.Single(slide.ShapeTree.Elements(P + "graphicFrame"));
        Assert.Single(slide.ShapeTree.Elements(P + "pic"));
        Assert.Contains(slide.ShapeTree.Elements(P + "sp"), s => Fill(s) == "CCCCCC");
        Assert.Single(table.Descendants(A + "tcPr"), p => p.Element(A + "solidFill") is not null);
    }

    [Fact]
    public void AnEmptyTableCellIsNoTallerThanItsRow()
    {
        using PdfDocument pdf = TableOver("0.8 g 100 400 400 15 re f 0 g 1 w 100 385 m 500 385 l S 100 400 m 500 400 l S 100 415 m 500 415 l S "
            + "100 385 m 100 415 l S 300 385 m 300 415 l S 500 385 m 500 415 l S ", rowHeight: 15, emptyLast: true);

        XElement table = Assert.Single(Presentation.FromPdf(pdf).Slides[0].ShapeTree.Elements(P + "graphicFrame"));

        XElement[] empty = [.. table.Descendants(A + "tc").Where(c => !c.Descendants(A + "t").Any())];
        Assert.NotEmpty(empty);
        Assert.All(empty, c => Assert.InRange((long?)c.Descendants(A + "endParaRPr").SingleOrDefault()?.Attribute("sz") ?? 1800, 100, 1250));
    }

    /// <summary>A two by two table of 30 point (or <paramref name="rowHeight"/>) rows with a text in each cell, drawn over the content.</summary>
    private static PdfDocument TableOver(string content, int rowHeight = 30, bool emptyLast = false)
    {
        StringBuilder text = new(content);
        int bottom = 400 - rowHeight, i = 0;
        foreach ((int x, int y, string word) in new[] { (110, 400, "One"), (310, 400, "Two"), (110, bottom, "Three"), (310, bottom, "Four") })
        {
            if (emptyLast && i++ == 3)
            {
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $" BT /F 10 Tf {x} {y + (rowHeight / 2) - 4} Td ({word}) Tj ET");
        }

        using PdfDocument made = PdfDocument.Create();
        PdfPage page = made.Pages.AddBlank(new PdfRectangle(0, 0, 720, 540));
        PdfDictionary resources = [];
        Resources(made, resources);
        resources["Font"] = new PdfDictionary
        {
            ["F"] = new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") },
        };
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(text.ToString())));
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    [Fact]
    public void AStoredImageIsReadOnceHoweverOftenItIsDrawn()
    {
        StringBuilder content = new();
        for (int i = 0; i < 24; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"q 20 0 0 20 {(i % 8 * 80) + 20} {(i / 8 * 100) + 20} cm /Im Do Q ");
        }

        using PdfDocument warm = Page(content.ToString(), side: 500);
        using PdfDocument once = Page("q 20 0 0 20 20 20 cm /Im Do Q", side: 500);
        using PdfDocument often = Page(content.ToString(), side: 500);
        Presentation.FromPdf(warm);
        long one = Allocated(once), many = Allocated(often);

        Assert.True(many < one + 8_000_000, $"{one:N0} bytes for one place, {many:N0} for 24");

        static long Allocated(PdfDocument pdf)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Presentation.FromPdf(pdf);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void AFilledPathOfVeryManyPartsIsAPicture()
    {
        StringBuilder content = new("0 g ");
        for (int i = 0; i < 21_000; i++)
        {
            int x = (i % 150 * 4) + 20, y = (i / 150 * 3) + 20;
            content.Append(CultureInfo.InvariantCulture, $"{x} {y} m {x + 2} {y} l {x} {y + 2} l h ");
        }

        content.Append('f');
        List<ConversionWarning> warnings = [];
        using PdfDocument pdf = Page(content.ToString());

        Slide slide = Presentation.FromPdf(pdf, new PdfToPresentationOptions { OnWarning = warnings.Add }).Slides[0];

        Assert.Empty(slide.ShapeTree.Descendants(A + "custGeom"));
        Assert.Single(slide.ShapeTree.Descendants(P + "pic"));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
    }

    [Fact]
    public void APathWithAHoleDrawnTheSameWayRoundIsStillFound()
    {
        // Two squares turning the same way, one inside the other: nonzero fills the inner one, PowerPoint would not.
        Slide slide = Convert("0 g 50 50 m 60 50 l 60 60 l h 100 100 m 300 100 l 300 300 l 100 300 l h 150 150 m 250 150 l 250 250 l 150 250 l h f");

        Assert.Empty(slide.ShapeTree.Descendants(A + "custGeom"));
        Assert.Single(slide.ShapeTree.Descendants(P + "pic"));
    }
}
