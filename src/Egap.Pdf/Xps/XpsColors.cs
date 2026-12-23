using System.Globalization;

using Egami.Pixels;

namespace Egap.Pdf.Xps;

/// <summary>Colour syntax (ECMA-388 15.2) for sRGB and scRGB; <see cref="XpsInks"/> reads ContextColor.</summary>
internal static class XpsColors
{
    /// <summary>An sRGB or scRGB colour with alpha; null when the text is neither.</summary>
    /// <param name="text">The text.</param>
    public static RgbaF32? Parse(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> value = text.Trim();
        if (value.StartsWith("sc#", StringComparison.Ordinal))
        {
            return ScRgb(value[3..].ToString());
        }

        if (!value.StartsWith("#", StringComparison.Ordinal))
        {
            return null;
        }

        value = value[1..];
        if (value.Length is not (6 or 8) || !uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint argb))
        {
            return null;
        }

        float alpha = value.Length == 8 ? (argb >> 24) / 255f : 1;
        return new RgbaF32(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f, (argb & 255) / 255f, alpha);
    }

    private static RgbaF32? ScRgb(string list)
    {
        if ((XpsValues.Numbers(list, 4) ?? XpsValues.Numbers(list, 3)) is not { } c)
        {
            return null;
        }

        int first = c.Length - 3;
        float alpha = first == 1 ? (float)Math.Clamp(c[0], 0, 1) : 1;
        return new RgbaF32(Gamma(c[first]), Gamma(c[first + 1]), Gamma(c[first + 2]), alpha);
    }

    /// <summary>A linear component with sRGB's transfer curve, out of range values clamped.</summary>
    public static float Gamma(double linear)
    {
        double v = Math.Clamp(linear, 0, 1);
        return (float)(v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055);
    }

    /// <summary>A gamma-encoded sRGB value in linear light.</summary>
    public static float Linear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
}
