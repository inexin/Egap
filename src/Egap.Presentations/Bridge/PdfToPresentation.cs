using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Ocr;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Pdf.Content;
using Egap.Pdf.Ocr;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>
/// Lays a PDF's analysed pages out as slides (Presentation.FromPdf): a slide per page at the page's displayed size, the
/// page's colour or full-page image as the slide's background, stored images as pictures and painted paths as shapes in the
/// order the page paints them, figures as one picture each, and on top of everything a text box per block of text, its
/// lines breaking where the PDF's do and spaced exactly as they are.
/// </summary>
internal static partial class PdfToPresentation
{
    /// <summary>EMUs in a point.</summary>
    internal const double EmusPerPoint = 12700;

    /// <summary>The shortest side PowerPoint takes, in EMUs: an inch.</summary>
    private const long MinSide = 914_400;

    /// <summary>The longest side PowerPoint takes, in EMUs: 56 inches.</summary>
    private const long MaxSide = 51_206_400;

    public static Presentation Convert(PdfDocument pdf, PdfToPresentationOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        options ??= PdfToPresentationOptions.Default;
        // A page named twice is read once, where it first comes: a link to it goes to its one slide.
        IReadOnlyList<int> indices = Indices(pdf, options);
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, indices, options.Layout with { TrackOperations = true }, cancellationToken);
        return Build(pdf, drafts, options, new WarningCollector(), cancellationToken);
    }

    /// <summary>As <see cref="Convert"/>, with scanned pages read by the options' OCR engine first when one is set.</summary>
    public static async Task<Presentation> ConvertAsync(PdfDocument pdf, PdfToPresentationOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        options ??= PdfToPresentationOptions.Default;
        IReadOnlyList<int> indices = Indices(pdf, options);
        PdfLayoutOptions layout = options.Layout with { TrackOperations = true };
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, indices, layout, cancellationToken);
        WarningCollector warnings = new();
        if (options.OcrEngine is IOcrEngine engine)
        {
            using ScanOcr? read = await ScanOcr.ReadAsync(pdf, drafts, indices, layout, engine, options.Ocr, cancellationToken).ConfigureAwait(false);
            if (read is not null)
            {
                foreach (PdfOcrPageReport failed in read.Failed)
                {
                    warnings.Add(ConversionWarningKind.LayoutApproximated, $"OCR failed on page {failed.PageIndex + 1}: {failed.Message}");
                }

                return Build(read.Document, read.Drafts, options, warnings, cancellationToken);
            }
        }

        return Build(pdf, drafts, options, warnings, cancellationToken);
    }

    /// <summary>The pages to read, each once, where it first comes: a link to a page named twice goes to its one slide.</summary>
    private static IReadOnlyList<int> Indices(PdfDocument pdf, PdfToPresentationOptions options) =>
        options.Pages is { } pages ? [.. pages.Resolve(pdf.Pages.Count).Distinct()] : [.. Enumerable.Range(0, pdf.Pages.Count)];

    private static Presentation Build(PdfDocument pdf, List<PageDraft> drafts, PdfToPresentationOptions options, WarningCollector warnings, CancellationToken cancellationToken)
    {
        Presentation deck = Presentation.Create();
        if (drafts.Count > 0)
        {
            SlideMaster master = deck.SlideMasters[0];
            SlideLayout layout = master.GetLayout(SlideLayoutType.Blank) ?? master.Layouts[^1];
            (double width, double height) = (drafts[0].Content.Width, drafts[0].Content.Height);
            (long slideWidth, long slideHeight, bool fitted) = SizeOf(width, height);
            if (fitted)
            {
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Pages under 1 inch or over 56 inches on a side were scaled to a size a slide can be.");
            }

            deck.SlideSize = new SlideSize(slideWidth, slideHeight);

            // Every slide first, so a link can go to any of them.
            Dictionary<int, Slide> slides = [];
            List<Slide> list = [];
            foreach (PageDraft draft in drafts)
            {
                Slide slide = deck.Slides.Add(layout);
                slides[draft.Content.Index] = slide;
                list.Add(slide);
            }

            TextMeasurer measurer = new();
            StoredPictures pictures = new(options.Statistics);
            for (int i = 0; i < drafts.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PageContent content = drafts[i].Content;
                double scale = Math.Min(slideWidth / (content.Width * EmusPerPoint), slideHeight / (content.Height * EmusPerPoint));
                if (!double.IsFinite(scale) || scale <= 0)
                {
                    scale = 1;
                }

                double left = (slideWidth - (content.Width * EmusPerPoint * scale)) / 2, top = (slideHeight - (content.Height * EmusPerPoint * scale)) / 2;
                if (i > 0 && (Math.Abs(content.Width - width) > 1 || Math.Abs(content.Height - height) > 1))
                {
                    warnings.Add(ConversionWarningKind.LayoutApproximated, "Pages of another size than the first were scaled to fit the slide and centred.");
                }

                new SlideWriter(pdf, deck, list[i], drafts[i].Scene, slides, options, warnings, measurer, pictures, scale, left, top, cancellationToken).Write();
            }

            if (options.EmbedFonts)
            {
                EmbedFonts(deck, drafts, measurer, warnings);
            }
        }

        if (options.OnWarning is { } report)
        {
            foreach (ConversionWarning warning in warnings.ToList())
            {
                report(warning);
            }
        }

        return deck;
    }

    /// <summary>The slide size for a page of <paramref name="width"/> by <paramref name="height"/> points, and whether it had to be scaled to one PowerPoint takes.</summary>
    internal static (long Width, long Height, bool Fitted) SizeOf(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
        {
            return (12_192_000, 6_858_000, true);
        }

        double w = width * EmusPerPoint, h = height * EmusPerPoint, scale = 1;
        if (Math.Max(w, h) > MaxSide)
        {
            scale = MaxSide / Math.Max(w, h);
        }

        if (Math.Min(w, h) * scale < MinSide)
        {
            scale = MinSide / Math.Min(w, h);
        }

        long sw = Math.Clamp((long)Math.Round(w * scale), MinSide, MaxSide), sh = Math.Clamp((long)Math.Round(h * scale), MinSide, MaxSide);
        return (sw, sh, Math.Abs(scale - 1) > 1e-9);
    }

    /// <summary>The pictures a conversion makes of stored images: each image is read once, however often it is drawn.</summary>
    private sealed class StoredPictures(DrawingStatistics? statistics)
    {
        private readonly Dictionary<(object Image, PdfObject? Spaces), byte[]?> made = new(new SameImage());

        /// <summary>The media part each picture's bytes went into.</summary>
        public Dictionary<byte[], string> Parts { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>As <see cref="Stored"/>.</summary>
        public byte[]? Of(PdfImage? image)
        {
            if (image is null || ((object?)image.Stream ?? image.Inline) is not object source)
            {
                return null;
            }

            (object, PdfObject?) key = (source, image.Resources?.Get("ColorSpace")?.Resolve());
            if (!made.TryGetValue(key, out byte[]? bytes))
            {
                if (statistics is not null)
                {
                    statistics.ImagesRead++;
                }

                made[key] = bytes = Stored(image);
            }

            return bytes;
        }
    }

    /// <summary>
    /// Whether two places draw one image: one stream, or inline images of the same parameters and data (a form drawn again is
    /// read again), under the same colour space resources, which say what a named or device colour space's samples mean.
    /// </summary>
    internal sealed class SameImage : IEqualityComparer<(object Image, PdfObject? Spaces)>
    {
        public bool Equals((object Image, PdfObject? Spaces) x, (object Image, PdfObject? Spaces) y) =>
            ReferenceEquals(x.Spaces, y.Spaces)
            && (ReferenceEquals(x.Image, y.Image) || (x.Image is PdfInlineImage a && y.Image is PdfInlineImage b && ContentEquality.Same(a, b)));

        public int GetHashCode((object Image, PdfObject? Spaces) key)
        {
            if (key.Image is not PdfInlineImage inline)
            {
                return RuntimeHelpers.GetHashCode(key.Image);
            }

            HashCode hash = new();
            hash.AddBytes(inline.Data);
            return hash.ToHashCode();
        }
    }

    /// <summary>A page's placed images by the stream or inline data each draws and the point it is placed at.</summary>
    private sealed class PlacedImages
    {
        /// <summary>The room a matrix may differ by and still be the same place, as <c>PdfLayoutAnalyzer.Match</c> takes it.</summary>
        private const double Tolerance = 0.01;

        private readonly Dictionary<(object Source, double X, double Y), List<PdfPlacedImage>> images = new(new SamePlace());

        public PlacedImages(IReadOnlyList<PdfPlacedImage>? placed, PageContent content)
        {
            foreach (PdfPlacedImage image in placed ?? [])
            {
                if (((object?)image.Image.Stream ?? image.Image.Inline) is not object source)
                {
                    continue;
                }

                PdfMatrix m = image.Matrix * content.ToDisplayed;
                (object, double, double) key = (source, Math.Floor(m.E), Math.Floor(m.F));
                if (!images.TryGetValue(key, out List<PdfPlacedImage>? there))
                {
                    images[key] = there = [];
                }

                there.Add(image);
            }
        }

        /// <summary>The placed images of what <paramref name="image"/> draws at about its point, or null.</summary>
        public List<PdfPlacedImage>? At(PageImage image)
        {
            if (((object?)image.Stream ?? image.Inline) is not object source)
            {
                return null;
            }

            double e = image.Matrix.E, f = image.Matrix.F;
            for (double x = Math.Floor(e - Tolerance); double.IsFinite(x) && Math.Abs(x) < 1e15 && x <= Math.Floor(e + Tolerance); x++)
            {
                for (double y = Math.Floor(f - Tolerance); double.IsFinite(y) && Math.Abs(y) < 1e15 && y <= Math.Floor(f + Tolerance); y++)
                {
                    if (images.TryGetValue((source, x, y), out List<PdfPlacedImage>? there))
                    {
                        return there;
                    }
                }
            }

            return null;
        }

        private sealed class SamePlace : IEqualityComparer<(object Source, double X, double Y)>
        {
            public bool Equals((object Source, double X, double Y) x, (object Source, double X, double Y) y) =>
                x.X.Equals(y.X) && x.Y.Equals(y.Y)
                && (ReferenceEquals(x.Source, y.Source) || (x.Source is PdfInlineImage a && y.Source is PdfInlineImage b && a.Data.SequenceEqual(b.Data)));

            public int GetHashCode((object Source, double X, double Y) key)
            {
                HashCode hash = new();
                if (key.Source is PdfInlineImage inline)
                {
                    hash.AddBytes(inline.Data);
                }
                else
                {
                    hash.Add(RuntimeHelpers.GetHashCode(key.Source));
                }

                hash.Add(key.X);
                hash.Add(key.Y);
                return hash.ToHashCode();
            }
        }
    }

    /// <summary>Whether an image's <c>/Decode</c> leaves its samples as they are: it has none, or 0 1 for each component.</summary>
    private static bool SamplesAsStored(PdfImage image, int components)
    {
        if (image.Parameters.Get("Decode")?.Resolve() is not PdfArray decode || decode.Count < 2 * components)
        {
            return true;
        }

        for (int i = 0; i < 2 * components; i++)
        {
            if (decode.GetNumber(i) is not double value || value != i % 2)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a JPEG's <c>/ColorTransform</c> leaves its three components to be read as a JPEG's usually are: it says
    /// nothing, or 1, the default.
    /// </summary>
    private static bool ColoursAsStored(PdfImage image)
    {
        PdfObject? parameters = (image.Parameters.Get("DecodeParms") ?? image.Parameters.Get("DP"))?.Resolve();
        if (parameters is PdfArray { Count: > 0 } array)
        {
            parameters = array[0].Resolve();
        }

        return parameters is not PdfDictionary dictionary || dictionary.Get("ColorTransform")?.Resolve() is not PdfInteger transform || transform.Value == 1;
    }

    /// <summary>A raster as PNG bytes.</summary>
    internal static byte[] Png(Raster raster)
    {
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    /// <summary>A colour as DrawingML's <c>a:srgbClr</c>, with its alpha when it is not opaque.</summary>
    internal static XElement Color(Rgba8 color)
    {
        XElement rgb = new(PptxNames.A + "srgbClr", new XAttribute("val", string.Create(CultureInfo.InvariantCulture, $"{color.R:X2}{color.G:X2}{color.B:X2}")));
        if (color.A < 255)
        {
            rgb.Add(new XElement(PptxNames.A + "alpha", new XAttribute("val", PptxNames.Text((long)Math.Round(color.A / 255.0 * 100000)))));
        }

        return rgb;
    }

    internal static XElement SolidFill(Rgba8 color) => new(PptxNames.A + "solidFill", Color(color));

    /// <summary>Whether a box is one a slide can place: finite, not empty and not absurdly large.</summary>
    internal static bool Placeable(PageBox box)
    {
        return double.IsFinite(box.Left) && double.IsFinite(box.Top) && double.IsFinite(box.Right) && double.IsFinite(box.Bottom)
            && box.Width > 0 && box.Height > 0 && box.Width < 20000 && box.Height < 20000;
    }

    /// <summary>Whether a placed image is drawn unturned and unflipped: its top edge level and above its bottom.</summary>
    internal static bool Upright(PageImage image)
    {
        IReadOnlyList<PdfPoint> c = image.Corners;
        return Math.Abs(c[0].Y - c[1].Y) < 0.5 && Math.Abs(c[0].X - c[3].X) < 0.5 && c[0].X < c[1].X && c[0].Y < c[3].Y;
    }

    /// <summary>
    /// A stored image as a slide can hold it: a JPEG's own bytes (one DCT filter, RGB or gray, no mask or <c>/Decode</c> change), other images' pixels
    /// as a PNG with their masks as alpha; null for one that will not decode or is a stencil mask.
    /// </summary>
    internal static byte[]? Stored(PdfImage? image)
    {
        if (image is null)
        {
            return null;
        }

        try
        {
            if (image.IsStencilMask)
            {
                return null;
            }

            bool masked = image.Stream?.Dictionary.Get("SMask") is not null || image.Stream?.Dictionary.Get("Mask") is not null;
            if (!masked && image.Filters.Count == 1 && image.Filters[0].Value == "DCTDecode" && image.ColorSpace is PdfName { Value: "DeviceRGB" or "DeviceGray" } space
                && (space.Value == "DeviceGray" || ColoursAsStored(image)) && SamplesAsStored(image, space.Value == "DeviceRGB" ? 3 : 1))
            {
                return image.GetRawBytes();
            }

            using Raster<Rgba8> raster = image.ToRaster<Rgba8>();
            return Png(raster);
        }
        catch (Exception e) when (e is PdfException or NotSupportedException or InvalidDataException or EgamiException or ArgumentException)
        {
            return null;
        }
    }
}
