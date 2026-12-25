using Egami;
using Egami.Drawing;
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
/// The picture formats layout draws itself: EMF and WMF through Egami.Metafiles, SVG through Egami.Svg, EPS by running
/// its PostScript, and PDF pages. Raster formats are not here; they are decoded by Egami's codecs and drawn as images.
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
    public static int PdfPage(string contentType) =>
        Parameter(contentType, "page") is { } value
        && int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int page) && page >= 1
            ? page - 1 : 0;

    /// <summary>The box a PDF picture's media type names in its <c>box</c> parameter (crop, trim, bleed, art, media); the crop box when it names none.</summary>
    public static Egap.Pdf.PdfPageBox PdfBox(string contentType) => Parameter(contentType, "box")?.ToLowerInvariant() switch
    {
        "trim" => Egap.Pdf.PdfPageBox.TrimBox,
        "bleed" => Egap.Pdf.PdfPageBox.BleedBox,
        "art" => Egap.Pdf.PdfPageBox.ArtBox,
        "media" => Egap.Pdf.PdfPageBox.MediaBox,
        _ => Egap.Pdf.PdfPageBox.CropBox,
    };

    /// <summary>
    /// The media type of a PDF picture showing page <paramref name="index"/> (0-based) by <paramref name="box"/>: the box
    /// first, written only when it is not the crop box, so a reader that looks for <c>page=</c> alone still finds the page.
    /// </summary>
    public static string PdfContentType(int index, Egap.Pdf.PdfPageBox box) => PdfContentType(index, box, fields: false, links: false);

    /// <summary>
    /// The media type of a PDF picture as <see cref="PdfContentType(int, Egap.Pdf.PdfPageBox)"/> makes it, asking a PDF export
    /// to bring the page's form fields (<c>fields=keep</c>) and links (<c>links=keep</c>) along; both go before <c>page=</c>.
    /// </summary>
    public static string PdfContentType(int index, Egap.Pdf.PdfPageBox box, bool fields, bool links)
    {
        string plain = PdfContentTypeOf(index, box);
        string flags = (fields ? "fields=keep; " : "") + (links ? "links=keep; " : "");
        return flags.Length == 0 ? plain : plain.Insert("application/pdf; ".Length, flags);
    }

    /// <summary>Whether a PDF picture's media type asks for the page's form fields to come along: <c>fields=keep</c>.</summary>
    public static bool PdfFields(string contentType) => string.Equals(Parameter(contentType, "fields"), "keep", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a PDF picture's media type asks for the page's links to come along: <c>links=keep</c>.</summary>
    public static bool PdfLinks(string contentType) => string.Equals(Parameter(contentType, "links"), "keep", StringComparison.OrdinalIgnoreCase);

    private static string PdfContentTypeOf(int index, Egap.Pdf.PdfPageBox box)
    {
        string page = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string? name = box switch
        {
            Egap.Pdf.PdfPageBox.TrimBox => "trim",
            Egap.Pdf.PdfPageBox.BleedBox => "bleed",
            Egap.Pdf.PdfPageBox.ArtBox => "art",
            Egap.Pdf.PdfPageBox.MediaBox => "media",
            _ => null,
        };
        return name is null ? "application/pdf; page=" + page : $"application/pdf; box={name}; page={page}";
    }

    /// <summary>The value of a media type's parameter <paramref name="name"/>, without quotes, or null when it has none.</summary>
    private static string? Parameter(string contentType, string name)
    {
        foreach (string part in contentType.Split(';').Skip(1))
        {
            int equals = part.IndexOf('=');
            if (equals > 0 && part.AsSpan(0, equals).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return part[(equals + 1)..].Trim().Trim('"');
            }
        }

        return null;
    }

    /// <summary>
    /// The size a PDF picture's page is shown at, in points: its box, turned by its rotation and scaled by its user unit;
    /// null when the file cannot be read or has no such page.
    /// </summary>
    public static (double Width, double Height)? PdfPageSize(ImageData image)
    {
        try
        {
            return PdfPageDrawer.Size(image.Bytes, PdfPage(image.ContentType), PdfBox(image.ContentType));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The size page <paramref name="index"/> (0-based) of a PDF is shown at by <paramref name="box"/>; throws an <see cref="InvalidDataException"/> when the file cannot be read or has no such page.</summary>
    public static (double Width, double Height) PdfPageSize(ReadOnlyMemory<byte> bytes, int index, Egap.Pdf.PdfPageBox box) => PdfPageDrawer.Size(bytes, index, box);

    /// <summary>The number of pages of the PDF in <paramref name="bytes"/>; throws an <see cref="InvalidDataException"/> when it cannot be read.</summary>
    public static int PdfPageCount(ReadOnlyMemory<byte> bytes) => PdfPageDrawer.PageCount(bytes);

    /// <summary>
    /// Adds to a PDF export the form fields and links of the PDF pictures it placed that ask for them (<c>fields=keep</c>,
    /// <c>links=keep</c>), moved to where each page is drawn: a warning for each field renamed, and each annotation handed to
    /// <paramref name="tag"/> with the picture it came from, for tagged output.
    /// </summary>
    public static void AddPlacedAnnotations(PdfTargets.Export export, bool links, Action<Node, Egap.Pdf.PdfPage, Egap.Pdf.PdfAnnotation>? tag) =>
        PdfPageDrawer.AddPlacedAnnotations(export, links, tag);

    /// <summary>What the pictures drawn on this thread belong to when they are no document's, such as a deck; null outside it.</summary>
    [ThreadStatic]
    internal static object? Owner;

    /// <summary>The picture being drawn on this thread, which a drawer's warnings name; null outside a picture.</summary>
    [ThreadStatic]
    internal static Node? Drawing;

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

    // Each EPS picture's PNG, made once however many times a file format writes it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageData, ImageData> EpsImages = [];

    /// <summary>
    /// The picture as a format whose readers show neither PDF nor EPS pictures can hold it (HTML, Markdown, RTF): what
    /// <see cref="Portable"/> gives, and an EPS picture as a PNG: its PostScript drawn at 150 dots per inch, else its preview.
    /// An EPS file with neither stays as it is.
    /// </summary>
    public static ImageData Viewable(ImageData image, Document? document)
    {
        if (!IsEps(image.ContentType) || image.Bytes.Length == 0)
        {
            return Portable(image);
        }

        try
        {
            return EpsImages.GetValue(image, i => EpsPictures.Png(i, document));
        }
        catch (Exception e) when (IsDrawFailure(e))
        {
            return image;
        }
    }

    /// <summary>Whether <paramref name="bytes"/> start as a PDF file does, with <c>%PDF-</c>.</summary>
    public static bool StartsAsPdf(ReadOnlySpan<byte> bytes) => bytes.StartsWith("%PDF-"u8);

    /// <summary>
    /// A PDF picture of the file in <paramref name="bytes"/>: the page a <c>#page=N</c> fragment names (as PDF viewers
    /// open one), else the first; null when the bytes are not a PDF or it cannot be read.
    /// </summary>
    public static ImageData? PdfFromBytes(ReadOnlyMemory<byte> bytes, string? fragment = null)
    {
        if (!StartsAsPdf(bytes.Span))
        {
            return null;
        }

        int count;
        try
        {
            count = PdfPageCount(bytes);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        int page = PageOfFragment(fragment) is int asked && asked <= count ? asked : 1;
        return count == 0 ? null : new ImageData(bytes, PdfContentType(page - 1, Egap.Pdf.PdfPageBox.CropBox));
    }

    /// <summary>The page number a URL fragment such as <c>page=3</c> or <c>#page=3&amp;zoom=50</c> names, from 1; null for none.</summary>
    public static int? PageOfFragment(string? fragment)
    {
        foreach (string part in (fragment ?? "").TrimStart('#').Split('&', ';'))
        {
            int equals = part.IndexOf('=');
            if (equals > 0 && part.AsSpan(0, equals).Trim().Equals("page", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(part.AsSpan(equals + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int page) && page >= 1)
            {
                return page;
            }
        }

        return null;
    }

    /// <summary>Splits a link into what it points at and its fragment, without the <c>#</c>; a data URL keeps any <c>#</c> it holds.</summary>
    public static (string Target, string? Fragment) SplitFragment(string link)
    {
        int hash = link.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? -1 : link.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 ? (link, null) : (link[..hash], link[(hash + 1)..]);
    }

    // Each PDF picture's one-page file, made once however many times a file format writes it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageData, ImageData> SinglePages = [];

    /// <summary>
    /// A PDF picture as a file of its page alone, cropped to its box, for readers that show only a PDF's first page and its
    /// crop box (ODT): the picture itself when it already shows the crop box of the first page.
    /// </summary>
    public static ImageData SinglePage(ImageData image)
    {
        if (!IsPdf(image.ContentType) || (PdfPage(image.ContentType) == 0 && PdfBox(image.ContentType) == Egap.Pdf.PdfPageBox.CropBox))
        {
            return image;
        }

        try
        {
            return SinglePages.GetValue(image, PdfPageDrawer.SinglePage);
        }
        catch (Exception e) when (IsDrawFailure(e))
        {
            return image;
        }
    }

    /// <summary>Whether <paramref name="contentType"/> names Encapsulated PostScript, by any of the types files give it.</summary>
    public static bool IsEps(string contentType) =>
        contentType.ToLowerInvariant() is "application/postscript" or "application/eps" or "application/x-eps" or "image/eps" or "image/x-eps";

    /// <summary>
    /// The warning an EPS picture of <paramref name="document"/> gives: none when its PostScript draws it, else what is shown in
    /// its place; null for any other picture.
    /// </summary>
    public static (LayoutWarningKind Kind, string Message)? Warning(ImageData image, Document document, CancellationToken cancellationToken)
    {
        if (!IsEps(image.ContentType))
        {
            return null;
        }

        EpsPicture picture = EpsPictures.Get(image.Bytes, document, cancellationToken);
        return picture switch
        {
            { Reason: null } => null,
            { Draws: false } => (LayoutWarningKind.PictureNotDrawn, $"An EPS picture is left as an empty box: {picture.Reason}, and it has no preview."),
            { ShowsPreview: true } => (LayoutWarningKind.EpsPictureFallback, $"An EPS picture is drawn by its preview: {picture.Reason}."),
            _ => (LayoutWarningKind.EpsPictureFallback, $"An EPS picture is drawn only as far as its PostScript came: {picture.Reason}, and it has no preview."),
        };
    }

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
        e is NotSupportedException or InvalidDataException or ArgumentException or EgamiException or SvgException or Egap.Pdf.PdfException;

    // Word's EMF and WMF pictures play back through Egami.Metafiles.
    private sealed class MetafileDrawer : IPictureDrawer
    {
        public bool CanDraw(string contentType) => contentType is "image/x-emf" or "image/x-wmf" or "image/emf" or "image/wmf";

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect) => Egami.Metafiles.Metafile.Load(bytes).Draw(canvas, rect);
    }

    /// <summary>
    /// Encapsulated PostScript (<see cref="EpsPictures"/>): its PostScript's drawing, which a PDF export places as a form XObject
    /// with its text and vectors as a PDF picture's page, and any other canvas gets as vectors; else its preview. A file with
    /// neither throws, leaving the box empty.
    /// </summary>
    private sealed class EpsDrawer : IPictureDrawer
    {
        public bool CanDraw(string contentType) => IsEps(contentType);

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect)
        {
            EpsPicture picture = EpsPictures.Get(bytes, Owner ?? Drawing?.Document, PageDrawing.Cancellation);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            if (picture.Page is { } page && canvas is Egap.Pdf.PdfCanvas pdfCanvas && PdfTargets.Of(pdfCanvas) is { } target)
            {
                lock (page)
                {
                    PdfPageDrawer.Place(page, 0, Egap.Pdf.PdfPageBox.CropBox, fields: false, links: false, pdfCanvas, target, rect, "an EPS picture");
                }

                return;
            }

            picture.Draw(canvas, rect);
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
    /// A PDF picture: one of the file's pages as a viewer shows it, cut to the box its media type names. A PDF export places
    /// the page itself, as a form XObject with its text and vectors, unless the export asks for images or its PDF/A part
    /// cannot hold the page; any other canvas gets the page rendered at 2 pixels a point.
    /// </summary>
    private sealed class PdfPageDrawer : IPictureDrawer
    {
        // Each file is opened once, however many pages and sizes draw it; it stays open while a PDF made from it is unsaved.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Egap.Pdf.PdfDocument> Sources = [];

        // What each export placed: forms and images, each written once however often it is drawn.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Egap.Pdf.PdfDocument, Placed> Exports = [];

        // Each file's pages converted to a PDF/A part, by part: the whole file (page -1), else one page; null where they cannot be.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Egap.Pdf.PdfDocument, Dictionary<(Egap.Pdf.PdfAConformance, int), Egap.Pdf.PdfDocument?>> Conformant = [];

        public bool CanDraw(string contentType) => IsPdf(contentType);

        public void Draw(ReadOnlyMemory<byte> bytes, Canvas canvas, RectF rect) => Draw(bytes, "application/pdf", canvas, rect);

        public void Draw(ReadOnlyMemory<byte> bytes, string contentType, Canvas canvas, RectF rect)
        {
            int index = PdfPage(contentType);
            Egap.Pdf.PdfPageBox box = PdfBox(contentType);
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
                    Place(source, index, box, PdfFields(contentType), PdfLinks(contentType), pdfCanvas, target, rect);
                    return;
                }

                int width = (int)Math.Clamp(Math.Ceiling(rect.Width * 2), 1, 8192), height = (int)Math.Clamp(Math.Ceiling(rect.Height * 2), 1, 8192);
                using Raster<Egami.Pixels.Rgba8> page = source.Pages[index].Render(new Egap.Pdf.PdfRenderOptions { FitWidth = width, FitHeight = height, Box = box });
                canvas.DrawImage(page, rect);
            }
        }

        /// <summary>
        /// Places a page in a PDF export: as a form, from a copy converted to the export's PDF/A part when it has one, or as an
        /// image at the export's resolution when it asks for images or the page cannot meet the part (with a warning).
        /// </summary>
        public static void Place(Egap.Pdf.PdfDocument source, int index, Egap.Pdf.PdfPageBox box, bool fields, bool links, Egap.Pdf.PdfCanvas canvas, PdfTargets.Target target, RectF rect, string? kind = null)
        {
            Placed placed = Exports.GetValue(target.Export.Pdf, _ => new Placed());
            double dpi = target.Export.PdfPictureDpi;
            if (target.Export.PdfPictures == Egap.Documents.Pdf.PdfPictureMode.Vector)
            {
                (Egap.Pdf.PdfDocument Document, int Index)? page = target.Export.Conformance == Egap.Pdf.PdfAConformance.None
                    ? (source, index)
                    : ConformantPage(source, index, target.Export.Conformance);
                if (page is { } shown)
                {
                    Egap.Pdf.PdfPage pdfPage = shown.Document.Pages[shown.Index];
                    Egap.Pdf.PdfFormXObject? form;
                    bool withFields = false;
                    lock (placed)
                    {
                        // A page's fields come along once an export, at its first placement; later ones show them as drawn.
                        withFields = fields && pdfPage.Annotations.Any(a => a.Subtype == "Widget") && placed.FieldPages.Add((shown.Document, shown.Index));
                        if (!placed.Forms.TryGetValue((shown.Document, shown.Index, box, !withFields), out form))
                        {
                            form = pdfPage.ToFormXObject(target.Export.Pdf, box, drawFormFields: !withFields);
                            if (target.Export.Tagged)
                            {
                                Untag(form.Stream);
                            }

                            placed.Forms[(shown.Document, shown.Index, box, !withFields)] = form;
                        }
                    }

                    canvas.DrawForm(form, rect);
                    bool withLinks = links && pdfPage.Annotations.Any(a => a.Subtype == "Link");
                    if (withFields || withLinks)
                    {
                        Egap.Pdf.PdfPagePlacement placement = new(pdfPage, canvas.Page, Placement(form, rect, canvas))
                        {
                            FormFields = withFields,
                            Links = withLinks,
                        };
                        lock (placed)
                        {
                            placed.Placements.Add((placement, Drawing ?? target.Export.Document, target.PageIndex));
                        }
                    }

                    return;
                }

                dpi = 300;
                bool first;
                lock (placed)
                {
                    first = placed.Warned.Add((source, index));
                }

                if (first)
                {
                    target.Export.OnWarning?.Invoke(new LayoutWarning(LayoutWarningKind.PdfPictureRasterized,
                        $"{(kind is null ? $"Page {index + 1} of a PDF picture" : char.ToUpperInvariant(kind[0]) + kind[1..])} cannot be placed as it is in {"PDF/A-" + target.Export.Conformance.ToString()[4..]}; it is drawn as an image at 300 dots per inch.",
                        Drawing ?? target.Export.Document, target.PageIndex));
                }
            }

            int width = (int)Math.Clamp(Math.Ceiling(rect.Width * dpi / 72), 1, 8192), height = (int)Math.Clamp(Math.Ceiling(rect.Height * dpi / 72), 1, 8192);
            Raster<Egami.Pixels.Rgba8>? image;
            lock (placed)
            {
                if (!placed.Images.TryGetValue((source, index, box, width, height), out image))
                {
                    // Rendered on white, so the image is opaque and needs no soft mask, which PDF/A-1 does not allow.
                    image = source.Pages[index].Render(new Egap.Pdf.PdfRenderOptions { FitWidth = width, FitHeight = height, Box = box });
                    placed.Images[(source, index, box, width, height)] = image;
                }
            }

            canvas.DrawImage(image, rect);
        }

        /// <summary>
        /// The matrix from the placed page's user space to the target page's: the form's own matrix, then the drawing's
        /// flip and scale into <paramref name="rect"/>, the canvas's transformation and its page matrix.
        /// </summary>
        private static Egap.Pdf.PdfMatrix Placement(Egap.Pdf.PdfFormXObject form, RectF rect, Egap.Pdf.PdfCanvas canvas)
        {
            Egap.Pdf.PdfArray? m = form.Stream.Dictionary.Get<Egap.Pdf.PdfArray>("Matrix");
            Egap.Pdf.PdfMatrix own = m is { Count: 6 }
                ? new(m.GetNumber(0) ?? 1, m.GetNumber(1) ?? 0, m.GetNumber(2) ?? 0, m.GetNumber(3) ?? 1, m.GetNumber(4) ?? 0, m.GetNumber(5) ?? 0)
                : Egap.Pdf.PdfMatrix.Identity;
            double sx = rect.Width / form.Width, sy = rect.Height / form.Height;
            Egap.Pdf.PdfMatrix drawn = new(sx, 0, 0, -sy, rect.X, rect.Y + rect.Height);
            System.Numerics.Matrix3x2 c = canvas.Matrix;
            Egap.Pdf.PdfMatrix local = new(c.M11, c.M12, c.M21, c.M22, c.M31, c.M32);
            return own * drawn * local * canvas.PageMatrix;
        }

        /// <summary>
        /// Adds the form fields and links of the pages an export placed (<see cref="PictureDrawers.AddPlacedAnnotations"/>).
        /// </summary>
        public static void AddPlacedAnnotations(PdfTargets.Export export, bool links, Action<Node, Egap.Pdf.PdfPage, Egap.Pdf.PdfAnnotation>? tag)
        {
            if (!Exports.TryGetValue(export.Pdf, out Placed? placed) || placed.Placements.Count == 0)
            {
                return;
            }

            List<(Egap.Pdf.PdfPagePlacement Placement, Node Node, int PageIndex)> all = [.. placed.Placements
                .Select(p => links ? p : p with { Placement = p.Placement with { Links = false } })
                .Where(p => p.Placement.FormFields || p.Placement.Links)];
            if (all.Count == 0)
            {
                return;
            }

            Dictionary<Egap.Pdf.PdfPage, (int Count, Node Node)> before = new(ReferenceEqualityComparer.Instance);
            foreach ((Egap.Pdf.PdfPagePlacement placement, Node node, _) in all)
            {
                before.TryAdd(placement.Target, (placement.Target.Annotations.Count, node));
            }

            Egap.Pdf.PdfPlacedAnnotationsResult result = export.Pdf.AddPlacedAnnotations(all.Select(p => p.Placement));
            if (result.RenamedFields.Count > 0 && all.FirstOrDefault(p => p.Placement.FormFields) is { Placement: not null } first)
            {
                foreach (Egap.Pdf.PdfFieldRename rename in result.RenamedFields)
                {
                    export.OnWarning?.Invoke(new LayoutWarning(LayoutWarningKind.PdfPictureFieldsRenamed,
                        $"The form field '{rename.Name}' of a PDF picture is renamed '{rename.NewName}': the document already has a field of that name.",
                        first.Node, first.PageIndex));
                }
            }

            if (tag is not null)
            {
                foreach ((Egap.Pdf.PdfPage page, (int count, Node node)) in before)
                {
                    foreach (Egap.Pdf.PdfAnnotation annotation in page.Annotations.Skip(count))
                    {
                        tag(node, page, annotation);
                    }
                }
            }
        }

        /// <summary>
        /// The page as a copy that meets <paramref name="conformance"/>: the whole file converted once, so pages placed from it
        /// still share their fonts, else (when something elsewhere in the file breaks the part) the page alone; null when the
        /// page itself cannot meet the part, such as a PDF/A-1 page with transparency.
        /// </summary>
        private static (Egap.Pdf.PdfDocument Document, int Index)? ConformantPage(Egap.Pdf.PdfDocument source, int index, Egap.Pdf.PdfAConformance conformance)
        {
            Dictionary<(Egap.Pdf.PdfAConformance, int), Egap.Pdf.PdfDocument?> converted = Conformant.GetValue(source, _ => []);
            if (!converted.TryGetValue((conformance, -1), out Egap.Pdf.PdfDocument? whole))
            {
                converted[(conformance, -1)] = whole = Convert(source, null, conformance);
            }

            if (whole is not null)
            {
                return (whole, index);
            }

            if (!converted.TryGetValue((conformance, index), out Egap.Pdf.PdfDocument? single))
            {
                converted[(conformance, index)] = single = Convert(source, [index], conformance);
            }

            return single is null ? null : (single, 0);
        }

        /// <summary>
        /// A new document holding <paramref name="pages"/> of <paramref name="source"/> (all when null), converted to
        /// <paramref name="conformance"/>; null when Egap's PDF/A conversion cannot make them meet it. Only the pages are
        /// kept: the attachments, outline and actions the import brings are dropped, as a placed page shows none of them.
        /// </summary>
        private static Egap.Pdf.PdfDocument? Convert(Egap.Pdf.PdfDocument source, int[]? pages, Egap.Pdf.PdfAConformance conformance)
        {
            Egap.Pdf.PdfDocument carrier = Egap.Pdf.PdfDocument.Create();
            try
            {
                carrier.Pages.Import(source, pages);
                foreach (string key in (string[])["Names", "Outlines", "AF", "OpenAction", "AA", "Dests"])
                {
                    carrier.Catalog.Remove(key);
                }

                if (Egap.Pdf.PdfAConverter.Convert(carrier, conformance).Succeeded)
                {
                    return carrier;
                }
            }
            catch (Egap.Pdf.PdfException)
            {
                // A page that cannot even be copied or checked is drawn as an image.
            }

            carrier.Dispose();
            return null;
        }

        /// <summary>
        /// Takes the source page's own tagging out of a form placed in a tagged PDF, where the whole form is one Figure: marked
        /// content loses its MCID (which pointed into the source's structure tree) and artifacts become plain marked content,
        /// so nothing inside the Figure claims a structure element or an artifact of its own. Layers (<c>/OC</c>) stay. The forms
        /// the form draws, however deep, are treated the same way; one that cannot be decoded is left as it is.
        /// </summary>
        private static void Untag(Egap.Pdf.PdfStream root)
        {
            HashSet<Egap.Pdf.PdfStream> seen = [root];
            Stack<Egap.Pdf.PdfStream> forms = new(seen);
            while (forms.TryPop(out Egap.Pdf.PdfStream? form))
            {
                UntagOne(form);
                if (form.Dictionary.Get<Egap.Pdf.PdfDictionary>("Resources")?.Get<Egap.Pdf.PdfDictionary>("XObject") is { } xobjects)
                {
                    foreach ((Egap.Pdf.PdfName _, Egap.Pdf.PdfObject value) in xobjects.Entries)
                    {
                        if (value.Resolve() is Egap.Pdf.PdfStream inner && inner.Dictionary.GetName("Subtype")?.Value == "Form" && seen.Add(inner))
                        {
                            forms.Push(inner);
                        }
                    }
                }
            }
        }

        private static void UntagOne(Egap.Pdf.PdfStream form)
        {
            form.Dictionary.Remove("StructParent");
            form.Dictionary.Remove("StructParents");
            Egap.Pdf.PdfContent content;
            try
            {
                content = Egap.Pdf.PdfContent.Parse(form.GetDecodedBytes());
            }
            catch (Egap.Pdf.PdfException)
            {
                return;
            }

            bool changed = false;
            for (int i = 0; i < content.Count; i++)
            {
                Egap.Pdf.PdfOperation operation = content[i];
                string? tag = operation.GetName(0)?.Value;
                Egap.Pdf.PdfOperation? plain = operation.Operator switch
                {
                    "BDC" when tag != "OC" => Plain(operation, "BMC", "BDC"),
                    "DP" => Plain(operation, "MP", "DP"),
                    "BMC" or "MP" when tag == "Artifact" => new Egap.Pdf.PdfOperation(operation.Operator, Egap.Pdf.PdfName.Get("Span")),
                    _ => null,
                };
                if (plain is not null)
                {
                    content[i] = plain;
                    changed = true;
                }
            }

            if (changed)
            {
                form.SetDecodedBytes(content.ToBytes());
            }
        }

        /// <summary>
        /// Marked content with its tag kept (an artifact's becoming Span) and its properties kept less the MCID, as
        /// <paramref name="bare"/> when nothing else is left or they are named in the resources.
        /// </summary>
        private static Egap.Pdf.PdfOperation Plain(Egap.Pdf.PdfOperation operation, string bare, string withProperties)
        {
            Egap.Pdf.PdfName tag = operation.GetName(0) is { Value: not "Artifact" } name ? name : Egap.Pdf.PdfName.Get("Span");
            if (operation.Operands.Count > 1 && operation.Operands[1] is Egap.Pdf.PdfDictionary properties && operation.GetName(0)?.Value != "Artifact")
            {
                Egap.Pdf.PdfDictionary kept = properties.Clone();
                kept.Remove("MCID");
                if (kept.Entries.Any())
                {
                    return new Egap.Pdf.PdfOperation(withProperties, tag, kept);
                }
            }

            return new Egap.Pdf.PdfOperation(bare, tag);
        }

        /// <summary>The size page <paramref name="index"/> is shown at by <paramref name="box"/>, in points; throws when there is no such page.</summary>
        public static (double Width, double Height) Size(ReadOnlyMemory<byte> bytes, int index, Egap.Pdf.PdfPageBox box)
        {
            Egap.Pdf.PdfDocument source = Open(bytes);
            lock (source)
            {
                // The page tree is read only now, so what cannot be read in it shows here.
                try
                {
                    if (index >= source.Pages.Count)
                    {
                        throw new InvalidDataException($"The PDF has no page {index + 1}.");
                    }

                    Egap.Pdf.PdfPage page = source.Pages[index];
                    Egap.Pdf.PdfRectangle shown = Shown(page, box);
                    double width = Math.Abs(shown.Width) * page.UserUnit, height = Math.Abs(shown.Height) * page.UserUnit;
                    return page.Rotate % 180 == 0 ? (width, height) : (height, width);
                }
                catch (Egap.Pdf.PdfException e)
                {
                    throw new InvalidDataException("The PDF picture cannot be read: " + e.Message, e);
                }
            }
        }

        /// <summary>The number of pages in the PDF.</summary>
        public static int PageCount(ReadOnlyMemory<byte> bytes)
        {
            Egap.Pdf.PdfDocument source = Open(bytes);
            lock (source)
            {
                try
                {
                    return source.Pages.Count;
                }
                catch (Egap.Pdf.PdfException e)
                {
                    throw new InvalidDataException("The PDF picture cannot be read: " + e.Message, e);
                }
            }
        }

        private static Egap.Pdf.PdfRectangle Shown(Egap.Pdf.PdfPage page, Egap.Pdf.PdfPageBox box) => box switch
        {
            Egap.Pdf.PdfPageBox.MediaBox => page.MediaBox,
            Egap.Pdf.PdfPageBox.BleedBox => page.BleedBox,
            Egap.Pdf.PdfPageBox.TrimBox => page.TrimBox,
            Egap.Pdf.PdfPageBox.ArtBox => page.ArtBox,
            _ => page.CropBox,
        };

        /// <summary>The picture's page alone in a new PDF file, its crop box the picture's box.</summary>
        public static ImageData SinglePage(ImageData image)
        {
            Egap.Pdf.PdfDocument source = Open(image.Bytes);
            int index = PdfPage(image.ContentType);
            Egap.Pdf.PdfPageBox box = PdfBox(image.ContentType);
            lock (source)
            {
                if (index >= source.Pages.Count)
                {
                    throw new InvalidDataException($"The PDF picture has no page {index + 1}.");
                }

                using Egap.Pdf.PdfDocument single = Egap.Pdf.PdfDocument.Create();
                Egap.Pdf.PdfPage page = single.Pages.Import(source, [index])[0];
                page.CropBox = Shown(source.Pages[index], box);
                using MemoryStream stream = new();
                single.Save(stream);
                return new ImageData(stream.ToArray(), PdfContentType(0, Egap.Pdf.PdfPageBox.CropBox, PdfFields(image.ContentType), PdfLinks(image.ContentType)));
            }
        }

        /// <summary>The picture's page as a PNG at 150 dots per inch, at most 8192 pixels a side.</summary>
        public static ImageData Png(ImageData image)
        {
            Egap.Pdf.PdfDocument source = Open(image.Bytes);
            int index = PdfPage(image.ContentType);
            Egap.Pdf.PdfPageBox box = PdfBox(image.ContentType);
            lock (source)
            {
                if (index >= source.Pages.Count)
                {
                    throw new InvalidDataException($"The PDF picture has no page {index + 1}.");
                }

                Egap.Pdf.PdfPage pdfPage = source.Pages[index];
                Egap.Pdf.PdfRectangle shown = Shown(pdfPage, box);
                double side = Math.Max(Math.Abs(shown.Width), Math.Abs(shown.Height)) * pdfPage.UserUnit * 150 / 72;
                using Raster<Egami.Pixels.Rgba8> page = pdfPage.Render(side is > 8192 or not > 0
                    ? new Egap.Pdf.PdfRenderOptions { FitWidth = 8192, FitHeight = 8192, Box = box }
                    : new Egap.Pdf.PdfRenderOptions { Dpi = 150, Box = box });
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

        /// <summary>What one export placed: forms by page and box, images by page, box and pixel size, and the pages it warned of.</summary>
        private sealed class Placed
        {
            public Dictionary<(Egap.Pdf.PdfDocument, int, Egap.Pdf.PdfPageBox, bool), Egap.Pdf.PdfFormXObject> Forms { get; } = [];

            public HashSet<(Egap.Pdf.PdfDocument, int)> FieldPages { get; } = [];

            public List<(Egap.Pdf.PdfPagePlacement Placement, Node Node, int PageIndex)> Placements { get; } = [];

            public Dictionary<(Egap.Pdf.PdfDocument, int, Egap.Pdf.PdfPageBox, int, int), Raster<Egami.Pixels.Rgba8>> Images { get; } = [];

            public HashSet<(Egap.Pdf.PdfDocument, int)> Warned { get; } = [];
        }
    }
}

/// <summary>What a PDF export's page canvases draw into, for drawers that place objects of their own in it.</summary>
internal static class PdfTargets
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Egap.Pdf.PdfPage, Target> Targets = [];

    /// <summary>Notes that <paramref name="page"/> belongs to <paramref name="export"/>, as laid-out page <paramref name="pageIndex"/>.</summary>
    public static void Add(Egap.Pdf.PdfPage page, Export export, int pageIndex) => Targets.AddOrUpdate(page, new Target(export, pageIndex));

    /// <summary>The export <paramref name="canvas"/>'s page belongs to, when an export noted it.</summary>
    public static Target? Of(Egap.Pdf.PdfCanvas canvas) => Targets.TryGetValue(canvas.Page, out Target? target) ? target : null;

    /// <summary>A page of an export: the export, and the 0-based laid-out page it shows.</summary>
    public sealed record Target(Export Export, int PageIndex);

    /// <summary>
    /// One PDF export: the document it writes and the options a drawer needs (its PDF/A part, whether it is tagged, how PDF
    /// pictures go in, whether maps keep their coordinates), with where its warnings go.
    /// </summary>
    public sealed record Export(Egap.Pdf.PdfDocument Pdf, Document Document, Egap.Pdf.PdfAConformance Conformance, bool Tagged,
        Egap.Documents.Pdf.PdfPictureMode PdfPictures, double PdfPictureDpi, Action<LayoutWarning>? OnWarning, bool KeepGeoReference = true);
}
