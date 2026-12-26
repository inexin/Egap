using Egami;
using Egami.Operations;
using Egami.Pixels;

using Egap.Pdf.Optimizing;

namespace Egap.Pdf
{
    /// <summary>When <see cref="PdfDocument.RemoveBlankPages"/> takes a page for blank (Phase 7 design Q15).</summary>
    public sealed record BlankPageOptions
    {
        /// <summary>The default options: at most 0.1% of pixels darker than 90% white, at 50 dpi.</summary>
        public static BlankPageOptions Default { get; } = new();

        /// <summary>Gets the largest share of pixels, 0 to 1, that may be darker than <see cref="WhiteLevel"/>. Defaults to 0.001.</summary>
        public double MaxInkFraction { get; init; } = 0.001;

        /// <summary>Gets how light a pixel must be, 0 to 1, to count as white. Defaults to 0.9.</summary>
        public double WhiteLevel { get; init; } = 0.9;

        /// <summary>Gets the resolution pages with content are rendered at to judge them. Defaults to 50.</summary>
        public double Dpi { get; init; } = 50;
    }

    /// <summary>How <see cref="PdfDocument.DeskewScannedPages"/> straightens scans.</summary>
    public sealed record DeskewOptions
    {
        /// <summary>The default options: skews up to 15 degrees found, below 0.1 left alone.</summary>
        public static DeskewOptions Default { get; } = new();

        /// <summary>Gets the largest skew looked for, in degrees. Defaults to 15.</summary>
        public double MaxAngle { get; init; } = 15;

        /// <summary>Gets the smallest skew corrected, in degrees; smaller ones are left as they are. Defaults to 0.1.</summary>
        public double MinAngle { get; init; } = 0.1;
    }
}

namespace Egap.Pdf.Cleanup
{
    /// <summary>
    /// Blank page removal and deskew (Phase 7 design Q14 and Q15, Build Plan task 18). A page with an annotation to see is
    /// never blank; else a page that paints nothing is blank at once; a page with more than a few words of text never is, even
    /// when they do not show, nor one with any text that does show; any other is rendered in gray without annotations, and is
    /// blank when few enough pixels are darker than the white level. A page whose content is one image covering most of it, and nothing else that shows, is a scan: its skew is
    /// found and corrected with Egami's Deskew, the image keeping its size, a white background filling the corners, and its
    /// encoding (JPEG stays JPEG, bilevel scans go back to bilevel, as CCITT G4 or as 1-bit Flate where that is smaller).
    /// </summary>
    internal static class PageCleanup
    {
        /// <summary>Operators that paint something.</summary>
        private static readonly HashSet<string> Painting = ["f", "F", "f*", "B", "B*", "b", "b*", "S", "s", "sh", "Do", "Tj", "TJ", "'", "\"", "BI"];

        /// <summary>A page with more characters of text than this is never blank, however little of it shows.</summary>
        private const int MaxBlankText = 40;

        /// <summary>A pixel darker than this shows, on a page that draws text.</summary>
        private const int FaintLevel = 250;

        /// <summary>Removes the blank pages; their 1-based numbers as they were. Nothing is removed until every page is judged.</summary>
        public static List<int> RemoveBlank(PdfDocument document, BlankPageOptions options, CancellationToken cancellationToken)
        {
            List<PdfPage> blank = [];
            List<int> numbers = [];
            for (int index = 0; index < document.Pages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PdfPage page = document.Pages[index];
                if (IsBlank(page, options, cancellationToken))
                {
                    blank.Add(page);
                    numbers.Add(index + 1);
                }
            }

            foreach (PdfPage page in blank)
            {
                document.Pages.Remove(page);
            }

            return numbers;
        }

        internal static bool IsBlank(PdfPage page, BlankPageOptions options, CancellationToken cancellationToken = default)
        {
            try
            {
                if (page.Annotations.Any(Shows))
                {
                    return false;
                }

                if (!page.GetContent().Any(op => Painting.Contains(op.Operator)))
                {
                    return true;
                }

                // Text that shows nothing, such as white or clipped words, is still the page's content: it stays.
                if (page.ExtractText().Count(c => !char.IsWhiteSpace(c)) > MaxBlankText)
                {
                    return false;
                }

                using Raster<Gray8> shown = page.Render<Gray8>(new PdfRenderOptions { Dpi = options.Dpi, Annotations = PdfAnnotationRendering.None }, cancellationToken);
                int limit = (int)Math.Round(options.WhiteLevel * 255), dark = 0, darkest = 255;
                for (int y = 0; y < shown.Height; y++)
                {
                    foreach (Gray8 p in shown.Row(y))
                    {
                        dark += p.L < limit ? 1 : 0;
                        darkest = Math.Min(darkest, p.L);
                    }
                }

                if (dark > options.MaxInkFraction * shown.Width * shown.Height)
                {
                    return false;
                }

                // Text that shows keeps its page, however short.
                if (darkest >= FaintLevel)
                {
                    return true;
                }

                TextFinder text = new();
                text.Walk(page);
                return !text.Found;
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                return false;
            }
        }

        /// <summary>Whether an annotation is something to see on the page: not a link or a popup, and not hidden.</summary>
        private static bool Shows(PdfAnnotation annotation)
        {
            PdfAnnotationFlags flags = annotation.Flags;
            return annotation.Subtype is not ("Link" or "Popup") && (flags & PdfAnnotationFlags.Hidden) == 0
                && ((flags & PdfAnnotationFlags.NoView) == 0 || (flags & PdfAnnotationFlags.Print) != 0)
                && (annotation.Subtype == "Text" || !annotation.Rectangle.IsEmpty);
        }

        /// <summary>Looks for a glyph that is drawn: not a space between words, and not in an invisible render mode.</summary>
        private sealed class TextFinder : PdfContentWalker
        {
            public bool Found { get; private set; }

            protected override void OnGlyph(PdfGlyph glyph) => Found |= State.TextRenderMode is not (3 or 7) && !glyph.IsWordSpace;
        }

        /// <summary>Straightens the scanned pages; the 1-based numbers of those it turned.</summary>
        public static List<int> Deskew(PdfDocument document, DeskewOptions options, CancellationToken cancellationToken)
        {
            List<int> straightened = [];
            for (int index = 0; index < document.Pages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PdfPage page = document.Pages[index];
                if (ScanImage(page) is PdfImage scan && Straighten(document, page, scan, options))
                {
                    straightened.Add(index + 1);
                }
            }

            return straightened;
        }

        /// <summary>The page's one image when the page is a scan: it covers 70% of the page and nothing else shows.</summary>
        private static PdfImage? ScanImage(PdfPage page)
        {
            try
            {
                // Painting operators are counted inside forms too: text or graphics there show as much as the page's own.
                PaintCounter painting = new();
                painting.Walk(page);
                if (painting.Count != 1 || page.GetImages() is not [PdfPlacedImage placed]
                    || placed.Image.Stream is null || placed.Image.IsStencilMask)
                {
                    return null;
                }

                PdfRectangle box = page.MediaBox;
                double area = Math.Abs(box.Width * box.Height);
                return area > 0 && Math.Abs(placed.Matrix.Determinant) >= 0.7 * area ? placed.Image : null;
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                return null;
            }
        }

        private static bool Straighten(PdfDocument document, PdfPage page, PdfImage scan, DeskewOptions options)
        {
            Raster<Rgba8> raster;
            try
            {
                raster = scan.ToRaster<Rgba8>(new PdfImageOptions { KeepFinerMasks = true });
            }
            catch (PdfException)
            {
                return false;
            }

            using (raster)
            {
                // Nothing else shows on the page, so what a mask hides is the white paper.
                OnWhite(raster);
                float angle = raster.DetectSkew((float)options.MaxAngle);
                if (!(Math.Abs(angle) >= options.MinAngle))
                {
                    return false;
                }

                SurveyedImageKind kind = ImageSurvey.Classify(scan);
                string? codec = scan.ImageCodec?.Value;
                using Raster<Rgba8> straight = raster.Derive(ops => ops.Deskew((float)options.MaxAngle, new Rgba8(255, 255, 255, 255), keepSize: true));
                if (kind == SurveyedImageKind.Bilevel)
                {
                    // Back to black and white: the turn's grays are thresholded, then coded as G4.
                    using Raster<Gray8> gray = straight.As<Gray8>();
                    for (int y = 0; y < gray.Height; y++)
                    {
                        foreach (ref Gray8 p in gray.Row(y))
                        {
                            p = new Gray8(p.L >= 128 ? (byte)255 : (byte)0);
                        }
                    }

                    scan.Replace(gray);
                    BilevelEncoder.Optimize(new SurveyedImage(scan) { Kind = SurveyedImageKind.Bilevel }, 0);
                }
                else
                {
                    int quality = codec == "DCTDecode" && JpegOptimizer.Quality(scan.GetRawBytes()) is int had ? had : 85;
                    scan.Replace(straight, codec == "DCTDecode" ? PdfImageEncoding.Jpeg(Math.Clamp(quality, 1, 100)) : null);
                }
            }

            document.ResetRenderCache();
            return true;
        }

        private static void OnWhite(Raster<Rgba8> raster)
        {
            for (int y = 0; y < raster.Height; y++)
            {
                foreach (ref Rgba8 p in raster.Row(y))
                {
                    if (p.A != 255)
                    {
                        int paper = 255 * (255 - p.A);
                        p = new Rgba8((byte)(((p.R * p.A) + paper + 127) / 255), (byte)(((p.G * p.A) + paper + 127) / 255), (byte)(((p.B * p.A) + paper + 127) / 255), 255);
                    }
                }
            }
        }

        private sealed class PaintCounter : PdfContentWalker
        {
            public int Count { get; private set; }

            protected override void OnOperation(PdfOperation operation)
            {
                // Do paints what it names: a form's content is counted as it is walked, an image below.
                if (operation.Operator != "Do" && Painting.Contains(operation.Operator))
                {
                    Count++;
                }
            }

            protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
            {
                if (image is not null)
                {
                    Count++;
                }
            }
        }
    }
}
