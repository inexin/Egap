using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.DrawingML;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Odp;

/// <summary>The writer's tables: table:table in a draw:frame, each cell with its style's look worked out.</summary>
internal sealed partial class OdpWriter
{
    private static readonly (string Attribute, string Flag)[] TableFlags =
    [
        ("use-first-row-styles", "firstRow"), ("use-last-row-styles", "lastRow"), ("use-first-column-styles", "firstCol"),
        ("use-last-column-styles", "lastCol"), ("use-banding-rows-styles", "bandRow"), ("use-banding-columns-styles", "bandCol"),
    ];

    /// <summary>
    /// A table as draw:frame with table:table: its columns and rows at their sizes, its merged cells, and each cell's fill,
    /// borders, margins and text as its table style and own properties give them, with the style's id as the template name.
    /// </summary>
    private XElement? Table(GraphicFrame frame, SlideTable table, Sheet sheet, Box box)
    {
        XElement tbl = table.Element;
        XElement? tblPr = tbl.Element(A + "tblPr");
        int rows = table.Rows.Count, columns = table.Columns.Count;
        if (rows == 0 || columns == 0)
        {
            return null;
        }

        string? styleId = (string?)tblPr?.Element(A + "tableStyleId") ?? TableStyles.Default(deck);
        XElement? style = tblPr?.Element(A + "tableStyle") ?? TableStyles.Find(deck, styleId);
        SlideRenderer.TableLook look = new(tblPr, rows, columns);

        // The style's id as the template name, as PowerPoint writes it: PowerPoint reads no cell fills from ODP and draws the
        // style it names instead (in its own default theme); other readers take each cell's look as written.
        XElement element = new(TableNs + "table");
        if (styleId is { Length: > 0 } && tblPr?.Element(A + "tableStyle") is null)
        {
            element.Add(new XAttribute(TableNs + "template-name", styleId));
        }

        foreach ((string attribute, string flag) in TableFlags)
        {
            element.Add(new XAttribute(TableNs + attribute, PptxNames.Bool(tblPr, flag) ? "true" : "false"));
        }

        foreach (SlideTableColumn column in table.Columns)
        {
            element.Add(new XElement(TableNs + "table-column", new XAttribute(TableNs + "style-name",
                sheet.Styles.Style("table-column", new XElement(StyleNs + "table-column-properties", new XAttribute(StyleNs + "column-width", In(column.Width)))))));
        }

        double height = 0;
        for (int r = 0; r < rows; r++)
        {
            SlideTableRow row = table.Rows[r];
            long rowHeight = PptxNames.Long(row.Element, "h") ?? 0;
            height += rowHeight;
            XElement rowElement = new(TableNs + "table-row", new XAttribute(TableNs + "style-name",
                sheet.Styles.Style("table-row", new XElement(StyleNs + "table-row-properties", new XAttribute(StyleNs + "row-height", In(rowHeight))))));
            for (int c = 0; c < columns; c++)
            {
                SlideTableCell? cell = c < row.Cells.Count ? row.Cells[c] : null;
                if (cell is null)
                {
                    // The cells a row does not have, written as one that repeats: the grid may be far larger than the rows.
                    XElement missing = new(TableNs + "table-cell", new XElement(TextNs + "p"));
                    if (columns - c > 1)
                    {
                        missing.Add(new XAttribute(TableNs + "number-columns-repeated", columns - c));
                    }

                    rowElement.Add(missing);
                    break;
                }

                if (cell.IsCoveredHorizontally || cell.IsCoveredVertically)
                {
                    rowElement.Add(new XElement(TableNs + "covered-table-cell"));
                    continue;
                }

                int rowSpan = Math.Min(cell.RowSpan, rows - r), columnSpan = Math.Min(cell.ColumnSpan, columns - c);
                SlideRenderer.TableCellLook cellLook = SlideRenderer.Resolve(style, look, cell.Element, r, c, rowSpan, columnSpan, sheet.Theme);
                rowElement.Add(Cell(cell.Element, cellLook, rowSpan, columnSpan, sheet, frame.Owner.PartName));
            }

            element.Add(rowElement);
        }

        double width = table.Columns.Sum(c => (double)c.Width);
        Box placed = box with { Width = width, Height = Math.Max(height, box.Height) };
        XElement result = new(DrawNs + "frame",
            new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", new XElement(StyleNs + "graphic-properties",
                new XAttribute(DrawNs + "fill", "none"), new XAttribute(DrawNs + "stroke", "none")))),
            new XAttribute(DrawNs + "name", frame.Name),
            new XAttribute(DrawNs + "id", NewId()));
        Position(result, placed, box.Rotation);
        result.Add(element, Titles(frame));
        return result;
    }

    /// <summary>A table cell: its style (fill, borders, margins, anchoring, direction) and its text.</summary>
    private XElement Cell(XElement tc, SlideRenderer.TableCellLook look, int rowSpan, int columnSpan, Sheet sheet, string ownerPart)
    {
        XElement? tcPr = tc.Element(A + "tcPr");
        XElement cellProperties = new(StyleNs + "table-cell-properties",
            new XAttribute(StyleNs + "vertical-align", (string?)tcPr?.Attribute("anchor") switch { "ctr" => "middle", "b" => "bottom", _ => "top" }),
            new XAttribute(FoNs + "padding-top", In(PptxNames.Long(tcPr, "marT") ?? 45720)),
            new XAttribute(FoNs + "padding-bottom", In(PptxNames.Long(tcPr, "marB") ?? 45720)),
            new XAttribute(FoNs + "padding-left", In(PptxNames.Long(tcPr, "marL") ?? 91440)),
            new XAttribute(FoNs + "padding-right", In(PptxNames.Long(tcPr, "marR") ?? 91440)));
        foreach ((string side, SlideRenderer.TableBorder? border) in new[] { ("left", look.Left), ("right", look.Right), ("top", look.Top), ("bottom", look.Bottom) })
        {
            cellProperties.Add(new XAttribute(FoNs + "border-" + side, Border(border, sheet.Theme)));
        }

        XElement graphic = new(StyleNs + "graphic-properties");
        if (look.Fill is { } fill)
        {
            Fill(graphic, fill, look.FillPlaceholder, sheet, ownerPart);
            if (fill.Name == A + "solidFill" && DrawingColors.Resolve(fill, sheet.Theme, look.FillPlaceholder) is { } solid && solid.A == 255)
            {
                cellProperties.Add(new XAttribute(FoNs + "background-color", Hex(solid)));
            }
        }
        else
        {
            graphic.Add(new XAttribute(DrawNs + "fill", "none"));
            cellProperties.Add(new XAttribute(FoNs + "background-color", "transparent"));
        }

        // The borders on the paragraph properties too, where ODF presentation readers other than PowerPoint look for them.
        XElement paragraph = new(StyleNs + "paragraph-properties",
            cellProperties.Attributes().Where(a => a.Name.LocalName.StartsWith("border-", StringComparison.Ordinal)).Select(a => new XAttribute(a)),
            new XAttribute(StyleNs + "writing-mode", (string?)tcPr?.Attribute("vert") is "vert" or "eaVert" ? "tb-rl" : "lr-tb"));
        XElement cell = new(TableNs + "table-cell", new XAttribute(TableNs + "style-name", sheet.Styles.Style("table-cell", cellProperties, graphic, paragraph)));
        if (columnSpan > 1)
        {
            cell.Add(new XAttribute(TableNs + "number-columns-spanned", columnSpan));
        }

        if (rowSpan > 1)
        {
            cell.Add(new XAttribute(TableNs + "number-rows-spanned", rowSpan));
        }

        XElement body = new(A + "bodyPr", new XAttribute("lIns", 0), new XAttribute("rIns", 0), new XAttribute("tIns", 0), new XAttribute("bIns", 0), new XAttribute("wrap", "square"));
        XElement textBody = tc.Element(A + "txBody") ?? new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "p"));
        TextFrame frame = new(textBody, body, look.Text, null, deck.Main.Root.Element(P + "defaultTextStyle"), sheet.Theme, slideFonts, sheet.Fields);
        List<XElement> text = TextContent(frame, sheet);
        cell.Add(text.Count > 0 ? text : [new XElement(TextNs + "p")]);
        return cell;
    }

    /// <summary>A cell border as fo:border: its width, solid or double, and colour; none when it has none.</summary>
    private static string Border(SlideRenderer.TableBorder? border, Theme theme)
    {
        if (border?.Line is not { } line || DrawingFills.Kind(line) is null or "noFill")
        {
            return "none";
        }

        double width = Math.Max(1, PptxNames.Long(line, "w") ?? 12700);
        Rgba8 color = DrawingColors.Resolve(line.Element(A + "solidFill"), theme, border.Placeholder) ?? new Rgba8(0, 0, 0, 255);
        string kind = (string?)line.Attribute("cmpd") is "dbl" or "thickThin" or "thinThick" ? "double" : "solid";
        return $"{In(width)} {kind} {Hex(color)}";
    }
}
