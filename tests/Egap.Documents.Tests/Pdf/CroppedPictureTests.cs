using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>
/// A picture's crop (<c>a:srcRect</c> in DOCX) drawn on export and in rendering: the shown part fills the box, clipped, with
/// the whole image embedded as stored.
/// </summary>
public sealed class CroppedPictureTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    [Fact]
    public void ACroppedDocxPictureShowsOnlyItsPartInThePdf()
    {
        // Red left half, blue right half; the crop keeps the right half, shown 200 by 100 points.
        Document document = FromDocx(Halves("image/png"), (0.5, 0, 0, 0));
        Assert.Equal((0.5, 0, 0, 0), document.Descendants<Picture>().Single().Crop);
        using MemoryStream saved = new();
        document.SaveAsPdf(saved, new PdfExportOptions { Layout = Isolated });

        using PdfDocument pdf = PdfDocument.Open(saved.ToArray());
        PdfPlacedImage placed = Assert.Single(pdf.Pages[0].GetImages());
        Assert.Equal(400, placed.Image.Width);        // the whole image, as stored
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        (int red, int blue, RectF bounds) = Count(page);
        Assert.Equal(0, red);
        Assert.InRange(bounds.Width, 199, 201);
        Assert.InRange(bounds.Height, 99, 101);
        Assert.InRange(blue, 199 * 99, 201 * 101);
        LayoutRect box = document.Layout(Isolated).FindBoxes(document.Descendants<Picture>().Single()).Single().Box.Bounds;
        Assert.InRange(bounds.X, box.X - 1, box.X + 1);
        Assert.InRange(bounds.Y, box.Y - 1, box.Y + 1);
    }

    [Fact]
    public void ACropOnEverySideKeepsTheMiddle()
    {
        // Green in the middle half each way, red around it; a quarter cut off each side leaves only green.
        using Raster<Rgb8> framed = Raster.Create<Rgb8>(400, 400);
        for (int y = 0; y < 400; y++)
        {
            Span<Rgb8> row = framed.Row(y);
            for (int x = 0; x < 400; x++)
            {
                row[x] = x is >= 100 and < 300 && y is >= 100 and < 300 ? new Rgb8(0, 200, 0) : new Rgb8(255, 0, 0);
            }
        }

        Document document = FromDocx(new ImageData(Encode(framed), "image/png"), (0.25, 0.25, 0.25, 0.25), 150, 150);
        using Raster<Rgba8> page = Render(document);

        int red = 0, green = 0;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
            {
                Rgba8 p = page.GetPixel(x, y);
                red += p.R > 200 && p.G < 60 ? 1 : 0;
                green += p.G > 150 && p.R < 60 ? 1 : 0;
            }
        }

        Assert.Equal(0, red);
        Assert.InRange(green, 148 * 148, 151 * 151);
    }

    [Fact]
    public void ANegativeCropAddsSpace()
    {
        // Half the width added on the left: the image fills the right two thirds of the box.
        Document document = FromDocx(Halves("image/png"), (-0.5, 0, 0, 0), 300, 100);
        LayoutRect box = document.Layout(Isolated).FindBoxes(document.Descendants<Picture>().Single()).Single().Box.Bounds;
        using Raster<Rgba8> page = Render(document);

        (_, _, RectF bounds) = Count(page);
        RectF red = Bounds(page, p => p.R > 200 && p.G < 60 && p.B < 60);
        Assert.InRange(bounds.X, box.X + 99, box.X + 101);
        Assert.InRange(bounds.Width, 199, 201);
        Assert.InRange(red.Width, 99, 101);
    }

    [Fact]
    public void ACroppedSvgPictureShowsOnlyItsPart()
    {
        // The right half of the 2:1 drawing is square: shown 100 by 100 points. (SVG keeps its shape, so the box does too.)
        Document document = FromDocx(Halves("image/svg+xml"), (0.5, 0, 0, 0), 100, 100);
        using MemoryStream saved = new();
        document.SaveAsPdf(saved, new PdfExportOptions { Layout = Isolated });
        using PdfDocument pdf = PdfDocument.Open(saved.ToArray());
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);

        (int red, int blue, _) = Count(page);
        Assert.Equal(0, red);
        Assert.InRange(blue, 99 * 99, 101 * 101);
    }

    [Fact]
    public void RenderingAPageCropsAsTheExportDoes()
    {
        Document document = FromDocx(Halves("image/png"), (0.5, 0, 0, 0));
        using Raster<Rgba8> page = Render(document);

        (int red, int blue, _) = Count(page);
        Assert.Equal(0, red);
        Assert.InRange(blue, 199 * 99, 201 * 101);
    }

    [Fact]
    public void AnUncroppedPictureIsDrawnAsBefore()
    {
        Document document = FromDocx(Halves("image/png"), default);
        using Raster<Rgba8> page = Render(document);

        (int red, int blue, _) = Count(page);
        Assert.InRange(red, 99 * 99, 101 * 101);
        Assert.InRange(blue, 99 * 99, 101 * 101);
    }

    /// <summary>A one-picture document written to DOCX with the crop as <c>a:srcRect</c>, and read back.</summary>
    private static Document FromDocx(ImageData image, (double, double, double, double) crop, double width = 200, double height = 100)
    {
        Document document = new();
        Picture picture = document.AddSection().Body.AddParagraph().AddPicture(image, width, height);
        picture.Crop = crop;
        using MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        return DocxFormat.Load(docx);
    }

    private static Raster<Rgba8> Render(Document document) => document.Layout(Isolated).Pages[0].Render(72);

    /// <summary>A 400 by 200 picture, red on the left half and blue on the right, as PNG or SVG.</summary>
    private static ImageData Halves(string type)
    {
        if (type == "image/svg+xml")
        {
            return new ImageData(Encoding.UTF8.GetBytes(
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"400\" height=\"200\"><rect width=\"200\" height=\"200\" fill=\"#ff0000\"/><rect x=\"200\" width=\"200\" height=\"200\" fill=\"#0000ff\"/></svg>"), type);
        }

        using Raster<Rgb8> halves = Raster.Create<Rgb8>(400, 200);
        for (int y = 0; y < 200; y++)
        {
            Span<Rgb8> row = halves.Row(y);
            for (int x = 0; x < 400; x++)
            {
                row[x] = x < 200 ? new Rgb8(255, 0, 0) : new Rgb8(0, 0, 255);
            }
        }

        return new ImageData(Encode(halves), type);
    }

    private static byte[] Encode(Raster<Rgb8> raster)
    {
        using MemoryStream png = new();
        raster.Save(png, "png");
        return png.ToArray();
    }

    /// <summary>The red and blue pixels on the page, and the bounds of everything not white.</summary>
    private static (int Red, int Blue, RectF Bounds) Count(Raster<Rgba8> page)
    {
        int red = 0, blue = 0;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
            {
                Rgba8 p = page.GetPixel(x, y);
                red += p.R > 200 && p.G < 60 && p.B < 60 ? 1 : 0;
                blue += p.B > 200 && p.R < 60 && p.G < 60 ? 1 : 0;
            }
        }

        return (red, blue, Bounds(page, p => p.R < 240 || p.G < 240 || p.B < 240));
    }

    private static RectF Bounds(Raster<Rgba8> page, Func<Rgba8, bool> inside)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
            {
                if (inside(page.GetPixel(x, y)))
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return right < 0 ? default : new RectF(left, top, right - left + 1, bottom - top + 1);
    }
}
