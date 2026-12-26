using System.Runtime.CompilerServices;

using Egami.Pixels;

using Egap.Pdf;
using Egap.Pdf.Images;

namespace Egap.Documents.Pdf;

/// <summary>
/// Text and fill colours as the document model takes them: device and calibrated spaces by their components, other spaces
/// (separations, DeviceN, Lab, Indexed) as Egap's renderer reads them.
/// </summary>
internal static class ModelColors
{
    /// <summary>The colour spaces read so far, each once however much is painted in it; null for one that cannot be read.</summary>
    private static readonly ConditionalWeakTable<PdfObject, ImageColorSpace?> Spaces = new();

    /// <summary>The colour in 8-bit sRGB, near enough for text; null for black, which the model leaves as the automatic colour.</summary>
    public static Rgba8? Rgb(PdfColor color)
    {
        return Automatic(Exact(color));
    }

    /// <summary>The colour in 8-bit sRGB, near enough for text and fills; black for a pattern or a space it cannot convert.</summary>
    public static Rgba8 Exact(PdfColor color)
    {
        IReadOnlyList<double> c = color.Components;
        (double r, double g, double b) = color.Pattern is not null ? (0, 0, 0) : (color.Family, c.Count) switch
        {
            ("DeviceGray" or "CalGray" or "ICCBased", 1) => (c[0], c[0], c[0]),
            ("DeviceRGB" or "CalRGB" or "ICCBased", 3) => (c[0], c[1], c[2]),
            ("DeviceCMYK" or "ICCBased", 4) => ((1 - c[0]) * (1 - c[3]), (1 - c[1]) * (1 - c[3]), (1 - c[2]) * (1 - c[3])),
            _ => Converted(color),
        };

        return new(Byte(r), Byte(g), Byte(b), 255);
    }

    private static (double R, double G, double B) Converted(PdfColor color)
    {
        ImageColorSpace? space = Spaces.GetValue(color.Space, Read);
        if (space is null || space.Components != color.Components.Count)
        {
            return (0, 0, 0);
        }

        Span<double> components = stackalloc double[space.Components];
        for (int i = 0; i < components.Length; i++)
        {
            components[i] = color.Components[i];
        }

        Span<double> rgb = stackalloc double[3];
        space.ToRgb(components, rgb);
        return (rgb[0], rgb[1], rgb[2]);
    }

    private static ImageColorSpace? Read(PdfObject space)
    {
        try
        {
            return ImageColorSpace.Read(space, null, null);
        }
        catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or InvalidCastException
            or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A text colour as the model takes it: null for black and near black, which it leaves as the automatic colour.</summary>
    public static Rgba8? Automatic(Rgba8 rgb)
    {
        return rgb.R < 8 && rgb.G < 8 && rgb.B < 8 ? null : rgb;
    }

    private static byte Byte(double value)
    {
        return (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}
