using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Formats;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Optimizing;

/// <summary>
/// The optimizer's image pass for a PDF being written (the export options' <c>Optimize</c>): each encoded image a
/// <see cref="PdfCanvas"/> draws gets an image XObject whose samples are written only after the last page is drawn, once,
/// at the size its largest placement needs, by <see cref="ImageRecompressor"/>'s rules: downsampled with the bicubic filter
/// above the threshold times the target resolution, photos as JPEG and the rest as Flate, bilevel images as CCITT G4, a JPEG
/// re-encoded only when it is downsampled or clearly above the quality, else kept with its Huffman tables optimized. The part
/// of an image a draw shows, when it is not the whole (a cropped picture), is cut out before encoding; a stored JPEG is cut
/// only when lossy changes are allowed, and otherwise placed whole and clipped as without these options.
/// </summary>
/// <remarks>
/// Nothing is decoded while the pages are drawn: an image is decoded once, in <see cref="Finish"/>, when every place it is
/// drawn is known, and never written at one size and read back to write it at another.
/// </remarks>
internal sealed class ExportImages(PdfDocument document, PdfOptimizeOptions options)
{
    private readonly ImageSettings settings = Optimizer.Images(options);
    private readonly Dictionary<(EncodedImage Image, Rect Part), Entry> entries = [];
    private readonly List<Entry> order = [];
    private readonly List<PdfOptimizedImage> changed = [];
    private long savedBytes;
    private int finished;

    /// <summary>The options the images are written by.</summary>
    public PdfOptimizeOptions Options => options;

    /// <summary>Every image written other than as the export would without these options, in the order first drawn.</summary>
    public IReadOnlyList<PdfOptimizedImage> Changed => changed;

    /// <summary>The bytes the images' stored data shrank by, summed over <see cref="Changed"/>.</summary>
    public long SavedBytes => savedBytes;

    /// <summary>
    /// Takes one draw of an encoded image: the XObject to place, the size of the image it stands for and the part of that to
    /// place. The XObject's samples are written by <see cref="Finish"/>.
    /// </summary>
    public (PdfReference XObject, int Width, int Height, RectF Source) Place(PdfPage page, EncodedImage image, RectF source, RectF destination, Matrix3x2 matrix)
    {
        Rect whole = new(0, 0, image.Width, image.Height);
        Rect part = whole;
        bool partial = source != new RectF(0, 0, image.Width, image.Height);
        if (partial && (options.LossyImages || !StoredJpeg(image)))
        {
            int left = Math.Clamp((int)MathF.Floor(source.Left), 0, image.Width - 1);
            int top = Math.Clamp((int)MathF.Floor(source.Top), 0, image.Height - 1);
            int right = Math.Clamp((int)MathF.Ceiling(source.Right), left + 1, image.Width);
            int bottom = Math.Clamp((int)MathF.Ceiling(source.Bottom), top + 1, image.Height);
            part = new Rect(left, top, right - left, bottom - top);
        }

        if (!entries.TryGetValue((image, part), out Entry? entry))
        {
            entry = new Entry(image, part, page, document.Objects.Add(new PdfStream(new PdfDictionary())));
            entries.Add((image, part), entry);
            order.Add(entry);
        }

        // The part placed, and how large it is drawn in points: the destination taken through the transform, scaled up when
        // only some of the entry's samples fill it.
        RectF placed = part == whole ? source : new RectF(source.X - part.X, source.Y - part.Y, source.Width, source.Height);
        float scaleX = MathF.Sqrt((matrix.M11 * matrix.M11) + (matrix.M12 * matrix.M12));
        float scaleY = MathF.Sqrt((matrix.M21 * matrix.M21) + (matrix.M22 * matrix.M22));
        double width = (double)destination.Width * scaleX * part.Width / placed.Width;
        double height = (double)destination.Height * scaleY * part.Height / placed.Height;
        entry.Show(Math.Abs(width), Math.Abs(height));
        return (entry.XObject, part.Width, part.Height, placed);
    }

    /// <summary>Writes every image drawn, once each; after a cancelled call, the next one goes on where it stopped.</summary>
    public void Finish(CancellationToken cancellationToken = default)
    {
        for (; finished < order.Count; finished++)
        {
            Entry entry = order[finished];
            cancellationToken.ThrowIfCancellationRequested();
            PdfStream written;
            string? encoding;
            try
            {
                (written, encoding) = Write(entry);
            }
            catch (Exception e) when (e is EgamiException or InvalidDataException or NotSupportedException or ArgumentException)
            {
                // An image Egami cannot decode is left out, as the canvas leaves it out without these options.
                (written, encoding) = (Nothing(), null);
            }

            PdfStream target = (PdfStream)entry.XObject.Resolve()!;
            long after = written.EncodedLength + ((written.Dictionary.Get("SMask")?.Resolve() as PdfStream)?.EncodedLength ?? 0);
            int samplesWide = (int?)written.Dictionary.GetInt("Width") ?? entry.Part.Width;
            int samplesHigh = (int?)written.Dictionary.GetInt("Height") ?? entry.Part.Height;
            foreach (PdfName key in written.Dictionary.Entries.Select(e => e.Key).ToList())
            {
                PdfObject value = written.Dictionary[key]!;
                written.Dictionary.Remove(key);
                target.Dictionary[key] = value;
            }

            target.Dictionary.Remove("Length");
            target.SetEncodedBytes(written.GetEncodedBytes());
            if (encoding is not null)
            {
                long before = entry.Image.Data.Length;
                double? oldResolution = entry.Resolution;
                double? newResolution = oldResolution * samplesWide / entry.Part.Width;
                changed.Add(new PdfOptimizedImage(document.Pages.IndexOf(entry.Page) + 1, entry.Image.Width, entry.Image.Height,
                    samplesWide, samplesHigh, before, after, oldResolution, newResolution, encoding));
                savedBytes += before - after;
            }
        }
    }

    /// <summary>Whether the canvas embeds the image as it is stored: a plain 8-bit gray or colour JPEG, upright.</summary>
    internal static bool StoredJpeg(EncodedImage image)
    {
        RasterInfo info = image.Info;
        return info.Format.Name == "JPEG" && info.Layout.BitsPerChannel == 8 && info.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.Rgb
            && info.Orientation == ImageOrientation.Normal;
    }

    /// <summary>One image's stream as written; and how it was encoded when that differs from writing it without options.</summary>
    private (PdfStream Stream, string? Encoding) Write(Entry entry)
    {
        EncodedImage image = entry.Image;
        Rect whole = new(0, 0, image.Width, image.Height);
        bool cut = entry.Part != whole;
        (int width, int height) = options.LossyImages
            ? ImageRecompressor.TargetSize(entry.Part.Width, entry.Part.Height, entry.ResolutionX, entry.ResolutionY, entry.Resolution, settings)
            : (entry.Part.Width, entry.Part.Height);
        bool resample = width < entry.Part.Width || height < entry.Part.Height;
        bool jpeg = image.Info.Format.Name == "JPEG";
        if (StoredJpeg(image) && !cut && !resample)
        {
            return KeepJpeg(image);
        }

        // The image keeps its decoded raster for later draws: it is not disposed here.
        Raster decoded = image.Decode();
        using Raster? sized = cut || resample
            ? decoded.Derive(ops =>
            {
                if (cut)
                {
                    ops.Crop(entry.Part);
                }

                if (resample)
                {
                    ops.Resize(width, height, ResampleFilter.Bicubic);
                }
            })
            : null;
        Raster raster = sized ?? decoded;
        SurveyedImageKind kind = Kind(raster);
        if (options.LossyImages && kind != SurveyedImageKind.Bilevel && (kind == SurveyedImageKind.Photo || jpeg))
        {
            int quality = settings.JpegQuality;
            if (jpeg && JpegOptimizer.Quality(image.Data.Span) is int had)
            {
                quality = Math.Min(quality, had);
            }

            return (ImageEncoder.EncodeJpeg(document, raster, quality, optimizeHuffman: true, keepProfile: true), "JPEG");
        }

        // A PNG drawn whole and not made smaller goes in as stored, a picture stored as palette indices keeps them; anything else is expanded.
        PdfStream flate = (!cut && !resample ? PngPassThrough.TryEncode(image) ?? IndexedEncoder.TryEncode(document, image) : null) ?? ImageEncoder.Encode(document, raster);
        if (kind == SurveyedImageKind.Bilevel && flate.Dictionary.Get("SMask") is null
            && BilevelEncoder.Optimize(new SurveyedImage(new PdfImage(flate, null, document)) { Kind = SurveyedImageKind.Bilevel }, 0,
                options.UseJbig2 && PdfA.PdfAWriter.ClaimedPart(document) == 0) is ImageChange change)
        {
            return (flate, change.Encoding);
        }

        return (flate, cut || resample ? "Flate" : null);
    }

    /// <summary>A JPEG drawn whole at its size: re-encoded when lossy and clearly above the quality, else Huffman-optimized.</summary>
    private (PdfStream Stream, string? Encoding) KeepJpeg(EncodedImage image)
    {
        ReadOnlySpan<byte> stored = image.Data.Span;
        bool gray = image.Info.Layout.ChannelOrder == PixelChannelOrder.Gray;
        if (options.LossyImages && JpegOptimizer.Quality(stored) is int quality && quality >= settings.JpegQuality + JpegOptimizer.ClearlyAbove)
        {
            PdfStream again = ImageEncoder.EncodeJpeg(document, image.Decode(), settings.JpegQuality, optimizeHuffman: true);
            if (again.EncodedLength <= stored.Length * (1 - settings.MinSaving) && again.Dictionary.Get("SMask") is null)
            {
                return (again, "JPEG");
            }
        }

        byte[]? optimized = JpegOptimizer.Huffman(image.Data.ToArray());
        if (optimized is not null && optimized.Length < stored.Length)
        {
            return (ImageEncoder.JpegStream(optimized, image.Width, image.Height, gray), "JPEG (Huffman optimized)");
        }

        return (ImageEncoder.JpegStream(stored, image.Width, image.Height, gray), null);
    }

    /// <summary>The kind of picture a raster holds; under lossless options only whether it is bilevel matters.</summary>
    private static SurveyedImageKind Kind(Raster raster)
    {
        using Raster<Rgb8> rgb = raster.As<Rgb8>();
        return ImageSurvey.Classify(rgb);
    }

    /// <summary>An image that draws nothing: a 1 by 1 stencil mask whose one sample leaves the page as it is.</summary>
    private static PdfStream Nothing()
    {
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(1),
            ["Height"] = new PdfInteger(1),
            ["ImageMask"] = PdfBoolean.True,
            ["BitsPerComponent"] = new PdfInteger(1),
        });
        stream.SetEncodedBytes([0x80]);
        return stream;
    }

    /// <summary>One image, or one part of it, and the largest it is drawn.</summary>
    private sealed class Entry(EncodedImage image, Rect part, PdfPage page, PdfReference xObject)
    {
        public EncodedImage Image { get; } = image;

        public Rect Part { get; } = part;

        public PdfPage Page { get; } = page;

        public PdfReference XObject { get; } = xObject;

        private double largestArea = -1, width, height;

        /// <summary>Samples per inch across at the largest placement.</summary>
        public double ResolutionX => width > 0 ? Part.Width * 72 / width : double.PositiveInfinity;

        /// <summary>Samples per inch down at the largest placement.</summary>
        public double ResolutionY => height > 0 ? Part.Height * 72 / height : double.PositiveInfinity;

        /// <summary>The effective resolution: the lower of the two at the largest placement.</summary>
        public double? Resolution => largestArea < 0 ? null : Math.Min(ResolutionX, ResolutionY);

        public void Show(double shownWidth, double shownHeight)
        {
            if (shownWidth * shownHeight > largestArea)
            {
                (largestArea, width, height) = (shownWidth * shownHeight, shownWidth, shownHeight);
            }
        }
    }
}
