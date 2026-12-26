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

    /// <summary>The most grid places a table has: so many for each cell, and <see cref="SpareSpan"/> more.</summary>
    private const int PlacesPerCell = 16, SpareSpan = 256;

    /// <summary>
    /// The table a group of cells and lines (as <see cref="PptShapes"/> made it) draws, or null when it holds anything else or
    /// its grid is far larger than its cells. Each grid place counts against <paramref name="reader"/>'s limit on elements.
    /// </summary>
    public static XElement? From(XElement group, PptReader reader)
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
        long places = (long)(columns.Count - 1) * (rows.Count - 1);
        if (columns.Count < 2 || rows.Count < 2 || places > 100_000 || places > ((long)PlacesPerCell * cells.Count) + SpareSpan)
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

        reader.Count((int)places);
        Borders vertical = new(lines, vertical: true), horizontal = new(lines, vertical: false);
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
                    tr.Add(Cell(null, rows[r], rows[r + 1], columns[c], columns[c + 1], vertical, horizontal));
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
                XElement tc = Cell(shape, y, y + h, x, x + w, vertical, horizontal);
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
    private static XElement Cell(XElement? shape, long top, long bottom, long left, long right, Borders vertical, Borders horizontal)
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
            vertical.Side("lnL", left, top, bottom),
            vertical.Side("lnR", right, top, bottom),
            horizontal.Side("lnT", top, left, right),
            horizontal.Side("lnB", bottom, left, right));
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

    /// <summary>The index of the edge nearest <paramref name="value"/>, the lower of two as near.</summary>
    private static int Index(List<long> edges, long value)
    {
        int at = edges.BinarySearch(value);
        if (at >= 0)
        {
            return at;
        }

        at = ~at;
        return at == 0 ? 0 : at == edges.Count || value - edges[at - 1] <= edges[at] - value ? at - 1 : at;
    }

    private static (long, long) Point(XElement? element, string first, string second) =>
        (Long(element?.Attribute(first)), Long(element?.Attribute(second)));

    private static long Long(XAttribute? attribute) =>
        attribute is not null && long.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;

    /// <summary>The border lines of one direction, sorted by where they are, so that a side looks at those near it only.</summary>
    private sealed class Borders
    {
        private readonly (long At, long From, long To, int Order, XElement Line)[] lines;

        public Borders(List<(long X, long Y, long W, long H, XElement Line)> all, bool vertical)
        {
            lines = [.. all.Select((l, order) => (l, order))
                .Where(e => (vertical ? e.l.W : e.l.H) <= Tolerance)
                .Select(e => vertical ? (At: e.l.X + (e.l.W / 2), From: e.l.Y, To: e.l.Y + e.l.H, Order: e.order, e.l.Line) : (At: e.l.Y + (e.l.H / 2), From: e.l.X, To: e.l.X + e.l.W, Order: e.order, e.l.Line))
                .OrderBy(e => e.At)];
        }

        /// <summary>The line on a cell's side (at <paramref name="at"/>, from <paramref name="from"/> to <paramref name="to"/>) as its border, or none.</summary>
        public XElement Side(string name, long at, long from, long to)
        {
            long middle = from + ((to - from) / 2);
            int low = 0, high = lines.Length;
            while (low < high)
            {
                int half = (low + high) / 2;
                if (lines[half].At < at - Tolerance)
                {
                    low = half + 1;
                }
                else
                {
                    high = half;
                }
            }

            // The first in drawing order of those that fit.
            XElement? line = null;
            int order = int.MaxValue;
            for (int i = low; i < lines.Length && lines[i].At <= at + Tolerance; i++)
            {
                if (lines[i].From <= middle && lines[i].To >= middle && lines[i].Order < order)
                {
                    (order, line) = (lines[i].Order, lines[i].Line);
                }
            }

            return line is null
                ? new XElement(A + name, new XElement(A + "noFill"))
                : new XElement(A + name, line.Attributes(), line.Elements().Select(e => new XElement(e)));
        }
    }
}
