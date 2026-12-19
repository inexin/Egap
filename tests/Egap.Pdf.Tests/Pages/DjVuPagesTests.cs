using System.Text;
using System.Text.RegularExpressions;

using Egami;
using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

/// <summary>DjVu books as layered PDFs (tests/files/djvu, made with DjVuLibre as its README says).</summary>
public sealed partial class DjVuPagesTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithDjVu();

    private static string File(string name) => Path.Combine(AppContext.BaseDirectory, "files", "djvu", name);

    [Fact]
    public void ABilevelPageIsABlackStencilWithItsTextAndMetadata()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("bilevel.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Equal(144, page.MediaBox.Right, 3);                               // 600 pixels at 300 dpi
        Assert.Equal(96, page.MediaBox.Top, 3);
        PdfImage stencil = Assert.Single(page.GetImages()).Image;
        Assert.True(stencil.IsStencilMask);
        Assert.Equal("JBIG2Decode", stencil.ImageCodec?.Value);
        Assert.Equal(99, Psnr(File("bilevel.djvu"), page, 300), 3);                // exactly Egami's page
        Assert.Equal(Words(File("bilevel.djvu"), 0), Regex.Split(page.ExtractText().Trim(), @"\s+"));
        Assert.Equal("A bilevel page", pdf.Metadata.Title);
        Assert.Equal("Egap tests", pdf.Metadata.Author);
        Assert.True(pdf.Metadata.HasXmp);
    }

    [Fact]
    public void ABookWithoutAPageIsNotADocumentToConvert()
    {
        // Found by fuzzing: a bundle whose directory lists only a shared file.
        Assert.Throws<UnsupportedFormatException>(() => PdfDocument.FromDjVu(File("no-pages.djvu"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TheCcittCodingIsStillThere()
    {
        PdfDjVuOptions options = new() { MaskCoding = PdfDjVuMaskCoding.Ccitt };
        using PdfDocument pdf = PdfDocument.FromDjVu(File("bilevel.djvu"), options, TestContext.Current.CancellationToken);

        PdfImage stencil = Assert.Single(pdf.Pages[0].GetImages()).Image;
        Assert.Equal("CCITTFaxDecode", stencil.ImageCodec?.Value);
        Assert.Equal(99, Psnr(File("bilevel.djvu"), pdf.Pages[0], 300), 3);
    }

    [Fact]
    public void ABookWithASharedDictionaryWritesItsSymbolsOnceAsGlobals()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("shared.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.All(pdf.Pages, page => Assert.All(page.GetImages(), placed => Assert.Equal("JBIG2Decode", placed.Image.ImageCodec?.Value)));
        PdfImage first = pdf.Pages[0].GetImages().First(p => p.Image.IsStencilMask).Image;
        Assert.NotNull(first.Stream?.Dictionary["DecodeParms"]);
        for (int i = 0; i < pdf.Pages.Count; i++)
        {
            using Raster djvu = Raster.Load(File("shared.djvu"), Context, new DjVuReaderOptions { Page = i });
            Assert.True(djvu.Width > 0);
        }

        Assert.Equal(99, Psnr(File("shared.djvu"), pdf.Pages[0], 300), 3);
    }

    [Fact]
    public void AnMmrMaskIsDrawnExactly()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("text3-mmr.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(99, Psnr(File("text3-mmr.djvu"), pdf.Pages[0], 300), 3);
    }

    [Fact]
    public void AJpegBackgroundIsPassedThroughAsItIsStored()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("compound-jpeg.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        PdfImage background = Assert.Single(pdf.Pages[0].GetImages(), p => !p.Image.IsStencilMask && p.Image.Stream?.Dictionary["Mask"] is null).Image;
        Assert.Equal("DCTDecode", background.ImageCodec?.Value);
        Assert.True(Psnr(File("compound-jpeg.djvu"), pdf.Pages[0], 100) >= 30);
    }

    [Fact]
    public void AJpeg2000BackgroundIsPassedThroughAsItIsStored()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("jpeg2000.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(pdf.Pages[0].GetImages(), p => p.Image.ImageCodec?.Value == "JPXDecode");
        Assert.True(Psnr(File("jpeg2000.djvu"), pdf.Pages[0], 100) >= 30);
    }

    [Fact]
    public void LinksBookmarksAndPageTitlesCarryOver()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("links.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(pdf.Pages.SelectMany(p => p.Annotations), a => a is PdfLinkAnnotation);
        Assert.NotEmpty(pdf.Outline.Children);
        Assert.Contains(pdf.Pages.Select((_, i) => pdf.Pages.GetLabel(i)), label => label.Length > 0);

        PdfDjVuOptions off = new() { Links = false, Outline = false };
        using PdfDocument plain = PdfDocument.FromDjVu(File("links.djvu"), off, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(plain.Pages.SelectMany(p => p.Annotations), a => a is PdfLinkAnnotation);
        Assert.Empty(plain.Outline.Children);
    }

    [Fact]
    public void TheTextLayerIsOnePositionedLinePerTextLine()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("bilevel.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        string content = Encoding.ASCII.GetString(pdf.Pages[0].GetContent().ToBytes());
        int lines = DjVuFormat.ReadText(File("bilevel.djvu"), Context)[0].Lines.Count;
        Assert.Equal(lines, Regex.Count(content, @"\bTm\b"));
        Assert.Equal(lines, Regex.Count(content, @"\bTf\b"));
        Assert.Contains("3 Tr", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AColourPageIsAJpegBackgroundAtItsStoredSizeAndAStencilPerColour()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("colour.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        PdfPage page = Assert.Single(pdf.Pages);
        List<PdfImage> images = [.. page.GetImages().Select(p => p.Image)];
        PdfImage background = Assert.Single(images, i => !i.IsStencilMask);
        Assert.Equal(("DCTDecode", 200, 134), (background.ImageCodec?.Value, background.Width, background.Height));
        Assert.Equal(2, images.Count(i => i.IsStencilMask));                       // the brown text and the red heading
        Assert.True(Psnr(File("colour.djvu"), page, 150) >= 35);
    }

    [Fact]
    public void APalettePageIsDrawnExactly()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("palette.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.All(pdf.Pages[0].GetImages(), placed => Assert.True(placed.Image.IsStencilMask));
        Assert.Equal(99, Psnr(File("palette.djvu"), pdf.Pages[0], 150), 3);
    }

    [Fact]
    public void AForegroundOfManyColoursIsAnImageThroughTheMask()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("rainbow.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        PdfImage foreground = Assert.Single(pdf.Pages[0].GetImages(), p => p.Image.Stream?.Dictionary["Mask"] is not null).Image;
        Assert.Equal("DCTDecode", foreground.ImageCodec?.Value);
        Assert.Equal(100, foreground.Width);                                        // the foreground's stored size
        Assert.True(Psnr(File("rainbow.djvu"), pdf.Pages[0], 150) >= 25);
    }

    [Fact]
    public void APhotoPageIsOneJpeg()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("photo.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        PdfImage photo = Assert.Single(pdf.Pages[0].GetImages()).Image;
        Assert.Equal(("DCTDecode", 300, 200), (photo.ImageCodec?.Value, photo.Width, photo.Height));
        Assert.Equal(216, pdf.Pages[0].MediaBox.Right, 3);                         // 300 pixels at 100 dpi
        Assert.True(Psnr(File("photo.djvu"), pdf.Pages[0], 100) >= 30);
    }

    [Fact]
    public void APageKeepsItsRotation()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(File("rotated.djvu"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(270, pdf.Pages[0].Rotate);                                    // set-rotation 1 is a quarter turn anticlockwise
        Assert.Equal(144, pdf.Pages[0].MediaBox.Right, 3);                         // the page as stored, turned by /Rotate
    }

    [Fact]
    public void BundledAndIndirectBooksGiveTheSamePages()
    {
        using PdfDocument bundled = PdfDocument.FromDjVu(File("book.djvu"), cancellationToken: TestContext.Current.CancellationToken);
        using PdfDocument indirect = PdfDocument.FromDjVu(File(Path.Combine("indirect", "index.djvu")), cancellationToken: TestContext.Current.CancellationToken);
        using FileStream stream = System.IO.File.OpenRead(File("book.djvu"));
        using PdfDocument streamed = PdfDocument.FromDjVu(stream, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, bundled.Pages.Count);
        foreach (PdfDocument other in new[] { indirect, streamed })
        {
            Assert.Equal(3, other.Pages.Count);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(bundled.Pages[i].MediaBox, other.Pages[i].MediaBox);
                Assert.Equal(bundled.Pages[i].ExtractText(), other.Pages[i].ExtractText());
                Assert.Equal(bundled.Pages[i].GetImages().Count, other.Pages[i].GetImages().Count);
            }
        }

        Assert.Equal("A bilevel page", bundled.Metadata.Title);
        Assert.Equal("A bilevel page", indirect.Metadata.Title);
    }

    [Fact]
    public void OptionsPickPagesAndLeaveTheTextOut()
    {
        byte[] book = System.IO.File.ReadAllBytes(File("book.djvu"));

        using PdfDocument pdf = PdfDocument.FromDjVu(book, new PdfDjVuOptions { Pages = PdfPageRange.Parse("3,1"), Text = false }, TestContext.Current.CancellationToken);

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(216, pdf.Pages[0].MediaBox.Right, 3);                         // the photo first
        Assert.Equal(144, pdf.Pages[1].MediaBox.Right, 3);
        Assert.Empty(pdf.Pages[1].ExtractText().Trim());
    }

    [Fact]
    public void ALowerQualityMakesASmallerBackground()
    {
        using PdfDocument high = PdfDocument.FromDjVu(File("photo.djvu"), new PdfDjVuOptions { BackgroundQuality = 95 }, TestContext.Current.CancellationToken);
        using PdfDocument low = PdfDocument.FromDjVu(File("photo.djvu"), new PdfDjVuOptions { BackgroundQuality = 20 }, TestContext.Current.CancellationToken);

        Assert.True(low.Pages[0].GetImages()[0].Image.GetRawBytes().Length < high.Pages[0].GetImages()[0].Image.GetRawBytes().Length);
    }

    [Fact]
    public void RefusesBadOptionsAndInput()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfDjVuOptions { BackgroundQuality = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfDjVuOptions { MaskCoding = (PdfDjVuMaskCoding)7 });
        Assert.Throws<ArgumentException>(() => PdfDocument.FromDjVu(File("book.djvu"), new PdfDjVuOptions { Pages = PdfPageRange.Parse("x1-z") }, TestContext.Current.CancellationToken));
        Assert.ThrowsAny<Egami.EgamiException>(() => PdfDocument.FromDjVu("not a djvu file"u8.ToArray(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => PdfDocument.FromDjVu(File("book.djvu"), cancellationToken: new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ADirectoryOffsetPastTheFileIsPassedOver()
    {
        // Found by the fuzz target: the bundled directory's first offset, 0xFFFFFFFF, overflowed the bounds check.
        byte[] book = System.IO.File.ReadAllBytes(File("book.djvu"));
        book.AsSpan(27, 4).Fill(0xFF);

        try
        {
            using PdfDocument pdf = PdfDocument.FromDjVu(book, cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotEmpty(pdf.Pages);
        }
        catch (Egami.EgamiException)
        {
        }
    }

    [Fact]
    public void TheSavedPdfReadsBack()
    {
        using MemoryStream saved = new();
        using (PdfDocument pdf = PdfDocument.FromDjVu(File("book.djvu"), cancellationToken: TestContext.Current.CancellationToken))
        {
            pdf.Save(saved);
        }

        using PdfDocument read = PdfDocument.Open(saved.ToArray());
        Assert.Equal(3, read.Pages.Count);
        Assert.Equal(Words(File("book.djvu"), 0), Regex.Split(read.Pages[0].ExtractText().Trim(), @"\s+"));
    }

    /// <summary>The words of a page's hidden text, in order.</summary>
    private static string[] Words(string path, int page)
    {
        return [.. DjVuFormat.ReadText(path, Context)[page].Words.Select(w => w.Text)];
    }

    /// <summary>The PSNR of Egap's render of the page at the DjVu page's resolution against Egami's render of the DjVu page; 99 when equal.</summary>
    private static double Psnr(string path, PdfPage page, double dpi)
    {
        using Raster djvu = Raster.Load(path, Context, new DjVuReaderOptions { Page = 0 });
        using Raster<Rgb8> expected = djvu.As<Rgb8>();
        using Raster<Rgba8> rendered = page.Render(new PdfRenderOptions { Dpi = dpi }, TestContext.Current.CancellationToken);
        int w = Math.Min(expected.Width, rendered.Width), h = Math.Min(expected.Height, rendered.Height);
        double sum = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Rgb8 e = expected.GetPixel(x, y);
                Rgba8 a = rendered.GetPixel(x, y);
                sum += ((e.R - a.R) * (e.R - a.R)) + ((e.G - a.G) * (e.G - a.G)) + ((e.B - a.B) * (e.B - a.B));
            }
        }

        double mse = sum / (3.0 * w * h);
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255 / mse);
    }
}
