using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Odf;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>Pictures, tables and charts of a page.</summary>
internal sealed partial class OdpShapes
{
    private static readonly XName ExtendedGraphicProperties = LoExtNs + "graphic-properties";
    private static readonly XName ParagraphProperties = StyleNs + "paragraph-properties";
    private static readonly XName TextAreaVerticalAlign = DrawNs + "textarea-vertical-align";
    private static readonly XName RowsRepeated = TableNs + "number-rows-repeated";

    /// <summary>
    /// A picture frame (draw:frame with draw:image) as p:pic: the picture cropped by fo:clip, with its brightness, contrast,
    /// colour mode and transparency, and the frame's outline and shadow. A placeholder frame keeps its placeholder.
    /// </summary>
    private XElement? Picture(XElement frame, XElement image, string? presentationClass)
    {
        string href = image.Attr(XLinkNs, "href")!;
        if (part.Image(href) is not { } id)
        {
            part.Context.Warn($"The picture {href} is missing or is not a picture Egap reads.");
            return null;
        }

        (string family, string? styleName) = StyleOf(frame);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");
        XElement blip = new(A + "blip", new XAttribute(R + "embed", id));
        AddPictureEffects(blip, graphic);
        XElement blipFill = new(P + "blipFill", blip);
        if (Crop(graphic.Get(FoNs, "clip"), reader, href) is { } srcRect)
        {
            blipFill.Add(srcRect);
        }

        blipFill.Add(new XElement(A + "stretch", new XElement(A + "fillRect")));
        XElement spPr = new(P + "spPr", Transform(frame), OdpGeometry.Preset("rect"));
        if (OdpGraphics.Fill(graphic, styles, part.Image, reader) is { } fill)
        {
            spPr.Add(fill);
        }

        if (OdpGraphics.Line(graphic, styles) is { } line)
        {
            spPr.Add(line);
        }

        if (OdpGraphics.Shadow(graphic) is { } shadow)
        {
            spPr.Add(shadow);
        }

        XElement nvPicPr = NonVisual("nvPicPr", "cNvPicPr", frame, presentationClass, textBox: false);
        nvPicPr.Element(P + "cNvPicPr")!.AddFirst(new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1")));
        return new XElement(P + "pic", nvPicPr, blipFill, spPr);
    }

    /// <summary>The picture effects of draw:luminance, draw:contrast, draw:color-mode, draw:image-opacity and draw:gamma on a blip.</summary>
    private static void AddPictureEffects(XElement blip, IReadOnlyDictionary<XName, string> graphic)
    {
        if (OdpValues.Percent(graphic.Get(DrawNs, "image-opacity")) is { } opacity && opacity < 100)
        {
            blip.Add(new XElement(A + "alphaModFix", new XAttribute("amt", OdpGraphics.Thousandths(Math.Clamp(opacity, 0, 100)))));
        }

        switch (graphic.Get(DrawNs, "color-mode"))
        {
            case "greyscale":
                blip.Add(new XElement(A + "grayscl"));
                break;
            case "mono":
                blip.Add(new XElement(A + "biLevel", new XAttribute("thresh", "50000")));
                break;
            case "watermark":
                blip.Add(new XElement(A + "lum", new XAttribute("bright", "70000"), new XAttribute("contrast", "-70000")));
                return;
        }

        double brightness = OdpValues.Percent(graphic.Get(DrawNs, "luminance")) ?? 0;
        double contrast = OdpValues.Percent(graphic.Get(DrawNs, "contrast")) ?? 0;
        if (brightness != 0 || contrast != 0)
        {
            XElement lum = new(A + "lum");
            if (brightness != 0)
            {
                lum.Add(new XAttribute("bright", OdpGraphics.Thousandths(Math.Clamp(brightness, -100, 100))));
            }

            if (contrast != 0)
            {
                lum.Add(new XAttribute("contrast", OdpGraphics.Thousandths(Math.Clamp(contrast, -100, 100))));
            }

            blip.Add(lum);
        }
    }

    /// <summary>
    /// The crop of fo:clip (rect(top, right, bottom, left), lengths on the picture at its own size) as a:srcRect, in
    /// thousandths of a percent of the picture's size; null when there is none or the picture's size is unknown.
    /// </summary>
    private static XElement? Crop(string? clip, OdpReader reader, string href)
    {
        if (clip is null || !clip.StartsWith("rect(", StringComparison.Ordinal) || !clip.EndsWith(')'))
        {
            return null;
        }

        string[] parts = clip[5..^1].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4)
        {
            return null;
        }

        if (reader.NaturalSize(href) is not { } size || size.Width <= 0 || size.Height <= 0)
        {
            return null;
        }

        double? top = Length(parts[0]), right = Length(parts[1]), bottom = Length(parts[2]), left = Length(parts[3]);
        if (top is null || right is null || bottom is null || left is null || (top == 0 && right == 0 && bottom == 0 && left == 0))
        {
            return null;
        }

        static string Share(double value, double whole) => ((long)Math.Round(Math.Clamp(value / whole, -10, 10) * 100000)).ToString(CultureInfo.InvariantCulture);
        return new XElement(A + "srcRect",
            new XAttribute("l", Share(left.Value, size.Width)), new XAttribute("t", Share(top.Value, size.Height)),
            new XAttribute("r", Share(right.Value, size.Width)), new XAttribute("b", Share(bottom.Value, size.Height)));

        static double? Length(string value) => value == "auto" ? 0 : OdpValues.Points(value);
    }

    /// <summary>The longest side of a slide (56 inches) in EMUs.</summary>
    private const long MaxExtent = 51206400;

    /// <summary>
    /// A table frame (draw:frame with table:table) as a graphic frame with a:tbl: its columns and rows, merged cells, each
    /// cell's fill, borders, margins, anchoring and text, and the PowerPoint table style its template names.
    /// </summary>
    private XElement Table(XElement frame, XElement table)
    {
        List<long> columns = [];
        List<string?> columnStyles = [];
        foreach (XElement column in table.Descendants(TableNs + "table-column"))
        {
            if (column.Ancestors(TableNs + "table").First() != table)
            {
                continue;
            }

            int repeat = Math.Clamp(int.TryParse(column.Attr(TableNs, "number-columns-repeated"), out int r) ? r : 1, 1, 1000);
            long width = OdpValues.Emus(styles.Properties(part.Scope, "table-column", column.Attr(TableNs, "style-name"), StyleNs + "table-column-properties")
                .Get(StyleNs, "column-width")) ?? 0;

            // No column is wider than the largest slide, so that the widths can be added up.
            width = Math.Clamp(width, 0, MaxExtent);
            for (int i = 0; i < repeat && columns.Count < 1000; i++)
            {
                part.Context.Count();
                columns.Add(width);
                columnStyles.Add(column.Attr(TableNs, "default-cell-style-name"));
            }
        }

        // A row stands for as many rows as it says (ODF 1.3 Part 3, 19.691): each counted as it is listed, and each cell of
        // each below.
        List<XElement> rows = [];
        int columnCount = columns.Count;
        foreach (XElement row in table.Descendants(TableNs + "table-row").Where(r => r.Ancestors(TableNs + "table").First() == table))
        {
            for (int times = Math.Clamp(int.TryParse((string?)row.Attribute(RowsRepeated), out int repeated) ? repeated : 1, 1, 1000); times > 0; times--)
            {
                part.Context.Count();
                rows.Add(row);
            }

            columnCount = Math.Max(columnCount, row.Elements().Count(c => c.Name == TableNs + "table-cell" || c.Name == TableNs + "covered-table-cell"));
        }

        (XElement xfrm, long frameWidth, long frameHeight) = TransformAndSize(frame);
        while (columns.Count < columnCount)
        {
            columns.Add(0);
        }

        // Columns with no width share what the frame leaves.
        int unsized = columns.Count(w => w <= 0);
        if (unsized > 0)
        {
            long rest = Math.Max(0, frameWidth - columns.Where(w => w > 0).Sum());
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i] <= 0)
                {
                    columns[i] = Math.Max(12700, rest / unsized);
                }
            }
        }

        XElement tbl = new(A + "tbl");
        XElement tblPr = new(A + "tblPr");
        foreach ((string attribute, string flag) in new[] { ("use-first-row-styles", "firstRow"), ("use-first-column-styles", "firstCol"), ("use-last-row-styles", "lastRow"), ("use-last-column-styles", "lastCol"), ("use-banding-rows-styles", "bandRow"), ("use-banding-columns-styles", "bandCol") })
        {
            if (table.Attr(TableNs, attribute) == "true")
            {
                tblPr.Add(new XAttribute(flag, "1"));
            }
        }

        // A table that names no style is drawn with a grid; ODF's cells say what lines they have, so it gets the style without.
        string style = table.Attr(TableNs, "template-name") is { } template && Guid().IsMatch(template) ? template : Drawing.TableStyles.Plain;
        tblPr.Add(new XElement(A + "tableStyleId", style));

        tbl.Add(tblPr, new XElement(A + "tblGrid", columns.Select(w => new XElement(A + "gridCol", new XAttribute("w", w)))));

        // Every cell of the grid counts against the limit, the repeated and padded ones too: one wide row and many empty
        // ones would otherwise make rows times columns cells from a few elements.
        long rowsHeight = 0;
        List<List<(XElement Cell, bool Covered)>> grid = [];
        foreach (XElement row in rows)
        {
            List<(XElement, bool)> cells = [];
            foreach (XElement cell in row.Elements())
            {
                part.Context.Count();
                if (cell.Name != TableNs + "table-cell" && cell.Name != TableNs + "covered-table-cell")
                {
                    continue;
                }

                int repeat = Math.Clamp(int.TryParse(cell.Attr(TableNs, "number-columns-repeated"), out int r) ? r : 1, 1, 1000);
                for (int i = 0; i < repeat && cells.Count < columnCount; i++)
                {
                    if (i > 0)
                    {
                        part.Context.Count();
                    }

                    cells.Add((cell, cell.Name == TableNs + "covered-table-cell"));
                }
            }

            while (cells.Count < columnCount)
            {
                part.Context.Count();
                cells.Add((new XElement(TableNs + "table-cell"), false));
            }

            grid.Add(cells);
        }

        // Which covered cells a span covers from the left (hMerge) and which from above (vMerge).
        bool[,] horizontal = new bool[grid.Count, columnCount], vertical = new bool[grid.Count, columnCount];
        for (int r = 0; r < grid.Count; r++)
        {
            for (int c = 0; c < columnCount; c++)
            {
                // A cell a span already covers starts none of its own, and each cell a span covers counts against the limit,
                // so spans that overlap cannot multiply the work.
                (XElement cell, bool covered) = grid[r][c];
                if (covered || horizontal[r, c] || vertical[r, c])
                {
                    continue;
                }

                int across = Math.Clamp(int.TryParse(cell.Attr(TableNs, "number-columns-spanned"), out int a) ? a : 1, 1, columnCount - c);
                int down = Math.Clamp(int.TryParse(cell.Attr(TableNs, "number-rows-spanned"), out int d) ? d : 1, 1, grid.Count - r);
                for (int y = r; y < r + down; y++)
                {
                    for (int x = c; x < c + across; x++)
                    {
                        if (y == r && x == c)
                        {
                            continue;
                        }

                        part.Context.Count();
                        if (y == r)
                        {
                            horizontal[y, x] = true;
                        }
                        else
                        {
                            vertical[y, x] = true;
                            horizontal[y, x] = x > c;
                        }
                    }
                }
            }
        }

        for (int r = 0; r < grid.Count; r++)
        {
            long height = OdpValues.Emus(styles.Properties(part.Scope, "table-row", rows[r].Attr(TableNs, "style-name"), StyleNs + "table-row-properties")
                .Get(StyleNs, "row-height") ?? styles.Properties(part.Scope, "table-row", rows[r].Attr(TableNs, "style-name"), StyleNs + "table-row-properties").Get(StyleNs, "min-row-height")) ?? 0;
            height = Math.Clamp(height, 0, MaxExtent);
            string? rowStyle = rows[r].Attr(TableNs, "default-cell-style-name");
            rowsHeight += height;
            XElement tr = new(A + "tr", new XAttribute("h", height));
            for (int c = 0; c < columnCount; c++)
            {
                (XElement cell, bool covered) = grid[r][c];
                // A cell without a style takes its row's default, else its column's (ODF 1.3 Part 3, 19.619).
                XElement tc = covered ? new XElement(A + "tc")
                    : Cell(cell, cell.Attr(TableNs, "style-name") ?? rowStyle ?? (c < columnStyles.Count ? columnStyles[c] : null));
                if (!covered)
                {
                    if (int.TryParse(cell.Attr(TableNs, "number-columns-spanned"), out int across) && across > 1)
                    {
                        tc.Add(new XAttribute("gridSpan", Math.Min(across, columnCount - c)));
                    }

                    if (int.TryParse(cell.Attr(TableNs, "number-rows-spanned"), out int down) && down > 1)
                    {
                        tc.Add(new XAttribute("rowSpan", Math.Min(down, grid.Count - r)));
                    }
                }
                else
                {
                    if (horizontal[r, c])
                    {
                        tc.Add(new XAttribute("hMerge", "1"));
                    }

                    if (vertical[r, c])
                    {
                        tc.Add(new XAttribute("vMerge", "1"));
                    }

                    tc.Add(new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", new XElement(A + "endParaRPr"))), new XElement(A + "tcPr"));
                }

                tr.Add(tc);
            }

            tbl.Add(tr);
        }

        XElement graphicFrame = new(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr", CNvPr(frame), new XElement(P + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noGrp", "1"))), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", xfrm.Attributes(), xfrm.Elements()),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", PptxNames.TableUri), tbl)));
        _ = frameHeight;
        _ = rowsHeight;
        return graphicFrame;
    }

    /// <summary>A table cell (a:tc): its text, then its margins, anchoring, borders and fill.</summary>
    private XElement Cell(XElement cell, string? styleName)
    {
        IReadOnlyDictionary<XName, string> props = styles.Properties(part.Scope, "table-cell", styleName, StyleNs + "table-cell-properties");
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, "table-cell", styleName, StyleNs + "graphic-properties");

        // LibreOffice writes a cell's fill, padding and anchoring as graphic properties of its own namespace, and its borders
        // with the paragraph properties.
        if (styles.Properties(part.Scope, "table-cell", styleName, ExtendedGraphicProperties) is { Count: > 0 } extended)
        {
            Dictionary<XName, string> both = new(graphic);
            foreach ((XName name, string value) in extended)
            {
                both[name] = value;
            }

            graphic = both;
        }

        // Only looked up for a side the cell's own properties give no border.
        IReadOnlyDictionary<XName, string>? paragraph = null;
        List<XElement> paragraphs = text.Paragraphs(cell, "table-cell", styleName);
        XElement tc = new(A + "tc", new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), paragraphs));
        XElement tcPr = new(A + "tcPr");
        foreach ((string attribute, string side) in new[] { ("marL", "left"), ("marR", "right"), ("marT", "top"), ("marB", "bottom") })
        {
            if (OdpValues.Emus(props.Get(FoNs, "padding-" + side) ?? props.Get(FoNs, "padding")
                ?? graphic.Get(FoNs, "padding-" + side) ?? graphic.Get(FoNs, "padding")) is { } margin)
            {
                tcPr.Add(new XAttribute(attribute, Math.Max(0, margin)));
            }
        }

        if ((props.Get(StyleNs, "vertical-align") ?? graphic.GetValueOrDefault(TextAreaVerticalAlign)) is { } align)
        {
            tcPr.Add(new XAttribute("anchor", align switch { "middle" => "ctr", "bottom" => "b", _ => "t" }));
        }

        if (props.Get(StyleNs, "writing-mode") is "tb-rl" or "tb")
        {
            tcPr.Add(new XAttribute("vert", "vert"));
        }

        foreach ((string element, string side) in new[] { ("lnL", "left"), ("lnR", "right"), ("lnT", "top"), ("lnB", "bottom") })
        {
            if (Border(element, props.Get(FoNs, "border-" + side) ?? props.Get(FoNs, "border")
                ?? (paragraph ??= styles.Properties(part.Scope, "table-cell", styleName, ParagraphProperties)).Get(FoNs, "border-" + side)
                ?? paragraph.Get(FoNs, "border")) is { } border)
            {
                tcPr.Add(border);
            }
        }

        if (props.Get(FoNs, "background-color") is { } background)
        {
            tcPr.Add(background == "transparent" ? new XElement(A + "noFill") : OdpValues.Hex(background) is { } hex ? OdpGraphics.Solid(hex) : null);
        }
        else if (graphic.Get(DrawNs, "fill") is { } && OdpGraphics.Fill(graphic, styles, part.Image, reader) is { } fill)
        {
            tcPr.Add(fill);
        }

        tc.Add(tcPr);
        return tc;
    }

    /// <summary>A cell border (fo:border: width, style and colour) as a:lnL and the like.</summary>
    private static XElement? Border(string element, string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value == "none" || value.StartsWith("none", StringComparison.Ordinal) || value.Contains(" none", StringComparison.Ordinal) || value.Contains("hidden", StringComparison.Ordinal))
        {
            return new XElement(A + element, new XAttribute("w", 0), new XElement(A + "noFill"));
        }

        long width = 12700;
        string? color = null;
        string dash = "solid";
        string compound = "sng";
        foreach (string part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith('#'))
            {
                color = OdpValues.Hex(part);
            }
            else if (OdpValues.Emus(part) is { } w)
            {
                width = w;
            }
            else
            {
                switch (part)
                {
                    case "dashed":
                        dash = "dash";
                        break;
                    case "dotted":
                        dash = "sysDot";
                        break;
                    case "double":
                        compound = "dbl";
                        break;
                    case "thin":
                        width = 6350;
                        break;
                    case "medium":
                        width = 12700;
                        break;
                    case "thick":
                        width = 28575;
                        break;
                }
            }
        }

        return new XElement(A + element, new XAttribute("w", Math.Max(0, width)), new XAttribute("cmpd", compound),
            OdpGraphics.Solid(color ?? "000000"), new XElement(A + "prstDash", new XAttribute("val", dash)));
    }

    /// <summary>A chart object (draw:object holding an office:chart) as a chart graphic frame, or null when the object is not a chart.</summary>
    private XElement? Chart(XElement frame, XElement embedded)
    {
        // A flat file holds the chart in the draw:object, as an office:document of its own.
        string? relationship = embedded.Attr(XLinkNs, "href") is { } href ? reader.ChartPart(href, part)
            : embedded.Element(OfficeNs + "document") is { } inline ? reader.ChartPart(inline, part) : null;
        if (relationship is null)
        {
            return null;
        }

        (XElement xfrm, _, _) = TransformAndSize(frame);
        return new XElement(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr", CNvPr(frame), new XElement(P + "cNvGraphicFramePr"), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", xfrm.Attributes(), xfrm.Elements()),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", PptxNames.ChartUri),
                new XElement(ChartC + "chart", new XAttribute(XNamespace.Xmlns + "c", ChartC.NamespaceName), new XAttribute(R + "id", relationship)))));
    }

    private static readonly XNamespace ChartC = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex Guid();
}
