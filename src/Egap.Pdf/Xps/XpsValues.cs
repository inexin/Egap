using System.Globalization;
using System.Xml.Linq;
using System.Numerics;

namespace Egap.Pdf.Xps;

/// <summary>Reads the values attributes hold: numbers, points, matrices (ECMA-388 14.4.1).</summary>
internal static class XpsValues
{
    /// <summary>A real number; false when it is not one or not finite.</summary>
    public static bool TryNumber(string? text, out double value)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && Math.Abs(value) <= 1e9;
    }

    /// <summary>A real number, or <paramref name="otherwise"/>.</summary>
    public static double Number(string? text, double otherwise) => TryNumber(text, out double value) ? value : otherwise;

    /// <summary>Numbers separated by commas and white space; null when any is not a number or the count is wrong.</summary>
    public static double[]? Numbers(string? text, int count)
    {
        if (text is null)
        {
            return null;
        }

        string[] tokens = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != count)
        {
            return null;
        }

        double[] values = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!TryNumber(tokens[i], out values[i]))
            {
                return null;
            }
        }

        return values;
    }

    /// <summary>A matrix "M11,M12,M21,M22,OffsetX,OffsetY".</summary>
    public static Matrix3x2? Matrix(string? text)
    {
        return Numbers(text, 6) is { } m ? new Matrix3x2((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5]) : null;
    }

    /// <summary>A boolean attribute, whose value may have white space about it (ECMA-388 9.3.4).</summary>
    public static bool Boolean(XElement element, string name, bool otherwise) => ((string?)element.Attribute(name))?.Trim() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => otherwise,
    };
}
