using System.Globalization;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>
/// A table PowerPoint 97-2003 stored as a group of shapes ([MS-ODRAW] 2.3.4.36 tableProperties, TABLEFLAGS.fIsTable): its
/// cells are rectangles with their text, its borders lines along their edges. Made a DrawingML table: the cells' edges give
/// the grid, a cell over more than one column or row spans them, each side takes the line on it, and each cell its fill,
/// margins and text.
/// </summary>
internal static class PptTable
{
    private const string TableUri = "http://schemas.openxmlformats.org/drawingml/2006/table";

    /// <summary>The largest gap between two edges that are the same grid line, in EMUs (two master units).</summary>
    private const long Tolerance = 3175;

    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;

    /// <summary>The table a group of cells and lines (as <see cref="PptShapes"/> made it) draws, or null when it holds anything else.</summary>
    public static XElement? From(XElement group)
    {
        XElement? xfrm = group.Element(P + "grpSpPr")?.Element(A + "xfrm");
        if (xfrm is null || xfrm.Attribute("rot") is not null || xfrm.Attribute("flipH") is not null || xfrm.Attribute("flipV") is not null)
        {
            return null;
        }

        (long offX, long offY) = Point(xfrm.Element(A + "off"), "x", "y");
        (long extX, long extY) = Point(xfrm.Element(A + "ext"), "cx", "cy");
        (long chOffX, long chOffY) = Point(xfrm.Element(A + "chOff"), "x", "y");
        (long chExtX, long chExtY) = Point(xfrm.Element(A + "chExt"), "cx", "cy");
        double sx = chExtX > 0 ? extX / (double)chExtX : 1, sy = chExtY > 0 ? extY / (double)chExtY : 1;

        List<(long X, long Y, long W, long H, XElement Shape)> cells = [];
        List<(long X, long Y, long W, long H, XElement Line)> lines = [];
        foreach (XElement member in group.Elements().Skip(2))
        {
            XElement? spPr = member.Element(P + "spPr");
            XElement? box = spPr?.Element(A + "xfrm");
            if (box is null || box.Attribute("rot") is not null)
            {
                return null;
            }

            (long x, long y) = Point(box.Element(A + "off"), "x", "y");
            (long w, long h) = Point(box.Element(A + "ext"), "cx", "cy");
            x = offX + (long)Math.Round((x - chOffX) * sx);
            y = offY + (long)Math.Round((y - chOffY) * sy);
            w = (long)Math.Round(w * sx);
            h = (long)Math.Round(h * sy);
            string? preset = spPr!.Element(A + "prstGeom")?.Attribute("prst")?.Value;
            if (member.Name == P + "cxnSp" || preset == "line")
            {
                lines.Add((x, y, w, h, spPr.Element(A + "ln") ?? new XElement(A + "ln")));
            }
            else if (member.Name == P + "sp" && preset is "rect" or null && spPr.Element(A + "custGeom") is null)
            {
                cells.Add((x, y, w, h, member));
            }
            else
            {
                return null;
            }
        }

        if (cells.Count == 0)
        {
            return null;
        }

        List<long> columns = Edges(cells.SelectMany(c => (long[])[c.X, c.X + c.W]));
        List<long> rows = Edges(cells.SelectMany(c => (long[])[c.Y, c.Y + c.H]));
        if (columns.Count < 2 || rows.Count < 2 || (long)(columns.Count - 1) * (rows.Count - 1) > 100_000)
        {
            return null;
        }

        // Each cell's place in the grid; a cell that overlaps another's place leaves the shapes a group.
        int[,] owner = new int[rows.Count - 1, columns.Count - 1];
        for (int i = 0; i < cells.Count; i++)
        {
            (long x, long y, long w, long h, _) = cells[i];
            int c0 = Index(columns, x), c1 = Index(columns, x + w), r0 = Index(rows, y), r1 = Index(rows, y + h);
            if (c1 <= c0 || r1 <= r0)
            {
                return null;
            }

            for (int r = r0; r < r1; r++)
            {
                for (int c = c0; c < c1; c++)
                {
                    if (owner[r, c] != 0)
                    {
                        return null;
                    }

                    owner[r, c] = i + 1;
                }
            }
        }

        XElement grid = new(A + "tblGrid");
        for (int c = 0; c + 1 < columns.Count; c++)
        {
            grid.Add(new XElement(A + "gridCol", new XAttribute("w", columns[c + 1] - columns[c])));
        }

        XElement table = new(A + "tbl", new XElement(A + "tblPr"), grid);
        for (int r = 0; r + 1 < rows.Count; r++)
        {
            XElement tr = new(A + "tr", new XAttribute("h", rows[r + 1] - rows[r]));
            for (int c = 0; c + 1 < columns.Count; c++)
            {
                int index = owner[r, c] - 1;
                if (index < 0)
                {
                    // A place no cell covers: an empty cell without borders.
                    tr.Add(Cell(null, rows[r], rows[r + 1], columns[c], columns[c + 1], lines));
                    continue;
                }

                (long x, long y, long w, long h, XElement shape) = cells[index];
                int c0 = Index(columns, x), r0 = Index(rows, y);
                if (c != c0 || r != r0)
                {
                    tr.Add(new XElement(A + "tc", c != c0 ? new XAttribute("hMerge", "1") : null, r != r0 ? new XAttribute("vMerge", "1") : null, EmptyText(), new XElement(A + "tcPr")));
                    continue;
                }

                int span = Index(columns, x + w) - c0, rowSpan = Index(rows, y + h) - r0;
                XElement tc = Cell(shape, y, y + h, x, x + w, lines);
                if (span > 1)
                {
                    tc.Add(new XAttribute("gridSpan", span));
                }

                if (rowSpan > 1)
                {
                    tc.Add(new XAttribute("rowSpan", rowSpan));
                }

                tr.Add(tc);
            }

            table.Add(tr);
        }

        XElement nv = group.Element(P + "nvGrpSpPr")!;
        return new XElement(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr", new XElement(nv.Element(P + "cNvPr")!), new XElement(P + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noGrp", "1"))), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", new XElement(A + "off", new XAttribute("x", columns[0]), new XAttribute("y", rows[0])),
                new XElement(A + "ext", new XAttribute("cx", columns[^1] - columns[0]), new XAttribute("cy", rows[^1] - rows[0]))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", TableUri), table)));
    }

    /// <summary>A cell: the shape's text, margins and anchor, the lines along its four sides, and the shape's fill.</summary>
    private static XElement Cell(XElement? shape, long top, long bottom, long left, long right, List<(long X, long Y, long W, long H, XElement Line)> lines)
    {
        XElement? txBody = shape?.Element(P + "txBody");
        XElement? bodyPr = txBody?.Element(A + "bodyPr");
        XElement tcPr = new(A + "tcPr");
        foreach ((string attribute, string margin) in (ReadOnlySpan<(string, string)>)[("lIns", "marL"), ("rIns", "marR"), ("tIns", "marT"), ("bIns", "marB")])
        {
            if (bodyPr?.Attribute(attribute) is { } inset)
            {
                tcPr.Add(new XAttribute(margin, inset.Value));
            }
        }

        if (bodyPr?.Attribute("anchor") is { Value: "t" or "ctr" or "b" } anchor)
        {
            tcPr.Add(new XAttribute("anchor", anchor.Value));
        }

        tcPr.Add(
            Side("lnL", lines, vertical: true, left, top, bottom),
            Side("lnR", lines, vertical: true, right, top, bottom),
            Side("lnT", lines, vertical: false, top, left, right),
            Side("lnB", lines, vertical: false, bottom, left, right));
        XElement? spPr = shape?.Element(P + "spPr");
        if (spPr?.Elements().FirstOrDefault(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill") is { } fill)
        {
            tcPr.Add(new XElement(fill));
        }
        else
        {
            tcPr.Add(new XElement(A + "noFill"));
        }

        XElement body = txBody is null ? EmptyText() : new XElement(A + "txBody", txBody.Elements().Select(e => new XElement(e)));
        return new XElement(A + "tc", body, tcPr);
    }

    /// <summary>The line on a cell's side (at <paramref name="at"/>, from <paramref name="from"/> to <paramref name="to"/>) as its border, or none.</summary>
    private static XElement Side(string name, List<(long X, long Y, long W, long H, XElement Line)> lines, bool vertical, long at, long from, long to)
    {
        long middle = from + ((to - from) / 2);
        foreach ((long x, long y, long w, long h, XElement line) in lines)
        {
            bool fits = vertical
                ? w <= Tolerance && Math.Abs(x + (w / 2) - at) <= Tolerance && y <= middle && y + h >= middle
                : h <= Tolerance && Math.Abs(y + (h / 2) - at) <= Tolerance && x <= middle && x + w >= middle;
            if (fits)
            {
                XElement border = new(A + name, line.Attributes(), line.Elements().Select(e => new XElement(e)));
                return border;
            }
        }

        return new XElement(A + name, new XElement(A + "noFill"));
    }

    private static XElement EmptyText() => new(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p"));

    /// <summary>The distinct edges, those closer than <see cref="Tolerance"/> taken as one.</summary>
    private static List<long> Edges(IEnumerable<long> values)
    {
        List<long> edges = [];
        foreach (long value in values.Order())
        {
            if (edges.Count == 0 || value - edges[^1] > Tolerance)
            {
                edges.Add(value);
            }
        }

        return edges;
    }

    /// <summary>The index of the edge nearest <paramref name="value"/>.</summary>
    private static int Index(List<long> edges, long value)
    {
        int best = 0;
        for (int i = 1; i < edges.Count; i++)
        {
            if (Math.Abs(edges[i] - value) < Math.Abs(edges[best] - value))
            {
                best = i;
            }
        }

        return best;
    }

    private static (long, long) Point(XElement? element, string first, string second) =>
        (Long(element?.Attribute(first)), Long(element?.Attribute(second)));

    private static long Long(XAttribute? attribute) =>
        attribute is not null && long.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
}
