using System.Globalization;

using Egami.Pixels;

namespace Egap.Pdf.Xps;

/// <summary>Colour syntax (ECMA-388 15.2): sRGB and scRGB, and ContextColor shown approximately for now.</summary>
internal static class XpsColors
{
    /// <summary>A colour as sRGB with alpha; null when the text is not a colour.</summary>
    /// <param name="text">The text.</param>
    /// <param name="approximate">Whether the colour is a ContextColor, converted without its profile.</param>
    public static RgbaF32? Parse(string text, out bool approximate)
    {
        approximate = false;
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        if (value.StartsWith("sc#", StringComparison.Ordinal))
        {
            return ScRgb(value[3..].ToString());
        }

        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            value = value[1..];
            if (value.Length is not (6 or 8) || !uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint argb))
            {
                return null;
            }

            float alpha = value.Length == 8 ? (argb >> 24) / 255f : 1;
            return new RgbaF32(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f, (argb & 255) / 255f, alpha);
        }

        if (value.StartsWith("ContextColor ", StringComparison.Ordinal))
        {
            approximate = true;
            return ContextColor(value["ContextColor ".Length..].ToString());
        }

        return null;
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
    private static float Gamma(double linear)
    {
        double v = Math.Clamp(linear, 0, 1);
        return (float)(v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055);
    }

    /// <summary>"profile alpha,c1,...": by the number of components, gray, RGB or CMYK without the profile.</summary>
    private static RgbaF32? ContextColor(string rest)
    {
        int space = rest.Trim().IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            return null;
        }

        string[] tokens = rest.Trim()[space..].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        float[] c = new float[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!XpsValues.TryNumber(tokens[i], out double v))
            {
                return null;
            }

            c[i] = (float)Math.Clamp(v, 0, 1);
        }

        float alpha = c.Length > 0 ? c[0] : 1;
        return (c.Length - 1) switch
        {
            3 => new RgbaF32(c[1], c[2], c[3], alpha),
            4 => new RgbaF32((1 - c[1]) * (1 - c[4]), (1 - c[2]) * (1 - c[4]), (1 - c[3]) * (1 - c[4]), alpha),
            1 or 2 => new RgbaF32(c[1], c[1], c[1], alpha),
            > 4 => new RgbaF32(1 - c[4], 1 - c[4], 1 - c[4], alpha),
            _ => null,
        };
    }
}
