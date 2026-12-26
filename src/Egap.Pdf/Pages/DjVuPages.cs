using System.Globalization;
using System.Text;

using Egami;
using Egami.Formats.Ccitt;
using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
using Egami.Formats.Jbig2;
using Egami.Metadata;
using Egami.Ocr;
using Egami.Operations;
using Egami.Pixels;

using Egap.Pdf.Images;
using Egap.Pdf.Pages;

using Path = System.IO.Path;

namespace Egap.Pdf;

/// <summary>How a DjVu page's text mask is coded in the PDF, in <see cref="PdfDjVuOptions.MaskCoding"/>.</summary>
public enum PdfDjVuMaskCoding
{
    /// <summary>The smallest coding Egap writes for the mask; today JBIG2.</summary>
    Auto,

    /// <summary>CCITT Group 4 (<c>/CCITTFaxDecode</c>), which every PDF reader decodes.</summary>
    Ccitt,

    /// <summary>JBIG2 (<c>/JBIG2Decode</c>): text as symbols (a shared dictionary where the book has one), other masks as generic regions.</summary>
    Jbig2,
}

/// <summary>How a DjVu book becomes a PDF in <see cref="PdfDocument.FromDjVu(string, PdfDjVuOptions?, CancellationToken)"/>.</summary>
public sealed record PdfDjVuOptions
{
    private readonly int _backgroundQuality = 75;

    /// <summary>Gets the defaults: every page, backgrounds at JPEG quality 75, with the hidden text.</summary>
    public static PdfDjVuOptions Default { get; } = new();

    /// <summary>
    /// Gets the JPEG quality, from 1 to 100, that background images (scanned paper, photos) and colour foregrounds are written
    /// at. Defaults to 75.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 1 and 100.</exception>
    public int BackgroundQuality
    {
        get => _backgroundQuality;
        init => _backgroundQuality = value is >= 1 and <= 100 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The quality must be from 1 to 100.");
    }

    /// <summary>
    /// Gets whether the pages' hidden text (the text layer a DjVu book's OCR left in it) becomes invisible PDF text, so the
    /// PDF can be searched, selected and read aloud. Defaults to true.
    /// </summary>
    public bool Text { get; init; } = true;

    /// <summary>Gets the pages to convert, in the order given; null (the default) for every page.</summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>Gets whether the pages' hyperlinks become link annotations. Defaults to true.</summary>
    public bool Links { get; init; } = true;

    /// <summary>
    /// Gets whether the book's bookmarks become the PDF outline and the pages' titles become page labels. Defaults to true.
    /// </summary>
    public bool Outline { get; init; } = true;

    /// <summary>Gets how the text mask is coded. Defaults to <see cref="PdfDjVuMaskCoding.Auto"/>, which is JBIG2.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a <see cref="PdfDjVuMaskCoding"/>.</exception>
    public PdfDjVuMaskCoding MaskCoding
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a mask coding.");
    }
}

/// <summary>DjVu books as PDF documents.</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// A new document with the pages of a DjVu book (DjVu v3: single-page files, bundled books, and indirect books whose pages
    /// are files beside the index). Each page keeps its size and resolution and stays in layers as DjVu stores it: the
    /// background (paper, photos) as a JPEG at the resolution it is stored at, left out when it is plain white; the text
    /// mask as a CCITT Group 4 stencil painted in its colour, one stencil per colour when the foreground has a few; and a
    /// foreground of many colours as a small JPEG drawn through the mask. A bilevel page is a black stencil alone, a photo
    /// page one JPEG. The book's hidden text becomes invisible text over each page, so the PDF is searchable without OCR,
    /// its title, author and other metadata go into the document information and XMP, and a page's rotation becomes the
    /// page's <c>/Rotate</c>.
    /// </summary>
    /// <param name="path">The DjVu file; for an indirect book, the index file.</param>
    /// <param name="options">How to convert; <see cref="PdfDjVuOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the work between pages.</param>
    /// <example>
    /// <code>
    /// using PdfDocument book = PdfDocument.FromDjVu("book.djvu");
    /// book.Save("book.pdf");
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or the options choose no page.</exception>
    /// <exception cref="Egami.EgamiException">The file is not a DjVu document, a page is damaged, or it passes Egami's safety limits.</exception>
    public static PdfDocument FromDjVu(string path, PdfDjVuOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new DjVuConverter(default, path, options ?? PdfDjVuOptions.Default).Convert(cancellationToken);
    }

    /// <summary>
    /// A new document with the pages of a DjVu book read from a stream, as
    /// <see cref="FromDjVu(string, PdfDjVuOptions?, CancellationToken)"/> makes it. An indirect book needs its index's path.
    /// </summary>
    /// <param name="stream">The DjVu document. It is read to its end and left open.</param>
    /// <param name="options">How to convert; <see cref="PdfDjVuOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the work between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentException">The options choose no page.</exception>
    /// <exception cref="Egami.EgamiException">The data is not a DjVu document, a page is damaged, or it passes Egami's safety limits.</exception>
    public static PdfDocument FromDjVu(Stream stream, PdfDjVuOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return FromDjVu(copy.ToArray(), options, cancellationToken);
    }

    /// <summary>
    /// A new document with the pages of a DjVu book held in memory, as
    /// <see cref="FromDjVu(string, PdfDjVuOptions?, CancellationToken)"/> makes it. An indirect book needs its index's path.
    /// </summary>
    /// <param name="data">The DjVu document's bytes.</param>
    /// <param name="options">How to convert; <see cref="PdfDjVuOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the work between pages.</param>
    /// <exception cref="ArgumentException">The options choose no page.</exception>
    /// <exception cref="Egami.EgamiException">The data is not a DjVu document, a page is damaged, or it passes Egami's safety limits.</exception>
    public static PdfDocument FromDjVu(ReadOnlyMemory<byte> data, PdfDjVuOptions? options = null, CancellationToken cancellationToken = default)
    {
        return new DjVuConverter(data, null, options ?? PdfDjVuOptions.Default).Convert(cancellationToken);
    }

    /// <summary>Writes a DjVu book's pages as layered PDF pages.</summary>
    private sealed class DjVuConverter(ReadOnlyMemory<byte> file, string? path, PdfDjVuOptions options)
    {
        /// <summary>The most colours a foreground is drawn as stencils of; one with more is drawn as an image through the mask.</summary>
        private const int MaxStencilColours = 8;

        /// <summary>How far, in any channel, a foreground pixel may be from the colour of the stencil it is drawn in.</summary>
        private const int ColourTolerance = 40;

        /// <summary>The most palette colours a page's shapes are drawn as one stencil each of; a page with more is drawn from its pixels.</summary>
        private const int MaxShapeColours = 32;

        /// <summary>How deep a book's bookmarks are followed.</summary>
        private const int MaxBookmarkDepth = 64;

        private static readonly EgamiContext Context = EgamiContext.Default.WithDjVu();

        private static readonly string[] LinkSchemes = ["http", "https", "mailto", "ftp"];

        /// <summary>The shape dictionaries shared between pages, as JBIG2 symbols, by the id of the file that holds them.</summary>
        private readonly Dictionary<string, SharedSymbols> dictionaries = [];

        /// <summary>A shared shape dictionary as JBIG2 symbols.</summary>
        private sealed class SharedSymbols
        {
            /// <summary>The dictionary's shapes that have a black pixel, in order.</summary>
            public List<Jbig2Symbol> Symbols { get; } = [];

            /// <summary>For each shape of the dictionary, its place in <see cref="Symbols"/>, or -1 for a shape with no black pixel.</summary>
            public int[] Map { get; init; } = [];

            /// <summary>The globals stream in the document, once a page needed it.</summary>
            public PdfReference? Globals { get; set; }
        }

        public PdfDocument Convert(CancellationToken cancellationToken)
        {
            using DjVuBook book = path is null ? DjVuBook.Open(file, Context) : DjVuBook.Open(path, Context);
            if (book.PageCount == 0)
            {
                throw new Egami.UnsupportedFormatException("The DjVu document has no page.");
            }

            IReadOnlyList<int> pages = (options.Pages ?? PdfPageRange.All).Resolve(book.PageCount);
            if (pages.Count == 0)
            {
                throw new ArgumentException("The options choose no page of the book.");
            }

            PdfDocument pdf = Create();
            try
            {
                // Links and bookmarks name book pages; they wait until every page exists, then point at the ones converted.
                Dictionary<int, int> converted = [];
                List<(PdfPage Page, int Height, double Unit, IReadOnlyList<DjVuLink> Links)> linked = [];
                string?[] titles = new string?[pages.Count];
                for (int n = 0; n < pages.Count; n++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using DjVuPage part = book.ReadPage(pages[n], cancellationToken);
                    PdfPage page = AddPage(pdf, part);
                    converted.TryAdd(pages[n], n);
                    titles[n] = part.Title;
                    if (n == 0)
                    {
                        CopyMetadata(pdf, part.Metadata);
                    }

                    if (options.Links && part.Links.Count > 0)
                    {
                        linked.Add((page, part.Height, Unit(part), part.Links));
                    }
                }

                foreach ((PdfPage page, int height, double unit, IReadOnlyList<DjVuLink> links) in linked)
                {
                    AddLinks(page, height, unit, links, converted);
                }

                if (options.Outline)
                {
                    AddBookmarks(pdf.Outline, book.Bookmarks, converted, 0);
                    AddPageLabels(pdf, titles);
                }

                return pdf;
            }
            catch
            {
                pdf.Dispose();
                throw;
            }
        }

        private Raster Load(int page, DjVuLayer layer)
        {
            DjVuReaderOptions read = new() { Page = page, Layer = layer };
            return path is null ? Raster.Load(file, Context, read) : Raster.Load(path, Context, read);
        }

        /// <summary>The size of a page pixel in points.</summary>
        private static double Unit(DjVuPage part)
        {
            return 72.0 / (part.Resolution > 0 ? part.Resolution : 300);
        }

        private PdfPage AddPage(PdfDocument pdf, DjVuPage part)
        {
            int width = part.Width, height = part.Height;
            double unit = Unit(part);
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, width * unit, height * unit));
            page.Rotate = part.Orientation switch
            {
                ImageOrientation.Rotate90 => 90,
                ImageOrientation.Rotate180 => 180,
                ImageOrientation.Rotate270 => 270,
                _ => 0,
            };

            byte[]? gamma = Gamma(part.Gamma);
            StringBuilder content = new();
            if (part.Background is { } background)
            {
                DrawBackground(page, content, background, width, height, unit, gamma);
            }

            if (part.MaskCoding is not null)
            {
                DrawMask(page, content, part, unit, gamma);
            }

            if (options.Text)
            {
                DrawText(page, content, part.Text, height, unit);
            }

            if (content.Length > 0)
            {
                PageDrawing.Add(page, Encoding.ASCII.GetBytes(content.ToString()), PdfCanvasPlacement.Over);
            }

            return page;
        }

        /// <summary>The page's gamma correction as a table, or null for none, which is a gamma of 2.2 (v' = 255 (v / 255)^(gamma / 2.2)).</summary>
        private static byte[]? Gamma(double gamma)
        {
            if (Math.Abs(gamma - 2.2) < 1e-9)
            {
                return null;
            }

            byte[] table = new byte[256];
            for (int v = 0; v < 256; v++)
            {
                table[v] = (byte)Math.Round(255 * Math.Pow(v / 255.0, gamma / 2.2), MidpointRounding.AwayFromZero);
            }

            return table;
        }

        /// <summary>
        /// The background: nothing when plain white, a filled rectangle when one colour, else the image at the size it is stored
        /// at. A JPEG or JPEG 2000 background goes in as it is; an IW44 one becomes a JPEG at the options' quality.
        /// </summary>
        private void DrawBackground(PdfPage page, StringBuilder content, DjVuLayerImage layer, int width, int height, double unit, byte[]? gamma)
        {
            bool gray = layer.Image is Raster<Gray8>;
            using Raster<Rgb8>? copy = layer.Image is Raster<Rgb8> ? null : layer.Image.As<Rgb8>();
            Raster<Rgb8> stored = copy ?? (Raster<Rgb8>)layer.Image;
            (byte r, byte g, byte b)? flat = FlatColour(stored);
            if (flat is (byte fr, byte fg, byte fb))
            {
                if (gamma is not null)
                {
                    (fr, fg, fb) = (gamma[fr], gamma[fg], gamma[fb]);
                }

                if (fr >= 250 && fg >= 250 && fb >= 250)
                {
                    return;
                }

                content.Append(CultureInfo.InvariantCulture, $"{Colour(fr, fg, fb)} rg 0 0 {Number(width * unit)} {Number(height * unit)} re f\n");
                return;
            }

            PdfStream? image = gamma is null ? Passed(layer) : null;
            if (image is null)
            {
                using Raster<Rgb8>? corrected = gamma is null ? null : Corrected(stored, gamma);
                image = Jpeg(corrected ?? stored, gray);
            }

            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(image)).Value;
            content.Append(CultureInfo.InvariantCulture, $"q {Number(width * unit)} 0 0 {Number(height * unit)} 0 0 cm /{name} Do Q\n");
        }

        /// <summary>A layer that DjVu holds as a JPEG or a JPEG 2000 file, as an image with those bytes; null for any other layer.</summary>
        private static PdfStream? Passed(DjVuLayerImage layer)
        {
            if (layer.Encoded.IsEmpty)
            {
                return null;
            }

            switch (layer.Coding)
            {
                case "JPEG":
                    try
                    {
                        return ImageEncoder.JpegStream(layer.Encoded.Span);
                    }
                    catch (ArgumentException)
                    {
                        return null;
                    }

                case "JPEG 2000":
                    PdfStream stream = new(new PdfDictionary
                    {
                        ["Type"] = PdfName.Get("XObject"),
                        ["Subtype"] = PdfName.Get("Image"),
                        ["Width"] = new PdfInteger(layer.Image.Width),
                        ["Height"] = new PdfInteger(layer.Image.Height),
                        ["ColorSpace"] = PdfName.Get(layer.Image is Raster<Gray8> ? "DeviceGray" : "DeviceRGB"),
                        ["Filter"] = PdfName.Get("JPXDecode"),
                    });
                    stream.SetEncodedBytes(layer.Encoded.Span);
                    return stream;
                default:
                    return null;
            }
        }

        /// <summary>The layer with the page's gamma table applied to every channel.</summary>
        private static Raster<Rgb8> Corrected(Raster<Rgb8> layer, byte[] gamma)
        {
            Raster<Rgb8> result = Raster.Create<Rgb8>(layer.Width, layer.Height);
            for (int y = 0; y < layer.Height; y++)
            {
                Span<Rgb8> source = layer.Row(y);
                Span<Rgb8> target = result.Row(y);
                for (int x = 0; x < source.Length; x++)
                {
                    target[x] = new Rgb8(gamma[source[x].R], gamma[source[x].G], gamma[source[x].B]);
                }
            }

            return result;
        }

        /// <summary>
        /// The text mask. Where the mask is JB2 shapes (or Group 4) and the colours are the palette's or none, each colour is one
        /// stencil coded from the shapes themselves: JBIG2 symbols, so a letter that occurs many times is stored once. Otherwise
        /// the mask is read as pixels and drawn as <see cref="DrawMaskPixels"/> says.
        /// </summary>
        private void DrawMask(PdfPage page, StringBuilder content, DjVuPage part, double unit, byte[]? gamma)
        {
            if (options.MaskCoding != PdfDjVuMaskCoding.Ccitt && part.Foreground is null && DrawShapes(page, content, part, unit, gamma))
            {
                return;
            }

            DrawMaskPixels(page, content, part, unit);
        }

        /// <summary>
        /// Draws the page's blits as one JBIG2 stencil per palette colour (one black stencil without a palette), each cut to the
        /// bounds of its blits. False, with nothing drawn, when the palette has too many colours in use.
        /// </summary>
        private bool DrawShapes(PdfPage page, StringBuilder content, DjVuPage part, double unit, byte[]? gamma)
        {
            IReadOnlyList<Rgb8>? palette = part.Palette is { Count: > 0 } p ? p : null;
            List<(Rgb8 Colour, List<DjVuBlit> Blits)> groups = [];
            if (palette is null)
            {
                groups.Add((new Rgb8(0, 0, 0), [.. part.Blits]));
            }
            else
            {
                // A blit without a colour takes the palette's first. Colours that are painted last are drawn last, as DjVu lets the later blit win.
                Dictionary<int, List<DjVuBlit>> byColour = [];
                Dictionary<int, int> last = [];
                for (int i = 0; i < part.Blits.Count; i++)
                {
                    DjVuBlit blit = part.Blits[i];
                    int colour = blit.Color >= 0 && blit.Color < palette.Count ? blit.Color : 0;
                    if (!byColour.TryGetValue(colour, out List<DjVuBlit>? list))
                    {
                        byColour[colour] = list = [];
                    }

                    list.Add(blit);
                    last[colour] = i;
                }

                if (byColour.Count > MaxShapeColours)
                {
                    return false;
                }

                foreach (int colour in byColour.Keys.OrderBy(c => last[c]))
                {
                    groups.Add((palette[colour], byColour[colour]));
                }
            }

            foreach ((Rgb8 colour, List<DjVuBlit> blits) in groups)
            {
                (byte r, byte g, byte b) = gamma is null ? (colour.R, colour.G, colour.B) : (gamma[colour.R], gamma[colour.G], gamma[colour.B]);
                DrawGroup(page, content, part, blits, (r, g, b), unit);
            }

            return true;
        }

        /// <summary>One colour's blits as a stencil: JBIG2 symbols for JB2 shapes, one bitmap for a Group 4 page.</summary>
        private void DrawGroup(PdfPage page, StringBuilder content, DjVuPage part, List<DjVuBlit> blits, (byte R, byte G, byte B) colour, double unit)
        {
            // The box of the pixels that land on the page.
            long left = long.MaxValue, top = long.MaxValue, right = long.MinValue, bottom = long.MinValue;
            List<DjVuBlit> visible = [];
            foreach (DjVuBlit blit in blits)
            {
                DjVuShape shape = part.ShapeOf(blit);
                if (shape.Width == 0 || shape.Height == 0)
                {
                    continue;
                }

                long x0 = Math.Max(0, blit.X), y0 = Math.Max(0, blit.Y);
                long x1 = Math.Min(part.Width, (long)blit.X + shape.Width), y1 = Math.Min(part.Height, (long)blit.Y + shape.Height);
                if (x1 <= x0 || y1 <= y0)
                {
                    continue;
                }

                (left, top, right, bottom) = (Math.Min(left, x0), Math.Min(top, y0), Math.Max(right, x1), Math.Max(bottom, y1));
                visible.Add(blit);
            }

            if (visible.Count == 0)
            {
                return;
            }

            int w = (int)(right - left), h = (int)(bottom - top), x = (int)left, y = (int)top;
            PdfStream stencil = part.MaskCoding == "MMR" ? Bitmap(part, visible, x, y, w, h) : Symbols(page.Document, part, visible, x, y, w, h);
            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(stencil)).Value;
            content.Append(CultureInfo.InvariantCulture,
                $"q {Colour(colour.R, colour.G, colour.B)} rg {Number(w * unit)} 0 0 {Number(h * unit)} {Number(x * unit)} {Number((part.Height - y - h) * unit)} cm /{name} Do Q\n");
        }

        /// <summary>A Group 4 page's shape drawn into one bitmap, coded as a JBIG2 generic region.</summary>
        private static PdfStream Bitmap(DjVuPage part, List<DjVuBlit> blits, int left, int top, int width, int height)
        {
            int stride = (width + 7) / 8;
            byte[] rows = new byte[stride * height];
            foreach (DjVuBlit blit in blits)
            {
                DjVuShape shape = part.ShapeOf(blit);
                int shapeStride = (shape.Width + 7) / 8;
                ReadOnlySpan<byte> source = shape.Rows.Span;
                for (int sy = 0; sy < shape.Height; sy++)
                {
                    int ty = blit.Y + sy - top;
                    if (ty < 0 || ty >= height)
                    {
                        continue;
                    }

                    for (int sx = 0; sx < shape.Width; sx++)
                    {
                        if ((source[(sy * shapeStride) + (sx >> 3)] & (0x80 >> (sx & 7))) == 0)
                        {
                            continue;
                        }

                        int tx = blit.X + sx - left;
                        if (tx >= 0 && tx < width)
                        {
                            rows[(ty * stride) + (tx >> 3)] |= (byte)(0x80 >> (tx & 7));
                        }
                    }
                }
            }

            return Jbig2Stream(Jbig2Encoder.Encode(rows, width, height), width, height, null);
        }

        /// <summary>
        /// JB2 shapes as JBIG2 symbols drawn at their blits' places: shapes of a dictionary the pages share go in a globals stream
        /// written once, the page's own shapes in the stream itself.
        /// </summary>
        private PdfStream Symbols(PdfDocument document, DjVuPage part, List<DjVuBlit> blits, int left, int top, int width, int height)
        {
            int sharedCount = part.SharedShapes?.Shapes.Count ?? 0;
            SharedSymbols? shared = part.SharedShapes is null ? null : Shared(part.SharedShapes);
            bool usesShared = shared is not null && blits.Any(b => b.Shape < sharedCount && shared.Map[b.Shape] >= 0);
            int baseIndex = usesShared ? shared!.Symbols.Count : 0;

            Jbig2Page page = new(width, height);
            Dictionary<int, int> own = [];
            foreach (DjVuBlit blit in blits)
            {
                int symbol;
                if (blit.Shape < sharedCount)
                {
                    symbol = shared!.Map[blit.Shape];
                    if (symbol < 0)
                    {
                        continue;
                    }
                }
                else
                {
                    if (!own.TryGetValue(blit.Shape, out int at))
                    {
                        DjVuShape shape = part.ShapeOf(blit);
                        at = page.Symbols.Count;
                        page.Symbols.Add(new Jbig2Symbol(shape.Width, shape.Height, shape.Rows));
                        own[blit.Shape] = at;
                    }

                    symbol = baseIndex + at;
                }

                page.Placements.Add(new Jbig2Placement(symbol, blit.X - left, blit.Y - top));
            }

            PdfReference? globals = null;
            if (usesShared)
            {
                globals = shared!.Globals ??= document.Objects.Add(GlobalsStream(shared.Symbols));
            }

            return Jbig2Stream(Jbig2Encoder.Encode(page, usesShared ? shared!.Symbols : null), width, height, globals);
        }

        /// <summary>The JBIG2 symbols of a shared dictionary, made once for the book.</summary>
        private SharedSymbols Shared(DjVuSharedShapes dictionary)
        {
            if (!dictionaries.TryGetValue(dictionary.Id, out SharedSymbols? symbols))
            {
                int[] map = new int[dictionary.Shapes.Count];
                symbols = new SharedSymbols { Map = map };
                for (int i = 0; i < map.Length; i++)
                {
                    DjVuShape shape = dictionary.Shapes[i];
                    map[i] = shape.Width > 0 && shape.Height > 0 ? symbols.Symbols.Count : -1;
                    if (map[i] >= 0)
                    {
                        symbols.Symbols.Add(new Jbig2Symbol(shape.Width, shape.Height, shape.Rows));
                    }
                }

                dictionaries[dictionary.Id] = symbols;
            }

            return symbols;
        }

        /// <summary>A JBIG2Globals stream: the shared symbols as one dictionary.</summary>
        private static PdfStream GlobalsStream(IReadOnlyList<Jbig2Symbol> symbols)
        {
            PdfStream stream = new(new PdfDictionary());
            stream.SetEncodedBytes(Jbig2Encoder.EncodeGlobals(symbols));
            return stream;
        }

        /// <summary>A JBIG2 stencil: an image mask whose set bits paint, with the globals it needs.</summary>
        private static PdfStream Jbig2Stream(byte[] coded, int width, int height, PdfReference? globals)
        {
            PdfStream stream = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(width),
                ["Height"] = new PdfInteger(height),
                ["ImageMask"] = PdfBoolean.True,
                ["BitsPerComponent"] = new PdfInteger(1),
                ["Filter"] = PdfName.Get("JBIG2Decode"),
            });
            if (globals is not null)
            {
                stream.Dictionary["DecodeParms"] = new PdfDictionary { ["JBIG2Globals"] = globals };
            }

            stream.SetEncodedBytes(coded);
            return stream;
        }

        /// <summary>
        /// The mask read as pixels, which a foreground of its own colours or a Group 4 request needs: a black stencil without a
        /// foreground; one stencil per colour for a foreground of a few; else the foreground as a small JPEG with the mask as its
        /// <c>/Mask</c>.
        /// </summary>
        private void DrawMaskPixels(PdfPage page, StringBuilder content, DjVuPage part, double unit)
        {
            int index = part.Index;
            using Raster mask = Load(index, DjVuLayer.Mask);
            int width = mask.Width, height = mask.Height;
            bool coloured = part.Foreground is not null || part.Palette is not null;
            bool jbig2 = options.MaskCoding != PdfDjVuMaskCoding.Ccitt;

            // ink holds, for each pixel, 0 where the mask is white, else 1 and, once the colours are known, its colour's number.
            byte[] ink = new byte[width * height];
            Raster<Gray8>? gray = mask as Raster<Gray8>;
            using Raster<Gray8>? converted = gray is null ? mask.As<Gray8>() : null;
            gray ??= converted!;
            for (int y = 0; y < height; y++)
            {
                Span<Gray8> row = gray.Row(y);
                Span<byte> target = ink.AsSpan(y * width, width);
                for (int x = 0; x < width; x++)
                {
                    target[x] = row[x].L < 128 ? (byte)1 : (byte)0;
                }
            }

            if (!coloured)
            {
                DrawStencil(page, content, ink, width, height, 1, (0, 0, 0), unit, jbig2);
                return;
            }

            using Raster loaded = Load(index, DjVuLayer.Foreground);
            Raster<Rgb8>? rgb = loaded as Raster<Rgb8>;
            using Raster<Rgb8>? copy = rgb is null ? loaded.As<Rgb8>() : null;
            Raster<Rgb8> foreground = rgb ?? copy!;
            List<(int R, int G, int B)>? colours = StencilColours(ink, foreground, part.Palette is not null);
            if (colours is { Count: > MaxStencilColours })
            {
                // A palette of many colours in use: the foreground exactly, as an indexed image drawn through the mask.
                byte[] samples = new byte[ink.Length];
                for (int i = 0; i < ink.Length; i++)
                {
                    samples[i] = ink[i] == 0 ? (byte)0 : (byte)(ink[i] - 1);
                }

                byte[] lookup = new byte[colours.Count * 3];
                for (int i = 0; i < colours.Count; i++)
                {
                    (lookup[i * 3], lookup[(i * 3) + 1], lookup[(i * 3) + 2]) = ((byte)colours[i].R, (byte)colours[i].G, (byte)colours[i].B);
                }

                PdfArray space = [PdfName.Get("Indexed"), PdfName.Get("DeviceRGB"), new PdfInteger(colours.Count - 1), PdfString.FromBytes(lookup, hex: true)];
                PdfStream indexed = ImageEncoder.ImageStream(samples, width, height, 1, space, 8);
                DrawThroughMask(page, content, indexed, ink, width, height, unit, jbig2);
                return;
            }

            if (colours is not null)
            {
                for (int i = 0; i < colours.Count; i++)
                {
                    (int r, int g, int b) = colours[i];
                    DrawStencil(page, content, ink, width, height, (byte)(i + 1), ((byte)r, (byte)g, (byte)b), unit, jbig2);
                }

                return;
            }

            // Many colours: the foreground at the size it is stored at (or a twelfth of the page), averaged over the mask's
            // pixels only so the paper does not pale it, drawn through the full mask.
            int step = part.Foreground is { Subsampling: > 0 } stored ? stored.Subsampling : 12;
            using Raster<Rgb8> small = MaskedAverage(ink, foreground, step);
            DrawThroughMask(page, content, Jpeg(small, gray: false), ink, width, height, unit, jbig2);
        }

        /// <summary>Draws an image over the whole page with the mask (every nonzero <paramref name="ink"/>) as its <c>/Mask</c>.</summary>
        private static void DrawThroughMask(PdfPage page, StringBuilder content, PdfStream image, byte[] ink, int width, int height, double unit, bool jbig2)
        {
            for (int i = 0; i < ink.Length; i++)
            {
                ink[i] = ink[i] == 0 ? (byte)0 : (byte)1;
            }

            image.Dictionary["Mask"] = page.Document.Objects.Add(Stencil(ink, width, 0, 0, width, height, 1, jbig2));
            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(image)).Value;
            content.Append(CultureInfo.InvariantCulture, $"q {Number(width * unit)} 0 0 {Number(height * unit)} 0 0 cm /{name} Do Q\n");
        }

        /// <summary>Draws the pixels of one colour number as a stencil in that colour, cut to their bounds.</summary>
        private static void DrawStencil(PdfPage page, StringBuilder content, byte[] ink, int width, int height, byte number, (byte R, byte G, byte B) colour, double unit, bool jbig2)
        {
            int left = width, top = -1, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> row = ink.AsSpan(y * width, width);
                int first = row.IndexOf(number);
                if (first < 0)
                {
                    continue;
                }

                top = top < 0 ? y : top;
                bottom = y;
                left = Math.Min(left, first);
                right = Math.Max(right, row.LastIndexOf(number));
            }

            if (top < 0)
            {
                return;
            }

            int w = right - left + 1, h = bottom - top + 1;
            PdfStream stencil = Stencil(ink, width, left, top, w, h, number, jbig2);
            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(stencil)).Value;
            content.Append(CultureInfo.InvariantCulture,
                $"q {Colour(colour.R, colour.G, colour.B)} rg {Number(w * unit)} 0 0 {Number(h * unit)} {Number(left * unit)} {Number((height - bottom - 1) * unit)} cm /{name} Do Q\n");
        }

        /// <summary>An image mask of the pixels of one colour number in a rectangle: a JBIG2 generic region, or CCITT G4 where such a pixel is a 0 sample, which paints.</summary>
        private static PdfStream Stencil(byte[] ink, int stride, int left, int top, int width, int height, byte number, bool jbig2)
        {
            int rowBytes = (width + 7) / 8;
            byte[] rows = new byte[rowBytes * height];
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> source = ink.AsSpan(((top + y) * stride) + left, width);
                Span<byte> target = rows.AsSpan(y * rowBytes, rowBytes);
                int x = source.IndexOf(number);
                while (x >= 0)
                {
                    // A run of the colour, set a byte at a time where it can be.
                    int end = source[x..].IndexOfAnyExcept(number);
                    end = end < 0 ? width : x + end;
                    for (; x < end && (x & 7) != 0; x++)
                    {
                        target[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }

                    for (; x + 8 <= end; x += 8)
                    {
                        target[x >> 3] = 0xFF;
                    }

                    for (; x < end; x++)
                    {
                        target[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }

                    int next = end < width ? source[end..].IndexOf(number) : -1;
                    x = next < 0 ? -1 : end + next;
                }
            }

            if (jbig2)
            {
                return Jbig2Stream(Jbig2Encoder.Encode(rows, width, height), width, height, null);
            }

            // CCITT's samples: the colour is 0, the rest, and the padding, 1.
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = (byte)~rows[i];
            }

            byte[] coded = CcittFax.Encode(rows, new CcittFaxParameters { K = -1, Columns = width, Rows = height });
            PdfStream stream = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(width),
                ["Height"] = new PdfInteger(height),
                ["ImageMask"] = PdfBoolean.True,
                ["BitsPerComponent"] = new PdfInteger(1),
                ["Filter"] = PdfName.Get("CCITTFaxDecode"),
                ["DecodeParms"] = new PdfDictionary
                {
                    ["K"] = new PdfInteger(-1),
                    ["Columns"] = new PdfInteger(width),
                    ["Rows"] = new PdfInteger(height),
                },
            });
            stream.SetEncodedBytes(coded);
            return stream;
        }

        /// <summary>
        /// The colours the mask's pixels are drawn in, with each mask pixel's colour number set in <paramref name="ink"/>: the
        /// exact colours when the foreground has at most <see cref="MaxStencilColours"/>, or a palette's up to 255; else at
        /// most <see cref="MaxStencilColours"/> colours each within <see cref="ColourTolerance"/> of the pixels they stand
        /// for; null for a foreground of more.
        /// </summary>
        private static List<(int R, int G, int B)>? StencilColours(byte[] ink, Raster<Rgb8> foreground, bool palette)
        {
            int width = foreground.Width, height = foreground.Height;
            Dictionary<int, long> counts = [];
            int last = -1;
            long run = 0;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> mask = ink.AsSpan(y * width, width);
                Span<Rgb8> colour = foreground.Row(y);
                for (int x = 0; x < width; x++)
                {
                    if (mask[x] != 0)
                    {
                        Rgb8 c = colour[x];
                        int key = (c.R << 16) | (c.G << 8) | c.B;
                        if (key != last)
                        {
                            if (run > 0)
                            {
                                counts[last] = counts.GetValueOrDefault(last) + run;
                            }

                            (last, run) = (key, 0);
                        }

                        run++;
                    }
                }
            }

            if (run > 0)
            {
                counts[last] = counts.GetValueOrDefault(last) + run;
            }

            List<(int R, int G, int B)> colours;
            if (counts.Count <= MaxStencilColours || (palette && counts.Count <= 255))
            {
                colours = [.. counts.Keys.Order().Select(k => (k >> 16, (k >> 8) & 0xFF, k & 0xFF))];
            }
            else
            {
                // Grouped greedily, the commonest colours first; each group's colour is its pixels' mean.
                List<(int R, int G, int B)> centres = [];
                List<(double R, double G, double B, long N)> sums = [];
                foreach ((int key, long n) in counts.OrderByDescending(e => e.Value).ThenBy(e => e.Key))
                {
                    (int r, int g, int b) = (key >> 16, (key >> 8) & 0xFF, key & 0xFF);
                    int found = centres.FindIndex(c => Math.Max(Math.Abs(c.R - r), Math.Max(Math.Abs(c.G - g), Math.Abs(c.B - b))) <= ColourTolerance);
                    if (found < 0)
                    {
                        if (centres.Count == MaxStencilColours)
                        {
                            return null;
                        }

                        centres.Add((r, g, b));
                        sums.Add((0, 0, 0, 0));
                        found = centres.Count - 1;
                    }

                    (double sr, double sg, double sb, long sn) = sums[found];
                    sums[found] = (sr + (r * n), sg + (g * n), sb + (b * n), sn + n);
                }

                colours = [.. sums.Select(s => ((int)Math.Round(s.R / s.N), (int)Math.Round(s.G / s.N), (int)Math.Round(s.B / s.N)))];
            }

            // Each mask pixel takes the number of the colour nearest its own.
            Dictionary<int, byte> numbers = [];
            last = -1;
            byte lastNumber = 0;
            for (int y = 0; y < height; y++)
            {
                Span<byte> mask = ink.AsSpan(y * width, width);
                Span<Rgb8> colour = foreground.Row(y);
                for (int x = 0; x < width; x++)
                {
                    if (mask[x] != 0)
                    {
                        Rgb8 c = colour[x];
                        int key = (c.R << 16) | (c.G << 8) | c.B;
                        if (key != last)
                        {
                            if (!numbers.TryGetValue(key, out lastNumber))
                            {
                                lastNumber = (byte)(Nearest(c, colours) + 1);
                                numbers[key] = lastNumber;
                            }

                            last = key;
                        }

                        mask[x] = lastNumber;
                    }
                }
            }

            return colours;
        }

        /// <summary>The index of the colour nearest a pixel's, by the largest difference in any channel.</summary>
        private static int Nearest(Rgb8 pixel, List<(int R, int G, int B)> colours)
        {
            int best = 0, distance = int.MaxValue;
            for (int i = 0; i < colours.Count; i++)
            {
                (int r, int g, int b) = colours[i];
                int d = Math.Max(Math.Abs(r - pixel.R), Math.Max(Math.Abs(g - pixel.G), Math.Abs(b - pixel.B)));
                if (d < distance)
                {
                    (best, distance) = (i, d);
                }
            }

            return best;
        }

        /// <summary>The foreground shrunk by <paramref name="step"/>, each pixel the mean of the mask's pixels in its cell, or of all its mask pixels' mean where it has none.</summary>
        private static Raster<Rgb8> MaskedAverage(byte[] ink, Raster<Rgb8> foreground, int step)
        {
            int width = foreground.Width, height = foreground.Height;
            int w = (width + step - 1) / step, h = (height + step - 1) / step;
            long[] sums = new long[w * h * 4];
            long tr = 0, tg = 0, tb = 0, tn = 0;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> mask = ink.AsSpan(y * width, width);
                Span<Rgb8> colour = foreground.Row(y);
                int cellRow = y / step * w;
                for (int x = 0; x < width; x++)
                {
                    if (mask[x] != 0)
                    {
                        int i = (cellRow + (x / step)) * 4;
                        Rgb8 c = colour[x];
                        sums[i] += c.R;
                        sums[i + 1] += c.G;
                        sums[i + 2] += c.B;
                        sums[i + 3]++;
                        (tr, tg, tb, tn) = (tr + c.R, tg + c.G, tb + c.B, tn + 1);
                    }
                }
            }

            Rgb8 mean = tn > 0 ? new Rgb8((byte)(tr / tn), (byte)(tg / tn), (byte)(tb / tn)) : default;
            Raster<Rgb8> small = Raster.Create<Rgb8>(w, h);
            for (int y = 0; y < h; y++)
            {
                Span<Rgb8> row = small.Row(y);
                for (int x = 0; x < w; x++)
                {
                    int i = ((y * w) + x) * 4;
                    long n = sums[i + 3];
                    row[x] = n > 0 ? new Rgb8((byte)(sums[i] / n), (byte)(sums[i + 1] / n), (byte)(sums[i + 2] / n)) : mean;
                }
            }

            return small;
        }

        /// <summary>A layer as a JPEG image XObject at the options' quality, gray when the layer was.</summary>
        private PdfStream Jpeg(Raster<Rgb8> layer, bool gray)
        {
            using MemoryStream jpeg = new();
            Egami.Formats.Jpeg.JpegWriterOptions writer = new() { Quality = options.BackgroundQuality, OptimizeHuffman = true };
            if (gray)
            {
                using Raster<Gray8> g = layer.As<Gray8>();
                g.Save(jpeg, Egami.Formats.Jpeg.JpegFormat.Info, writer);
            }
            else
            {
                layer.Save(jpeg, Egami.Formats.Jpeg.JpegFormat.Info, writer);
            }

            return ImageEncoder.JpegStream(jpeg.GetBuffer().AsSpan(0, (int)jpeg.Length), layer.Width, layer.Height, gray);
        }

        /// <summary>The colour of a raster whose every pixel is within 2 of the first in each channel, or null.</summary>
        private static (byte R, byte G, byte B)? FlatColour(Raster<Rgb8> raster)
        {
            Rgb8 first = raster.Row(0)[0];
            for (int y = 0; y < raster.Height; y++)
            {
                foreach (Rgb8 p in raster.Row(y))
                {
                    if (Math.Abs(p.R - first.R) > 2 || Math.Abs(p.G - first.G) > 2 || Math.Abs(p.B - first.B) > 2)
                    {
                        return null;
                    }
                }
            }

            return (first.R, first.G, first.B);
        }

        /// <summary>The page's hidden text as invisible text, a line at a time.</summary>
        private static void DrawText(PdfPage page, StringBuilder content, OcrResult result, int height, double unit)
        {
            List<IReadOnlyList<(string, double, double, double, double)>> lines = [];
            foreach (OcrLine line in result.Lines)
            {
                List<(string, double, double, double, double)> words = [];
                foreach (OcrWord word in line.Words)
                {
                    string text = word.Text.Trim();
                    Rect box = word.Box.Bounds;
                    if (text.Length > 0 && box.Width > 0 && box.Height > 0)
                    {
                        words.Add((text, box.X * unit, (height - box.Bottom) * unit, box.Width * unit, box.Height * unit));
                    }
                }

                lines.Add(words);
            }

            if (lines.All(l => l.Count == 0))
            {
                return;
            }

            Ocr.GlyphlessFont glyphs = Ocr.GlyphlessFont.For(page.Document);
            string font = PageDrawing.AddResource(page, PdfName.Get("Font"), glyphs.Reference).Value;
            content.Append("BT 3 Tr\n");
            PdfOcrLayer.WriteLevelLines(content, font, glyphs, lines);
            glyphs.Save();
            content.Append("ET\n");
        }

        /// <summary>The page's hyperlinks as link annotations: web and mail links, and links to pages that were converted.</summary>
        private static void AddLinks(PdfPage page, int height, double unit, IReadOnlyList<DjVuLink> links, Dictionary<int, int> converted)
        {
            foreach (DjVuLink link in links)
            {
                Rect bounds = link.Bounds;
                if (bounds.Width <= 0 || bounds.Height <= 0 || link.Url.Length == 0)
                {
                    continue;
                }

                PdfRectangle area = new(bounds.X * unit, (height - bounds.Bottom) * unit, bounds.Right * unit, (height - bounds.Y) * unit);
                if (link.Url[0] == '#')
                {
                    if (link.Page is int target && converted.TryGetValue(target, out int pdfIndex))
                    {
                        page.Annotations.Add(new PdfLinkAnnotation(area, PdfDestination.ToPageIndex(pdfIndex)));
                    }
                }
                else if (WebAddress(link.Url) is string uri)
                {
                    page.Annotations.Add(new PdfLinkAnnotation(area, new PdfUriAction(uri)));
                }
            }
        }

        /// <summary>The address if it is a web, mail or file transfer one; a DjVu file's links never run scripts or open local files.</summary>
        private static string? WebAddress(string url)
        {
            return Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) && LinkSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase) ? uri.OriginalString : null;
        }

        /// <summary>The book's bookmarks as the outline, each going to its page when that page was converted.</summary>
        private static void AddBookmarks(PdfOutlineNode parent, IReadOnlyList<DjVuBookmark> bookmarks, Dictionary<int, int> converted, int depth)
        {
            if (depth >= MaxBookmarkDepth)
            {
                return;
            }

            foreach (DjVuBookmark bookmark in bookmarks)
            {
                PdfDestination? destination = bookmark.Page is int page && converted.TryGetValue(page, out int pdfIndex) ? PdfDestination.ToPageIndex(pdfIndex) : null;
                PdfOutlineItem item = parent.Add(bookmark.Title, destination);
                if (destination is null && bookmark.Page is null && WebAddress(bookmark.Url) is string uri)
                {
                    item.Action = new PdfUriAction(uri);
                }

                AddBookmarks(item, bookmark.Children, converted, depth + 1);
            }
        }

        /// <summary>The titles the directory gives the pages as page labels; a page without one keeps its number.</summary>
        private static void AddPageLabels(PdfDocument pdf, string?[] titles)
        {
            if (titles.All(string.IsNullOrEmpty))
            {
                return;
            }

            for (int i = 0; i < titles.Length; i++)
            {
                pdf.Pages.SetLabelRange(string.IsNullOrEmpty(titles[i])
                    ? new PdfPageLabelRange(i, PdfPageLabelStyle.Arabic, Start: i + 1)
                    : new PdfPageLabelRange(i, PdfPageLabelStyle.None, titles[i]));
            }
        }

        /// <summary>The book's metadata annotation (title, author and the rest) as the document's information and XMP.</summary>
        private static void CopyMetadata(PdfDocument pdf, IReadOnlyList<KeyValuePair<string, string>> metadata)
        {
            if (metadata.Count == 0)
            {
                return;
            }

            PdfMetadata target = pdf.Metadata;
            target.CreateXmp();
            foreach ((string key, string value) in metadata)
            {
                switch (key.ToUpperInvariant())
                {
                    case "TITLE":
                        target.Title = value;
                        break;
                    case "AUTHOR":
                        target.Author = value;
                        break;
                    case "SUBJECT":
                        target.Subject = value;
                        break;
                    case "KEYWORDS":
                        target.Keywords = value;
                        break;
                    case "CREATOR":
                        target.Creator = value;
                        break;
                    case "CREATIONDATE" when DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date):
                        target.CreationDate = date;
                        break;
                }
            }
        }

        private static string Colour(byte r, byte g, byte b)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Number(r / 255.0)} {Number(g / 255.0)} {Number(b / 255.0)}");
        }

        private static string Number(double value)
        {
            return Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
