using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Metadata;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Xps;

/// <summary>
/// A picture part, ready to draw, with its size in XPS units (1/96 inch) as its density gives it. It holds no pixels: once
/// written it is its image XObject, <see cref="PixelWidth"/> and <see cref="PixelHeight"/> the size it is placed by.
/// </summary>
internal sealed class XpsPicture(string part, double width, double height)
{
    public string Part { get; } = part;

    public double Width { get; } = width;

    public double Height { get; } = height;

    public PdfReference? XObject { get; set; }

    public int PixelWidth { get; set; } = 1;

    public int PixelHeight { get; set; } = 1;
}

/// <summary>
/// The fonts, pictures and remote resource dictionaries pages refer to, each read once however often it is referred to,
/// so that the PDF holds each font and picture once. A part that cannot be read is reported once and is null after that.
/// </summary>
internal sealed class XpsAssets(XpsConverter converter) : IDisposable
{
    /// <summary>
    /// The most pictures kept decoded between being read and first being drawn: an element reads the brushes of its fill,
    /// stroke and opacity mask before it paints with them. One past that is decoded again when drawn.
    /// </summary>
    private const int MaxUndrawn = 3;

    private readonly List<(XpsPicture Picture, EncodedImage Image, Raster? Raster)> undrawn = [];

    private const string Obfuscated = "application/vnd.ms-package.obfuscated-opentype";

    private readonly Dictionary<(string Part, int Face), Typeface?> fonts = [];
    private readonly Dictionary<string, XpsPicture?> pictures = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Dictionary<string, (XElement Element, int Index, string Part)>?> dictionaries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The brushes read so far, each by its element and the resources it sees: a brush many elements refer to is read, and
    /// its tile drawn, once.
    /// </summary>
    public Dictionary<(XElement Brush, XpsResources Resources), XpsBrush?> Brushes { get; } = [];

    /// <summary>
    /// The geometries of resources, each read once however many elements refer to it: by the element, and by the resources it
    /// sees when it refers to one itself.
    /// </summary>
    public Dictionary<(XElement Geometry, XpsResources? Resources), XpsGeometry?> Geometries { get; } = [];

    /// <summary>The matrices of transform resources, each read once.</summary>
    public Dictionary<XElement, Matrix3x2?> Matrices { get; } = [];

    /// <summary>Forgets what was read of a page that is done, so that its markup is not kept.</summary>
    public void Release(XElement page)
    {
        foreach ((XElement, XpsResources) key in Brushes.Keys.Where(k => k.Brush.Document == page.Document).ToList())
        {
            Brushes.Remove(key);
        }

        // A remote dictionary's geometry that sees only itself serves the pages after this one too.
        foreach ((XElement, XpsResources?) key in Geometries.Keys.Where(k => k.Resources is not null || k.Geometry.Document == page.Document).ToList())
        {
            Geometries.Remove(key);
        }

        foreach (XElement key in Matrices.Keys.Where(k => k.Document == page.Document).ToList())
        {
            Matrices.Remove(key);
        }
    }

    public void Dispose()
    {
        foreach ((_, _, Raster? raster) in undrawn)
        {
            raster?.Dispose();
        }

        undrawn.Clear();
    }

    /// <summary>A picture's image XObject, written the first time it is drawn.</summary>
    public PdfReference Written(XpsPicture picture)
    {
        if (picture.XObject is { } written)
        {
            return written;
        }

        int at = undrawn.FindIndex(u => u.Picture == picture);
        EncodedImage image;
        Raster? raster;
        if (at >= 0)
        {
            (_, image, raster) = undrawn[at];
            undrawn.RemoveAt(at);
        }
        else
        {
            // Read before, so it is there and decodes.
            image = EncodedImage.Load(converter.Package.Read(picture.Part)!, EgamiContext.Default);
            raster = Optimizing.ExportImages.StoredJpeg(image) ? null : Raster.Load(image.Data, EgamiContext.Default);
        }

        using (raster)
        {
            (picture.PixelWidth, picture.PixelHeight) = (image.Width, image.Height);
            return picture.XObject = PdfCanvas.ImageObject(converter.Pdf, image, raster);
        }
    }

    /// <summary>A remote resource dictionary's definitions (ECMA-388 14.2.3).</summary>
    public Dictionary<string, (XElement Element, int Index, string Part)>? Resources(string source, string reference)
    {
        string part = XpsPackage.Resolve(source, reference);
        if (!dictionaries.TryGetValue(part, out var entries))
        {
            entries = converter.Markup(part, "ResourceDictionary") is { } root
                ? XpsResources.Read(root, XName.Get("Key", converter.Dialect.ResourceKey), part)
                : null;
            dictionaries[part] = entries;
        }

        return entries;
    }

    /// <summary>The typeface a font reference names; <c>#n</c> picks a face of a collection (ECMA-388 12.1.2).</summary>
    public Typeface? Font(string source, string reference)
    {
        int hash = reference.LastIndexOf('#');
        int face = 0;
        if (hash >= 0 && !int.TryParse(reference.AsSpan(hash + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out face))
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"The font reference {reference} does not name a face by number; its text was left out.");
            return null;
        }

        string part = XpsPackage.Resolve(source, reference);
        if (fonts.TryGetValue((part, face), out Typeface? known))
        {
            return known;
        }

        Typeface? typeface = null;
        if (converter.Package.Read(part) is not { } data)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"The font {part} is missing or damaged; its text was left out.");
        }
        else
        {
            if (string.Equals(converter.Package.ContentType(part).Split(';')[0].Trim(), Obfuscated, StringComparison.OrdinalIgnoreCase))
            {
                data = Deobfuscate(data, part);
            }

            try
            {
                typeface = Typeface.FromMemory(data, face);

                // The character map is read when first used: a damaged one has to show here.
                _ = typeface.GetGlyph(32);
            }
            catch (Exception e) when (e is EgamiException or ArgumentException or NotSupportedException or InvalidDataException)
            {
                typeface = null;
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"The font {part} cannot be read, so its text was left out: {e.Message}");
            }
        }

        fonts[(part, face)] = typeface;
        return typeface;
    }

    /// <summary>A picture part.</summary>
    public XpsPicture? Picture(string source, string reference, string? profile)
    {
        string part = XpsPackage.Resolve(source, reference);
        string key = profile is null ? part : part + " " + XpsPackage.Resolve(source, profile);
        if (pictures.TryGetValue(key, out XpsPicture? known))
        {
            return known;
        }

        XpsPicture? picture = null;
        Raster? raster = null;
        if (converter.Package.Read(part) is not { } data)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"The picture {part} is missing or damaged; it was left out.");
        }
        else
        {
            try
            {
                EncodedImage image = EncodedImage.Load(data, EgamiContext.Default);
                (double x, double y) = (96, 96);

                // Not image.Decode(), which keeps the pixels as long as the image.
                raster = Raster.Load(image.Data, EgamiContext.Default);
                if (raster.Metadata.Resolution is { Unit: not ResolutionUnit.None } resolution && resolution.ToPerInch() is { X: > 0, Y: > 0 } perInch)
                {
                    (x, y) = (perInch.X, perInch.Y);
                }
                else if (image.Info.Format.Name == "TIFF" && raster.Metadata.Resolution is { X: > 1, Y: > 1 } bare)
                {
                    // A TIFF resolution without a unit is read as per inch (9.1.5.3).
                    (x, y) = (bare.X, bare.Y);
                }

                picture = new XpsPicture(part, image.Width * 96 / x, image.Height * 96 / y) { XObject = InColour(image, raster, data, source, profile) };
                if (picture.XObject is null)
                {
                    if (Optimizing.ExportImages.StoredJpeg(image))
                    {
                        raster.Dispose();
                        raster = null;
                    }

                    if (undrawn.Count == MaxUndrawn)
                    {
                        undrawn[0].Raster?.Dispose();
                        undrawn.RemoveAt(0);
                    }

                    undrawn.Add((picture, image, raster));
                    raster = null;
                }
            }
            catch (Exception e) when (e is EgamiException or ArgumentException or NotSupportedException or InvalidDataException)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"The picture {part} cannot be read, so it was left out: {e.Message}");
            }
            finally
            {
                raster?.Dispose();
            }
        }

        pictures[key] = picture;
        return picture;
    }

    /// <summary>
    /// The image XObject of a picture whose colours drawing would not keep (ECMA-388 15.2 and 15.3): CMYK, a picture with a
    /// profile of its own beside it, or a JPEG kept as stored whose embedded profile would be lost. Null for any other.
    /// </summary>
    private PdfReference? InColour(EncodedImage image, Raster raster, byte[] data, string source, string? profile)
    {
        PixelChannelOrder order = raster.Layout.ChannelOrder;
        int components = order == PixelChannelOrder.Cmyk ? 4 : order is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha ? 1 : 3;
        PdfObject? space = null;
        if (profile is not null)
        {
            space = converter.Inks.PictureSpace(source, profile, components);
            if (space is null)
            {
                converter.Warn(PdfWarningCode.XpsFeatureIgnored, "A picture's ICC profile is missing or does not fit it; its own colours were used.");
            }
        }

        bool jpeg = image.Info.Format.Name == "JPEG" && image.Info.Orientation == ImageOrientation.Normal && image.Info.Layout.BitsPerChannel == 8
            && image.Info.Layout.ChannelOrder == order;
        ReadOnlyMemory<byte> embedded = raster.Metadata.IccProfile;
        space ??= embedded.Length > 0 && (components == 4 || jpeg) ? converter.Inks.EmbeddedSpace(embedded, components) : null;
        if (space is null && components != 4)
        {
            return null;
        }

        space ??= PdfName.Get("DeviceCMYK");
        PdfStream stream;
        if (jpeg)
        {
            stream = ImageEncoder.JpegStream(data);
            stream.Dictionary["ColorSpace"] = space;
        }
        else
        {
            stream = Samples(converter.Pdf, raster, components, space);
        }

        return converter.Pdf.Objects.Add(stream);
    }

    /// <summary>A picture's samples, 8 or 16 bits as it has them, in a colour space, with its transparency as a soft mask.</summary>
    private static PdfStream Samples(PdfDocument document, Raster raster, int components, PdfObject space)
    {
        int width = raster.Width, height = raster.Height, bytes = raster.Layout.BitsPerChannel > 8 ? 2 : 1;
        byte[] color = new byte[width * height * components * bytes];
        byte[] alpha = new byte[width * height * bytes];
        bool transparent = false;

        // Each channel as 16 bits; an 8-bit sample is the high byte of its 16-bit value.
        void Put(byte[] to, int index, ushort value)
        {
            to[index * bytes] = (byte)(value >> 8);
            if (bytes == 2)
            {
                to[(index * 2) + 1] = (byte)value;
            }
        }

        if (components == 4)
        {
            using Raster<Cmyk16> pixels = raster.As<Cmyk16>();
            for (int y = 0; y < height; y++)
            {
                Span<Cmyk16> row = pixels.Row(y);
                for (int x = 0; x < width; x++)
                {
                    Cmyk16 p = row[x];
                    int i = ((y * width) + x) * 4;
                    Put(color, i, p.C);
                    Put(color, i + 1, p.M);
                    Put(color, i + 2, p.Y);
                    Put(color, i + 3, p.K);
                }
            }
        }
        else
        {
            using Raster<Rgba16> pixels = raster.As<Rgba16>();
            for (int y = 0; y < height; y++)
            {
                Span<Rgba16> row = pixels.Row(y);
                for (int x = 0; x < width; x++)
                {
                    Rgba16 p = row[x];
                    int i = (y * width) + x;
                    Put(color, i * components, p.R);
                    if (components == 3)
                    {
                        Put(color, (i * 3) + 1, p.G);
                        Put(color, (i * 3) + 2, p.B);
                    }

                    Put(alpha, i, p.A);
                    transparent |= p.A != ushort.MaxValue;
                }
            }
        }

        PdfStream stream = ImageEncoder.ImageStream(color, width, height, components, space, bytes * 8);
        if (transparent)
        {
            stream.Dictionary["SMask"] = document.Objects.Add(ImageEncoder.ImageStream(alpha, width, height, 1, PdfName.Get("DeviceGray"), bytes * 8));
        }

        return stream;
    }

    /// <summary>
    /// Undoes the obfuscation of an embedded font (ECMA-388 9.1.7.3): the first 32 bytes are XORed with the 16 bytes the
    /// part's name, a GUID, spells, last first.
    /// </summary>
    private byte[] Deobfuscate(byte[] data, string part)
    {
        int slash = part.LastIndexOf('/');
        int dot = part.LastIndexOf('.');
        string name = part[(slash + 1)..(dot > slash ? dot : part.Length)].Replace("-", "", StringComparison.Ordinal);
        if (name.Length != 32 || !name.All(char.IsAsciiHexDigit) || data.Length < 32)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"The obfuscated font {part} is not named as the format requires.");
            return data;
        }

        byte[] key = System.Convert.FromHexString(name);
        byte[] clear = (byte[])data.Clone();
        for (int i = 0; i < 32; i++)
        {
            clear[i] ^= key[15 - (i % 16)];
        }

        return clear;
    }
}
