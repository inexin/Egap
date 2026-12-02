using Egami;
using Egami.Drawing;
using Egami.Formats.Eps;
using Egami.Svg;

namespace Egap.Documents.Layout;

/// <summary>Draws a vector picture the document stores as bytes into a rectangle on a canvas.</summary>
internal interface IPictureDrawer
{
    /// <summary>Whether this drawer handles pictures of <paramref name="contentType"/>.</summary>
    bool CanDraw(string contentType);

    /// <summary>Draws <paramref name="bytes"/> into <paramref name="rect"/>; throws when the picture is damaged.</summary>
    void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect);

    /// <summary>Draws a picture whose media type carries parameters the drawer reads, such as a PDF's page.</summary>
    void Draw(ReadOnlyMemory<byte> bytes, string contentType, Canvas canvas, RectF rect) => Draw(bytes, canvas, rect);
}

/// <summary>
/// The picture formats layout draws itself: EMF and WMF through Egami.Metafiles, SVG through Egami.Svg, and EPS by its
/// preview. Raster formats are not here; they are decoded by Egami's codecs and drawn as images.
/// </summary>
internal static class PictureDrawers
{
    private static readonly IPictureDrawer[] Drawers = [new MetafileDrawer(), new SvgDrawer(), new EpsDrawer(), new PdfPageDrawer()];

    /// <summary>
    /// Whether <paramref name="contentType"/> names a PDF file, drawn as the picture by one of its pages: the first, or the one
    /// a <c>page</c> parameter numbers from 1 (<c>application/pdf; page=3</c>).
    /// </summary>
    public static bool IsPdf(string contentType) =>
        contentType.AsSpan().Trim().StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase)
        && (contentType.Trim().Length == "application/pdf".Length || contentType.Trim()["application/pdf".Length] is ';' or ' ');

    /// <summary>The 0-based page a PDF picture's media type names, 0 when it names none.</summary>
    public static int PdfPage(string contentType)
    {
        int at = contentType.IndexOf("page=", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && int.TryParse(contentType.AsSpan(at + 5).Trim().TrimEnd(';'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int page) && page >= 1
            ? page - 1 : 0;
    }

    // Each PDF picture's PNG, made once however many times a file format writes it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageData, ImageData> PortableImages = [];

    /// <summary>
    /// The picture as a file format other than PDF can hold it: a PDF picture's page drawn as a PNG at 150 dots per inch,
    /// any other picture as it is. For DOCX, ODT, RTF, HTML and the other formats Egap writes, whose readers show no PDF pictures.
    /// </summary>
    public static ImageData Portable(ImageData image)
    {
        if (!IsPdf(image.ContentType) || image.Bytes.Length == 0)
        {
            return image;
        }

        try
        {
            return PortableImages.GetValue(image, PdfPageDrawer.Png);
        }
        catch (Exception e) when (IsDrawFailure(e))
        {
            // A PDF that cannot be read stays as it is, which the format's reader shows as a broken picture.
            return image;
        }
    }

    /// <summary>Whether <paramref name="contentType"/> names Encapsulated PostScript, by any of the types files give it.</summary>
    public static bool IsEps(string contentType) =>
        contentType.ToLowerInvariant() is "application/postscript" or "application/eps" or "application/x-eps" or "image/eps" or "image/x-eps";

    /// <summary>
    /// Whether layout can draw <paramref name="image"/>: false only for an EPS file without a preview (layout runs no
    /// PostScript), which it leaves as an empty box with a <see cref="LayoutWarningKind.PictureNotDrawn"/> warning.
    /// </summary>
    public static bool Draws(ImageData image) => !IsEps(image.ContentType) || EpsDrawer.Preview(image.Bytes) is not null;

    /// <summary>The drawer for <paramref name="contentType"/>, or <see langword="null"/> when it is a raster format.</summary>
    public static IPictureDrawer? For(string contentType)
    {
        foreach (IPictureDrawer drawer in Drawers)
        {
            if (drawer.CanDraw(contentType))
            {
                return drawer;
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="e"/> is how a drawer reports a picture it cannot draw.</summary>
    public static bool IsDrawFailure(Exception e) =>
        e is NotSupportedException or InvalidDataException or ArgumentException or EgamiException or SvgException;

    // Word's EMF and WMF pictures play back through Egami.Metafiles.
    private sealed class MetafileDrawer : IPictureDrawer
    {
        public bool CanDraw(string contentType) => contentType is "image/x-emf" or "image/x-wmf" or "image/emf" or "image/wmf";

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect) => Egami.Metafiles.Metafile.Load(bytes).Draw(canvas, rect);
    }

    /// <summary>
    /// Encapsulated PostScript, drawn by its preview, the best the file has (Egami's <see cref="EpsFile"/>, which runs no
    /// PostScript): Photoshop's full image, else the TIFF preview, else the Windows metafile preview, drawn as vectors, else the
    /// EPSI bitmap. A file without any throws, leaving the box empty.
    /// </summary>
    private sealed class EpsDrawer : IPictureDrawer
    {
        // Each document's bytes keep their preview, decoded once however many pages and sizes draw it.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Prepared> Previews = [];

        public bool CanDraw(string contentType) => IsEps(contentType);

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect)
        {
            switch (Preview(bytes))
            {
                case { Metafile: { } metafile }:
                    metafile.Draw(canvas, rect);
                    break;
                case { Image: { } image }:
                    canvas.DrawImage(image, rect);
                    break;
                default:
                    throw new NotSupportedException("The EPS picture has no preview, and Egap runs no PostScript.");
            }
        }

        /// <summary>The preview of an EPS file, or null when it has none or is not EPS.</summary>
        public static Prepared? Preview(ReadOnlyMemory<byte> bytes)
        {
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> segment) && segment.Offset == 0
                && segment.Count == segment.Array!.Length)
            {
                return Previews.GetValue(segment.Array, array => Prepare(array)).OrNull;
            }

            return Prepare(bytes).OrNull;
        }

        private static Prepared Prepare(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                EpsFile file = EpsFile.Load(bytes);
                return file.Preview switch
                {
                    EpsPreviewKind.Wmf => new Prepared(Egami.Metafiles.Metafile.Load(file.WmfPreview), null),
                    EpsPreviewKind.None => Prepared.None,

                    // Egami's EPS reader loads the Photoshop image, TIFF or EPSI preview, in that order.
                    _ => new Prepared(null, EncodedImage.Load(bytes, Imaging.Context)),
                };
            }
            catch (Exception e) when (IsDrawFailure(e))
            {
                return Prepared.None;
            }
        }

        /// <summary>A decoded preview: a metafile drawn as vectors or an image.</summary>
        public sealed record Prepared(Egami.Metafiles.Metafile? Metafile, EncodedImage? Image)
        {
            public static Prepared None { get; } = new(null, null);

            public Prepared? OrNull => Metafile is null && Image is null ? null : this;
        }
    }

    // SVG stays vector: drawn onto whatever canvas this is, fitted by its preserveAspectRatio.
    private sealed class SvgDrawer : IPictureDrawer
    {
        public bool CanDraw(string contentType) => contentType == "image/svg+xml";

        // A picture drawn on every page (a logo or a barcode in a header) is parsed and drawn once at each size: each document's
        // bytes keep the recording, which a PDF writes once as a form and shows on every page.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Drawn> Recorded = [];

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect)
        {
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> segment) && segment.Offset == 0
                && segment.Count == segment.Array!.Length && rect.Width > 0 && rect.Height > 0)
            {
                Drawn drawn = Recorded.GetValue(segment.Array, array => new Drawn(Load(array)));
                canvas.DrawPicture(drawn.At(rect.Width, rect.Height), System.Numerics.Matrix3x2.CreateTranslation(rect.X, rect.Y));
                return;
            }

            Load(bytes.ToArray()).Draw(canvas, rect);
        }

        /// <summary>A parsed SVG with its drawing at the last size asked for.</summary>
        private sealed class Drawn(SvgDocument document)
        {
            private (float Width, float Height, Egami.Drawing.Picture Picture)? last;

            public Egami.Drawing.Picture At(float width, float height)
            {
                lock (this)
                {
                    if (last is not { } known || known.Width != width || known.Height != height)
                    {
                        PictureRecorder recorder = new(new RectF(0, 0, width, height));
                        document.Draw(recorder, new RectF(0, 0, width, height));
                        known = (width, height, recorder.Finish());
                        last = known;
                    }

                    return known.Picture;
                }
            }
        }

        private static SvgDocument Load(byte[] bytes)
        {
            using MemoryStream stream = new(bytes, writable: false);
            return SvgDocument.Load(stream);
        }
    }

    /// <summary>
    /// A PDF picture: the file's first page, as a viewer shows it. A PDF export places the page itself, as a form XObject with
    /// its text and vectors; any other canvas gets the page rendered at 2 pixels a point.
    /// </summary>
    private sealed class PdfPageDrawer : IPictureDrawer
    {
        // Each file is opened once, however many pages and sizes draw it; it stays open while a PDF made from it is unsaved.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Egap.Pdf.PdfDocument> Sources = [];

        // The form each target document holds for each file, written once however often it is drawn.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Egap.Pdf.PdfDocument, Dictionary<(Egap.Pdf.PdfDocument, int), Egap.Pdf.PdfFormXObject>> Forms = [];

        public bool CanDraw(string contentType) => IsPdf(contentType);

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect) => Draw(bytes, "application/pdf", canvas, rect);

        public void Draw(ReadOnlyMemory<byte> bytes, string contentType, Canvas canvas, RectF rect)
        {
            int index = PdfPage(contentType);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            Egap.Pdf.PdfDocument source = Open(bytes);
            lock (source)
            {
                if (index >= source.Pages.Count)
                {
                    throw new InvalidDataException($"The PDF picture has no page {index + 1}.");
                }

                if (canvas is Egap.Pdf.PdfCanvas pdfCanvas && PdfTargets.Of(pdfCanvas) is { } target)
                {
                    Dictionary<(Egap.Pdf.PdfDocument, int), Egap.Pdf.PdfFormXObject> forms = Forms.GetValue(target, _ => []);
                    if (!forms.TryGetValue((source, index), out Egap.Pdf.PdfFormXObject? form))
                    {
                        form = source.Pages[index].ToFormXObject(target);
                        forms[(source, index)] = form;
                    }

                    pdfCanvas.DrawForm(form, rect);
                    return;
                }

                int width = (int)Math.Clamp(Math.Ceiling(rect.Width * 2), 1, 8192), height = (int)Math.Clamp(Math.Ceiling(rect.Height * 2), 1, 8192);
                using Raster<Egami.Pixels.Rgba8> page = source.Pages[index].Render(new Egap.Pdf.PdfRenderOptions { FitWidth = width, FitHeight = height });
                canvas.DrawImage(page, rect);
            }
        }

        /// <summary>The picture's page as a PNG at 150 dots per inch, at most 8192 pixels a side.</summary>
        public static ImageData Png(ImageData image)
        {
            Egap.Pdf.PdfDocument source = Open(image.Bytes);
            int index = PdfPage(image.ContentType);
            lock (source)
            {
                if (index >= source.Pages.Count)
                {
                    throw new InvalidDataException($"The PDF picture has no page {index + 1}.");
                }

                Egap.Pdf.PdfPage pdfPage = source.Pages[index];
                double side = Math.Max(Math.Abs(pdfPage.CropBox.Width), Math.Abs(pdfPage.CropBox.Height)) * 150 / 72;
                using Raster<Egami.Pixels.Rgba8> page = pdfPage.Render(side is > 8192 or not > 0
                    ? new Egap.Pdf.PdfRenderOptions { FitWidth = 8192, FitHeight = 8192 }
                    : new Egap.Pdf.PdfRenderOptions { Dpi = 150 });
                using MemoryStream png = new();
                page.Save(png, Egami.Formats.Png.PngFormat.Info);
                return new ImageData(png.ToArray(), "image/png");
            }
        }

        private static Egap.Pdf.PdfDocument Open(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> segment) && segment.Offset == 0
                    && segment.Count == segment.Array!.Length)
                {
                    return Sources.GetValue(segment.Array, array => Egap.Pdf.PdfDocument.Open(array));
                }

                return Egap.Pdf.PdfDocument.Open(bytes.ToArray());
            }
            catch (Egap.Pdf.PdfException e)
            {
                throw new InvalidDataException("The PDF picture cannot be read: " + e.Message, e);
            }
        }
    }
}

/// <summary>The PDF a PDF export's page canvases draw into, for drawers that place objects of their own in it.</summary>
internal static class PdfTargets
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Egap.Pdf.PdfPage, Egap.Pdf.PdfDocument> Targets = [];

    /// <summary>Notes that <paramref name="page"/> belongs to <paramref name="document"/>.</summary>
    public static void Add(Egap.Pdf.PdfPage page, Egap.Pdf.PdfDocument document) => Targets.AddOrUpdate(page, document);

    /// <summary>The document <paramref name="canvas"/>'s page belongs to, when an export noted it.</summary>
    public static Egap.Pdf.PdfDocument? Of(Egap.Pdf.PdfCanvas canvas) => Targets.TryGetValue(canvas.Page, out Egap.Pdf.PdfDocument? document) ? document : null;
}
