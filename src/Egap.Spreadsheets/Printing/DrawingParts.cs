using System.Globalization;
using System.Xml.Linq;

using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets.Printing;

/// <summary>A run of a shape's text and its format.</summary>
internal readonly record struct ShapeRun(string Text, double? Size, bool Bold, bool Italic);

/// <summary>A paragraph of a shape's text.</summary>
internal sealed record ShapeParagraph(CellHorizontalAlignment Alignment, List<ShapeRun> Runs);

/// <summary>A shape's text as it prints: its paragraphs, the insets in points, and where it stands in the box.</summary>
internal sealed record ShapeText(List<ShapeParagraph> Paragraphs, double Left, double Top, double Right, double Bottom, CellVerticalAlignment Anchor, bool Wraps);

/// <summary>What a drawing's anchor in the file says about how it prints (ECMA-376 Part 1, 20.1 and 20.5).</summary>
internal static class DrawingParts
{
    /// <summary>A shape prints this many characters of its text, as many as a cell holds.</summary>
    private const int MaxCharacters = CellValue.MaxTextLength;

    private const int MaxParagraphs = 2_000;

    /// <summary>Whether the drawing goes on paper: not when it is hidden or set not to print.</summary>
    public static bool Prints(SheetDrawing drawing)
    {
        if (drawing.Source is not { } anchor)
        {
            return true;
        }

        if (Child(anchor, "clientData") is { } client && !XlsxNames.Bool((string?)client.Attribute("fPrintsWithSheet"), true))
        {
            return false;
        }

        // The object's own properties, in its nonvisual part.
        XElement? properties = Object(drawing)?.Elements()
            .FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal)) is { } nonVisual ? Child(nonVisual, "cNvPr") : null;
        return !XlsxNames.Bool((string?)properties?.Attribute("hidden"), false);
    }

    /// <summary>The picture, shape, group or frame the anchor holds; null for a drawing made in code.</summary>
    public static XElement? Object(SheetDrawing drawing)
    {
        foreach (XElement element in drawing.Source?.Elements() ?? [])
        {
            switch (element.Name.LocalName)
            {
                case "pic" or "sp" or "grpSp" or "graphicFrame" or "cxnSp":
                    return element;
                case "AlternateContent":
                    return element.Elements().FirstOrDefault()?.Elements().FirstOrDefault();
            }
        }

        return null;
    }

    /// <summary>How a picture or shape is turned, in degrees clockwise from 0 to 360, and whether it is mirrored.</summary>
    public static (double Degrees, bool FlipHorizontal, bool FlipVertical) Turn(XElement? content)
    {
        XElement? transform = content is null ? null : Child(content, "spPr") is { } shape ? Child(shape, "xfrm") : null;
        if (transform is null)
        {
            return default;
        }

        double degrees = Number(transform, "rot", 0) / 60_000.0 % 360;
        return (degrees < 0 ? degrees + 360 : degrees,
            XlsxNames.Bool((string?)transform.Attribute("flipH"), false),
            XlsxNames.Bool((string?)transform.Attribute("flipV"), false));
    }

    /// <summary>The parts of a picture cut away at each side, as shares of the whole; all zero without a crop.</summary>
    public static (double Left, double Top, double Right, double Bottom) Crop(XElement? content)
    {
        if (content is null || Child(content, "blipFill") is not { } fill || Child(fill, "srcRect") is not { } crop)
        {
            return default;
        }

        return (Number(crop, "l", 0) / 100_000.0, Number(crop, "t", 0) / 100_000.0, Number(crop, "r", 0) / 100_000.0, Number(crop, "b", 0) / 100_000.0);
    }

    /// <summary>The text a shape prints, or null when it has none.</summary>
    public static ShapeText? Text(SheetDrawing drawing)
    {
        XElement? body = Object(drawing) is { } content ? Child(content, "txBody") : null;
        List<ShapeParagraph> paragraphs = [];
        int left = MaxCharacters;
        bool any = false;
        if (body is null)
        {
            foreach (string line in (drawing.Text ?? "").Split('\n').Take(MaxParagraphs))
            {
                Add(CellHorizontalAlignment.Left, [new ShapeRun(line, null, false, false)]);
            }
        }
        else
        {
            foreach (XElement paragraph in body.Elements().Where(e => e.Name.LocalName == "p").Take(MaxParagraphs))
            {
                CellHorizontalAlignment alignment = (string?)(Child(paragraph, "pPr")?.Attribute("algn")) switch
                {
                    "ctr" => CellHorizontalAlignment.Center,
                    "r" => CellHorizontalAlignment.Right,
                    "just" or "dist" => CellHorizontalAlignment.Justify,
                    _ => CellHorizontalAlignment.Left,
                };
                List<ShapeRun> runs = [];
                foreach (XElement run in paragraph.Elements())
                {
                    XElement? format = Child(run, "rPr");
                    string? text = run.Name.LocalName switch
                    {
                        "r" or "fld" => Child(run, "t")?.Value,
                        "br" => "\n",
                        _ => null,
                    };
                    if (text is not null)
                    {
                        int size = Number(format, "sz", 0);
                        runs.Add(new ShapeRun(text, size > 0 ? Math.Clamp(size / 100.0, 1, 409) : null,
                            XlsxNames.Bool((string?)format?.Attribute("b"), false), XlsxNames.Bool((string?)format?.Attribute("i"), false)));
                    }
                }

                Add(alignment, runs);
            }
        }

        if (!any)
        {
            return null;
        }

        XElement? box = body is null ? null : Child(body, "bodyPr");
        CellVerticalAlignment anchor = (string?)box?.Attribute("anchor") switch
        {
            "ctr" => CellVerticalAlignment.Center,
            "b" => CellVerticalAlignment.Bottom,
            _ => CellVerticalAlignment.Top,
        };
        return new ShapeText(paragraphs, Inset("lIns", 91_440), Inset("tIns", 45_720), Inset("rIns", 91_440), Inset("bIns", 45_720),
            anchor, (string?)box?.Attribute("wrap") != "none");

        double Inset(string name, int usual) => SheetGrid.Emu(Math.Clamp(Number(box, name, usual), 0, 20_000_000));

        void Add(CellHorizontalAlignment alignment, List<ShapeRun> runs)
        {
            for (int i = 0; i < runs.Count; i++)
            {
                if (runs[i].Text.Length > left)
                {
                    int cut = left > 0 && char.IsHighSurrogate(runs[i].Text[left - 1]) ? left - 1 : left;
                    runs[i] = runs[i] with { Text = runs[i].Text[..cut] };
                }

                left -= runs[i].Text.Length;
                any |= !string.IsNullOrWhiteSpace(runs[i].Text);
            }

            paragraphs.Add(new ShapeParagraph(alignment, runs));
        }
    }

    private static XElement? Child(XElement element, string name)
    {
        foreach (XElement child in element.Elements())
        {
            if (child.Name.LocalName == name)
            {
                return child;
            }
        }

        return null;
    }

    private static int Number(XElement? element, string name, int usual) =>
        int.TryParse((string?)element?.Attribute(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ? value : usual;
}
