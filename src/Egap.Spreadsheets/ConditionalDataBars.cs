using System.Globalization;
using System.Xml.Linq;

using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets;

/// <summary>
/// Where a data bar is drawn, in shares of the cell's width: from <paramref name="Start"/> to <paramref name="End"/>, and the
/// axis between positive and negative bars when there is one.
/// </summary>
internal readonly record struct DataBarPlace(double Start, double End, double? Axis, CellColor AxisColor);

/// <summary>
/// Data bars as Excel 2010 and later write them: the rule's extension (MS-XLSX, x14:dataBar) gives the lengths, automatic
/// minimum and maximum, the axis and the colour of negative values.
/// </summary>
public sealed partial class ConditionalFormatEvaluation
{
    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";

    private Dictionary<string, XElement>? extensionBars;

    /// <summary>The x14:dataBar of the rule's extension, or null when it has none.</summary>
    private XElement? ExtensionBar(RuleState rule)
    {
        if (rule.Rule.Source?.Elements().FirstOrDefault(e => e.Name.LocalName == "extLst") is not { } extensions
            || extensions.Descendants(X14 + "id").FirstOrDefault()?.Value is not { Length: > 0 } id)
        {
            return null;
        }

        if (extensionBars is null)
        {
            extensionBars = new(StringComparer.Ordinal);
            foreach ((_, XElement kept) in sheet.Source?.Kept ?? [])
            {
                if (kept.Name.LocalName != "extLst")
                {
                    continue;
                }

                foreach (XElement cfRule in kept.Descendants(X14 + "cfRule"))
                {
                    if ((string?)cfRule.Attribute("id") is { } own && cfRule.Element(X14 + "dataBar") is { } bar)
                    {
                        extensionBars.TryAdd(own, bar);
                    }
                }
            }
        }

        return extensionBars.GetValueOrDefault(id);
    }

    /// <summary>The bar of a rule with the extension, or null when its ends cannot be worked out.</summary>
    private (double Fraction, CellColor Color, DataBarPlace Place)? ExtendedBar(RuleState rule, XElement bar, double value, CellColor color)
    {
        if (ExtendedStops(rule, bar) is not [var low, var high])
        {
            return null;
        }

        double minimum = XlsxNames.Int((string?)bar.Attribute("minLength"), 10) / 100.0;
        double maximum = XlsxNames.Int((string?)bar.Attribute("maxLength"), 90) / 100.0;
        double fraction = high > low ? Math.Clamp((value - low) / (high - low), 0, 1) : value == 0 ? 0 : 1;
        string axisPosition = (string?)bar.Attribute("axisPosition") ?? "automatic";
        CellColor axisColor = Child("axisColor") ?? CellColor.FromRgb(0, 0, 0);
        if (value < 0 && !XlsxNames.Bool((string?)bar.Attribute("negativeBarColorSameAsPositive"), false))
        {
            color = Child("negativeFillColor") ?? CellColor.FromRgb(0xFF, 0, 0);
        }

        double start = 0, end;
        double? axis = null;
        double clamped = high > low ? Math.Clamp(value, low, high) : value;
        if (axisPosition == "middle")
        {
            // Each half is as long as the largest value on either side.
            double largest = Math.Max(Math.Abs(low), Math.Abs(high));
            double share = largest > 0 ? Math.Clamp(clamped / largest, -1, 1) / 2 : 0;
            axis = 0.5;
            (start, end) = share < 0 ? (0.5 + share, 0.5) : (0.5, 0.5 + share);
        }
        else if (axisPosition != "none" && low < 0)
        {
            // The axis stands where zero falls between the ends; bars go out from it.
            double span = Math.Max(high, 0) - low;
            double zero = -low / span;
            double share = Math.Clamp(clamped / span, -zero, 1 - zero);
            axis = zero;
            (start, end) = share < 0 ? (zero + share, zero) : (zero, zero + share);
        }
        else
        {
            // Nothing to show when every value is zero.
            end = value == 0 && high <= low ? 0 : minimum + (fraction * (maximum - minimum));
        }

        if ((string?)bar.Attribute("direction") == "rightToLeft")
        {
            (start, end) = (1 - end, 1 - start);
            axis = 1 - axis;
        }

        return (fraction, color, new DataBarPlace(start, end, axis, axisColor));

        CellColor? Child(string name) =>
            bar.Element(X14 + name) is { } element && XlsxStyles.ReadColor(element).Color is { Kind: not CellColorKind.Auto } read ? read : null;
    }

    private double[]? ExtendedStops(RuleState rule, XElement bar)
    {
        if (rule.StopsMeasured)
        {
            return rule.Stops;
        }

        rule.StopsMeasured = true;
        List<(string Type, string? Value)> ends = [.. bar.Elements(X14 + "cfvo").Take(2)
            .Select(e => ((string?)e.Attribute("type") ?? "num", e.Elements().FirstOrDefault(f => f.Name.LocalName == "f")?.Value))];
        return rule.Stops = Measured(rule, ends);
    }
}
