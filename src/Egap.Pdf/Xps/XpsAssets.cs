using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Metadata;

namespace Egap.Pdf.Xps;

/// <summary>A picture part, ready to draw, with its size in XPS units (1/96 inch) as its density gives it.</summary>
internal sealed record XpsPicture(EncodedImage Image, double Width, double Height);

/// <summary>
/// The fonts, pictures and remote resource dictionaries pages refer to, each read once however often it is referred to,
/// so that the PDF holds each font and picture once. A part that cannot be read is reported once and is null after that.
/// </summary>
internal sealed class XpsAssets(XpsConverter converter)
{
    private const string Obfuscated = "application/vnd.ms-package.obfuscated-opentype";

    private readonly Dictionary<(string Part, int Face), Typeface?> fonts = [];
    private readonly Dictionary<string, XpsPicture?> pictures = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Dictionary<string, (XElement Element, int Index, string Part)>?> dictionaries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The brushes read so far, each by its element and the resources it sees: a brush many elements refer to is read, and
    /// its tile drawn, once.
    /// </summary>
    public Dictionary<(XElement Brush, XpsResources Resources), XpsBrush?> Brushes { get; } = [];

    /// <summary>Forgets the brushes of a page that is done, so that its markup is not kept.</summary>
    public void Release(XElement page)
    {
        foreach ((XElement, XpsResources) key in Brushes.Keys.Where(k => k.Brush.Document == page.Document).ToList())
        {
            Brushes.Remove(key);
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
        if (hash >= 0)
        {
            _ = int.TryParse(reference.AsSpan(hash + 1), out face);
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
            if (string.Equals(converter.Package.ContentType(part), Obfuscated, StringComparison.OrdinalIgnoreCase))
            {
                data = Deobfuscate(data, part);
            }

            try
            {
                typeface = Typeface.FromMemory(data, Math.Max(face, 0));

                // The character map is read when first used: a damaged one has to show here.
                _ = typeface.GetGlyph(32);
            }
            catch (Exception e) when (e is EgamiException or ArgumentException)
            {
                typeface = null;
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"The font {part} cannot be read, so its text was left out: {e.Message}");
            }
        }

        fonts[(part, face)] = typeface;
        return typeface;
    }

    /// <summary>A picture part.</summary>
    public XpsPicture? Picture(string source, string reference)
    {
        string part = XpsPackage.Resolve(source, reference);
        if (pictures.TryGetValue(part, out XpsPicture? known))
        {
            return known;
        }

        XpsPicture? picture = null;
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
                if (image.Decode().Metadata.Resolution is { Unit: not ResolutionUnit.None } resolution && resolution.ToPerInch() is { X: > 0, Y: > 0 } perInch)
                {
                    (x, y) = (perInch.X, perInch.Y);
                }

                picture = new XpsPicture(image, image.Width * 96 / x, image.Height * 96 / y);
            }
            catch (EgamiException e)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"The picture {part} cannot be read, so it was left out: {e.Message}");
            }
        }

        pictures[part] = picture;
        return picture;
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
