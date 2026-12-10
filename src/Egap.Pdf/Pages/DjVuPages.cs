using System.Globalization;
using System.Text;

using Egami;
using Egami.Formats.Ccitt;
using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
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
    /// <summary>The smallest coding Egap writes for the mask; today CCITT Group 4.</summary>
    Auto,

    /// <summary>CCITT Group 4 (<c>/CCITTFaxDecode</c>), which every PDF reader decodes.</summary>
    Ccitt,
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

    /// <summary>Gets how the text mask is coded. Defaults to <see cref="PdfDjVuMaskCoding.Auto"/>.</summary>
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
        byte[] file = File.ReadAllBytes(path);
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return new DjVuConverter(file, path, folder, options ?? PdfDjVuOptions.Default).Convert(cancellationToken);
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
        return new DjVuConverter(data, null, null, options ?? PdfDjVuOptions.Default).Convert(cancellationToken);
    }

    /// <summary>Writes a DjVu book's pages as layered PDF pages.</summary>
    private sealed class DjVuConverter(ReadOnlyMemory<byte> file, string? path, string? folder, PdfDjVuOptions options)
    {
        /// <summary>The most colours a foreground is drawn as stencils of; one with more is drawn as an image through the mask.</summary>
        private const int MaxStencilColours = 8;

        /// <summary>How far, in any channel, a foreground pixel may be from the colour of the stencil it is drawn in.</summary>
        private const int ColourTolerance = 40;

        private static readonly EgamiContext Context = EgamiContext.Default.WithDjVu();

        public PdfDocument Convert(CancellationToken cancellationToken)
        {
            int count = (path is null ? Raster.Probe(file, Context) : Raster.Probe(path, Context)).ImageCount ?? 1;
            IReadOnlyList<int> pages = (options.Pages ?? PdfPageRange.All).Resolve(count);
            if (pages.Count == 0)
            {
                throw new ArgumentException("The options choose no page of the book.");
            }

            IReadOnlyList<OcrResult>? text = null;
            if (options.Text)
            {
                text = path is null ? DjVuFormat.ReadText(file, Context) : DjVuFormat.ReadText(path, Context);
            }

            PdfDocument pdf = Create();
            try
            {
                bool first = true;
                foreach (int index in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RasterMetadata metadata = AddPage(pdf, index, text is not null && index < text.Count ? text[index] : null);
                    if (first)
                    {
                        CopyMetadata(pdf, metadata);
                        first = false;
                    }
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

        /// <summary>An indirect book's page file, by its id, from beside the index; null for a name that leaves the folder.</summary>
        private byte[]? Component(string id)
        {
            if (folder is null || id.Length == 0 || Path.GetFileName(id) != id)
            {
                return null;
            }

            string full = Path.Combine(folder, id);
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }

        /// <summary>Adds the page and returns its metadata, which holds the book's when the page has none of its own.</summary>
        private RasterMetadata AddPage(PdfDocument pdf, int index, OcrResult? text)
        {
            using Raster mask = Load(index, DjVuLayer.Mask);
            RasterMetadata metadata = mask.Metadata;
            DjVuDetails details = metadata.FormatDetails as DjVuDetails ?? new DjVuDetails();
            int width = mask.Width, height = mask.Height;
            double dpi = metadata.Resolution is { Unit: not ResolutionUnit.None } r && r.ToPerInch() is { X: > 0 } perInch ? perInch.X : 300;
            double unit = 72 / dpi;
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, width * unit, height * unit));
            page.Rotate = metadata.Exif?.Orientation switch
            {
                ImageOrientation.Rotate90 => 90,
                ImageOrientation.Rotate180 => 180,
                ImageOrientation.Rotate270 => 270,
                _ => 0,
            };

            // A layer's details describe that layer alone, so which layers the page has comes from its chunks, or, where they
            // cannot be read, from the whole page's details.
            DjVuChunks.Layers layers = DjVuChunks.Read(file.Span, index, details.PageId, Component);
            if (!layers.Found)
            {
                using Raster whole = Load(index, DjVuLayer.Page);
                DjVuDetails all = whole.Metadata.FormatDetails as DjVuDetails ?? new DjVuDetails();
                layers = layers with { Mask = all.Mask is not null, Background = all.Background is not null, Foreground = all.Foreground is not null };
            }

            StringBuilder content = new();
            if (layers.Background)
            {
                DrawBackground(page, content, index, width, height, unit, layers);
            }

            if (layers.Mask)
            {
                DrawMask(page, content, index, mask, layers.Foreground, unit, layers);
            }


            if (text is not null)
            {
                DrawText(page, content, text, height, unit);
            }

            if (content.Length > 0)
            {
                PageDrawing.Add(page, Encoding.ASCII.GetBytes(content.ToString()), PdfCanvasPlacement.Over);
            }

            return metadata;
        }

        /// <summary>The background: nothing when plain white, a filled rectangle when one colour, else a JPEG at its stored size.</summary>
        private void DrawBackground(PdfPage page, StringBuilder content, int index, int width, int height, double unit, DjVuChunks.Layers layers)
        {
            using Raster loaded = Load(index, DjVuLayer.Background);
            using Raster<Rgb8>? copy = loaded is Raster<Rgb8> ? null : loaded.As<Rgb8>();
            Raster<Rgb8> background = copy ?? (Raster<Rgb8>)loaded;
            (byte r, byte g, byte b)? flat = FlatColour(background);
            if (flat is ( >= 250, >= 250, >= 250))
            {
                return;
            }

            if (flat is (byte fr, byte fg, byte fb))
            {
                content.Append(CultureInfo.InvariantCulture, $"{Colour(fr, fg, fb)} rg 0 0 {Number(width * unit)} {Number(height * unit)} re f\n");
                return;
            }

            (int w, int h) = layers.BackgroundWidth > 0 && layers.BackgroundWidth <= width && layers.BackgroundHeight <= height
                ? (layers.BackgroundWidth, layers.BackgroundHeight)
                : (width, height);
            PdfStream jpeg;
            if (w == width && h == height)
            {
                jpeg = Jpeg(background, loaded is Raster<Gray8>);
            }
            else
            {
                using Raster<Rgb8> small = Shrink(background, w, h);
                jpeg = Jpeg(small, loaded is Raster<Gray8>);
            }

            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(jpeg)).Value;
            content.Append(CultureInfo.InvariantCulture, $"q {Number(width * unit)} 0 0 {Number(height * unit)} 0 0 cm /{name} Do Q\n");
        }

        /// <summary>
        /// The mask: a black stencil without a foreground; one stencil per colour for a foreground of a few; else the foreground
        /// as a small JPEG with the mask as its <c>/Mask</c>.
        /// </summary>
        private void DrawMask(PdfPage page, StringBuilder content, int index, Raster mask, bool coloured, double unit, DjVuChunks.Layers layers)
        {
            int width = mask.Width, height = mask.Height;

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
                DrawStencil(page, content, ink, width, height, 1, (0, 0, 0), unit);
                return;
            }

            using Raster loaded = Load(index, DjVuLayer.Foreground);
            Raster<Rgb8>? rgb = loaded as Raster<Rgb8>;
            using Raster<Rgb8>? copy = rgb is null ? loaded.As<Rgb8>() : null;
            Raster<Rgb8> foreground = rgb ?? copy!;
            List<(int R, int G, int B)>? colours = StencilColours(ink, foreground, layers.PaletteColors > 0);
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
                DrawThroughMask(page, content, indexed, ink, width, height, unit);
                return;
            }

            if (colours is not null)
            {
                for (int i = 0; i < colours.Count; i++)
                {
                    (int r, int g, int b) = colours[i];
                    DrawStencil(page, content, ink, width, height, (byte)(i + 1), ((byte)r, (byte)g, (byte)b), unit);
                }

                return;
            }

            // Many colours: the foreground at the size it is stored at (or a twelfth of the page), averaged over the mask's
            // pixels only so the paper does not pale it, drawn through the full mask.
            int step = layers.ForegroundWidth > 0 ? Math.Max(1, (int)Math.Round((double)width / layers.ForegroundWidth)) : 12;
            using Raster<Rgb8> small = MaskedAverage(ink, foreground, step);
            DrawThroughMask(page, content, Jpeg(small, gray: false), ink, width, height, unit);
        }

        /// <summary>Draws an image over the whole page with the mask (every nonzero <paramref name="ink"/>) as its <c>/Mask</c>.</summary>
        private static void DrawThroughMask(PdfPage page, StringBuilder content, PdfStream image, byte[] ink, int width, int height, double unit)
        {
            for (int i = 0; i < ink.Length; i++)
            {
                ink[i] = ink[i] == 0 ? (byte)0 : (byte)1;
            }

            image.Dictionary["Mask"] = page.Document.Objects.Add(Stencil(ink, width, 0, 0, width, height, 1));
            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(image)).Value;
            content.Append(CultureInfo.InvariantCulture, $"q {Number(width * unit)} 0 0 {Number(height * unit)} 0 0 cm /{name} Do Q\n");
        }

        /// <summary>Draws the pixels of one colour number as a G4 stencil in that colour, cut to their bounds.</summary>
        private static void DrawStencil(PdfPage page, StringBuilder content, byte[] ink, int width, int height, byte number, (byte R, byte G, byte B) colour, double unit)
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
            PdfStream stencil = Stencil(ink, width, left, top, w, h, number);
            string name = PageDrawing.AddResource(page, PdfName.Get("XObject"), page.Document.Objects.Add(stencil)).Value;
            content.Append(CultureInfo.InvariantCulture,
                $"q {Colour(colour.R, colour.G, colour.B)} rg {Number(w * unit)} 0 0 {Number(h * unit)} {Number(left * unit)} {Number((height - bottom - 1) * unit)} cm /{name} Do Q\n");
        }

        /// <summary>An image mask of the pixels of one colour number in a rectangle, coded as CCITT G4: such a pixel is a 0 sample, which paints.</summary>
        private static PdfStream Stencil(byte[] ink, int stride, int left, int top, int width, int height, byte number)
        {
            int rowBytes = (width + 7) / 8;
            byte[] rows = new byte[rowBytes * height];
            rows.AsSpan().Fill(0xFF);
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> source = ink.AsSpan(((top + y) * stride) + left, width);
                Span<byte> target = rows.AsSpan(y * rowBytes, rowBytes);
                int x = source.IndexOf(number);
                while (x >= 0)
                {
                    // A run of the colour, cleared a byte at a time where it can be.
                    int end = source[x..].IndexOfAnyExcept(number);
                    end = end < 0 ? width : x + end;
                    for (; x < end && (x & 7) != 0; x++)
                    {
                        target[x >> 3] &= (byte)~(0x80 >> (x & 7));
                    }

                    for (; x + 8 <= end; x += 8)
                    {
                        target[x >> 3] = 0;
                    }

                    for (; x < end; x++)
                    {
                        target[x >> 3] &= (byte)~(0x80 >> (x & 7));
                    }

                    int next = end < width ? source[end..].IndexOf(number) : -1;
                    x = next < 0 ? -1 : end + next;
                }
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

        /// <summary>
        /// A layer painted at the page's size shrunk back to the size it is stored at: by the mean of each whole block when
        /// the page is a whole multiple of it, as DjVu's subsampling makes it (8.3.8), else by Egami's box filter.
        /// </summary>
        private static Raster<Rgb8> Shrink(Raster<Rgb8> layer, int width, int height)
        {
            int step = (int)Math.Round((double)layer.Width / width);
            if (step < 2 || (layer.Width + step - 1) / step != width || (layer.Height + step - 1) / step != height)
            {
                using Raster resized = layer.Derive(ops => ops.Resize(width, height, ResampleFilter.Box));
                return resized.As<Rgb8>();
            }

            Raster<Rgb8> small = Raster.Create<Rgb8>(width, height);
            int[] sums = new int[width * 3];
            int[] counts = new int[width];
            for (int y = 0; y < height; y++)
            {
                Array.Clear(sums);
                Array.Clear(counts);
                int bottom = Math.Min(layer.Height, (y + 1) * step);
                for (int sy = y * step; sy < bottom; sy++)
                {
                    Span<Rgb8> row = layer.Row(sy);
                    for (int cell = 0, x = 0; cell < width; cell++)
                    {
                        int r = 0, g = 0, b = 0, end = Math.Min(row.Length, x + step);
                        counts[cell] += end - x;
                        for (; x < end; x++)
                        {
                            Rgb8 p = row[x];
                            (r, g, b) = (r + p.R, g + p.G, b + p.B);
                        }

                        sums[cell * 3] += r;
                        sums[(cell * 3) + 1] += g;
                        sums[(cell * 3) + 2] += b;
                    }
                }

                Span<Rgb8> target = small.Row(y);
                for (int x = 0; x < width; x++)
                {
                    int n = counts[x], half = n / 2;
                    target[x] = new Rgb8((byte)((sums[x * 3] + half) / n), (byte)((sums[(x * 3) + 1] + half) / n), (byte)((sums[(x * 3) + 2] + half) / n));
                }
            }

            return small;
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

            string font = PageDrawing.AddResource(page, PdfName.Get("Font"), Ocr.GlyphlessFont.For(page.Document)).Value;
            content.Append("BT 3 Tr\n");
            PdfOcrLayer.WriteLevelLines(content, font, lines);
            content.Append("ET\n");
        }

        /// <summary>The book's metadata annotation (title, author and the rest) as the document's information and XMP.</summary>
        private static void CopyMetadata(PdfDocument pdf, RasterMetadata metadata)
        {
            if (metadata.Text.Count == 0)
            {
                return;
            }

            PdfMetadata target = pdf.Metadata;
            target.CreateXmp();
            foreach (TextEntry entry in metadata.Text)
            {
                string value = entry.Value;
                switch (entry.Key.ToUpperInvariant())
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
