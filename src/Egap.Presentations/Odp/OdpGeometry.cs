using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// Shape outlines as DrawingML geometry (ECMA-376 Part 1, 20.1.9): an enhanced geometry's path evaluated with its equations
/// and modifiers (ODF 1.3 Part 3, 19.145 draw:enhanced-path and 19.170 draw:formula), an SVG path (draw:path's svg:d), a
/// polygon's points, or a preset by the shape type's name when the shape has no path of its own.
/// </summary>
internal static class OdpGeometry
{
    private static readonly XNamespace A = PptxNames.A;

    /// <summary>Kappa, the control distance of a cubic Bézier quarter ellipse, as a share of the radius.</summary>
    private const double Kappa = 0.5522847498307936;

    /// <summary>
    /// The geometry of a draw:custom-shape: a custGeom from its enhanced path, or a prstGeom by its type; also its text
    /// rectangle in the shape's own EMUs when the geometry names one, and whether it mirrors.
    /// </summary>
    public static XElement CustomShape(XElement geometry, long width, long height, out (long L, long T, long R, long B)? textArea)
    {
        textArea = null;
        string? path = geometry.Attr(DrawNs, "enhanced-path");
        string type = geometry.Attr(DrawNs, "type") ?? "non-primitive";
        if (string.IsNullOrWhiteSpace(path))
        {
            return Preset(PresetOf(type));
        }

        (double x, double y, double w, double h) = ViewBox(geometry.Attr(SvgNs, "viewBox")) ?? (0, 0, 21600, 21600);
        Evaluator evaluator;
        List<PathOp> ops;
        try
        {
            evaluator = new(geometry, x, y, w, h, width, height);
            ops = EnhancedPath(path, evaluator);
        }
        catch (FormatException)
        {
            return Preset(PresetOf(type));
        }

        if (geometry.Attr(DrawNs, "text-areas") is { } areas)
        {
            // A text area whose formulas do not evaluate is left out: the text takes the whole shape.
            try
            {
                double[] values = [.. Tokens(areas).Take(4).Select(evaluator.Value)];
                if (values.Length == 4 && w > 0 && h > 0)
                {
                    textArea = (Scale(values[0] - x, w, width), Scale(values[1] - y, h, height), Scale(values[2] - x, w, width), Scale(values[3] - y, h, height));
                }
            }
            catch (FormatException)
            {
                textArea = null;
            }
        }

        return Custom(ops, x, y, w, h, textArea);
    }

    /// <summary>A custGeom from an SVG path (svg:d) in the viewBox's space.</summary>
    public static XElement? SvgPath(string? data, string? viewBox, long width, long height)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return null;
        }

        (double x, double y, double w, double h) = OutlineBox(viewBox) ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        try
        {
            return Custom(Svg(data), x, y, w, h, null);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The box of an SVG path's points and control points, and where it starts; null when it cannot be read or is empty.</summary>
    public static (double Left, double Top, double Right, double Bottom, double StartX, double StartY)? PathBounds(string data)
    {
        List<PathOp> ops;
        try
        {
            ops = Svg(data);
        }
        catch (FormatException)
        {
            return null;
        }

        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (PathOp op in ops)
        {
            for (int i = 0; i + 1 < op.Values.Length; i += 2)
            {
                left = Math.Min(left, op.Values[i]);
                right = Math.Max(right, op.Values[i]);
                top = Math.Min(top, op.Values[i + 1]);
                bottom = Math.Max(bottom, op.Values[i + 1]);
            }
        }

        return left > right ? null : (left, top, right, bottom, ops[0].Values[0], ops[0].Values[1]);
    }

    /// <summary>A custGeom of a polygon or polyline's points (svg:points) in the viewBox's space.</summary>
    public static XElement? Points(string? points, string? viewBox, long width, long height, bool closed)
    {
        double[] numbers = [.. Numbers(points ?? "")];
        if (numbers.Length < 4)
        {
            return null;
        }

        (double x, double y, double w, double h) = OutlineBox(viewBox) ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        List<PathOp> ops = [new('M', [numbers[0], numbers[1]])];
        for (int i = 2; i + 1 < numbers.Length; i += 2)
        {
            ops.Add(new('L', [numbers[i], numbers[i + 1]]));
        }

        if (closed)
        {
            ops.Add(new('Z', []));
        }
        else
        {
            ops.Add(new('F', []));
        }

        return Custom(ops, x, y, w, h, null);
    }

    /// <summary>A preset geometry (a:prstGeom) with its default adjustments.</summary>
    public static XElement Preset(string preset, params (string Name, long Value)[] adjustments)
    {
        return new XElement(A + "prstGeom", new XAttribute("prst", preset),
            new XElement(A + "avLst", adjustments.Select(a => new XElement(A + "gd", new XAttribute("name", a.Name), new XAttribute("fmla", "val " + a.Value.ToString(CultureInfo.InvariantCulture))))));
    }

    /// <summary>The DrawingML preset for an ODF shape type name: the "ooxml-" names and the common predefined shapes.</summary>
    public static string PresetOf(string type)
    {
        if (type.StartsWith("ooxml-", StringComparison.Ordinal) && type.Length > 6)
        {
            return type[6..];
        }

        return type switch
        {
            "ellipse" or "circle" => "ellipse",
            "round-rectangle" or "round-square" => "roundRect",
            "isosceles-triangle" => "triangle",
            "right-triangle" => "rtTriangle",
            "trapezoid" => "trapezoid",
            "diamond" => "diamond",
            "parallelogram" => "parallelogram",
            "pentagon" => "pentagon",
            "hexagon" => "hexagon",
            "octagon" => "octagon",
            "cross" => "plus",
            "ring" => "donut",
            "block-arc" => "blockArc",
            "can" => "can",
            "cube" => "cube",
            "paper" => "foldedCorner",
            "smiley" => "smileyFace",
            "sun" => "sun",
            "moon" => "moon",
            "heart" => "heart",
            "lightning" => "lightningBolt",
            "star4" => "star4",
            "star5" => "star5",
            "star6" => "star6",
            "star8" => "star8",
            "star12" => "star12",
            "star24" => "star24",
            "right-arrow" => "rightArrow",
            "left-arrow" => "leftArrow",
            "up-arrow" => "upArrow",
            "down-arrow" => "downArrow",
            "left-right-arrow" => "leftRightArrow",
            "up-down-arrow" => "upDownArrow",
            "circular-arrow" => "circularArrow",
            "chevron" => "chevron",
            "pentagon-right" => "homePlate",
            "frame" => "frame",
            "rectangular-callout" => "wedgeRectCallout",
            "round-rectangular-callout" => "wedgeRoundRectCallout",
            "round-callout" => "wedgeEllipseCallout",
            "cloud-callout" => "cloudCallout",
            "cloud" => "cloud",
            "flowchart-process" => "flowChartProcess",
            "flowchart-decision" => "flowChartDecision",
            "flowchart-terminator" => "flowChartTerminator",
            "flowchart-data" => "flowChartInputOutput",
            "flowchart-document" => "flowChartDocument",
            "flowchart-connector" => "flowChartConnector",
            "flowchart-alternate-process" => "flowChartAlternateProcess",
            "flowchart-predefined-process" => "flowChartPredefinedProcess",
            "flowchart-manual-input" => "flowChartManualInput",
            "flowchart-preparation" => "flowChartPreparation",
            "line" => "line",
            _ => "rect",
        };
    }

    /// <summary>A viewBox ("x y width height"), or null.</summary>
    public static (double X, double Y, double Width, double Height)? ViewBox(string? value)
    {
        double[] numbers = [.. Numbers(value ?? "")];
        return numbers.Length == 4 && numbers[2] > 0 && numbers[3] > 0 ? (numbers[0], numbers[1], numbers[2], numbers[3]) : null;
    }

    /// <summary>
    /// The viewBox of an outline, or null. A level or upright line's box has no height or width: that side counts as one,
    /// so that the other keeps its scale.
    /// </summary>
    private static (double X, double Y, double Width, double Height)? OutlineBox(string? value)
    {
        double[] numbers = [.. Numbers(value ?? "")];
        return numbers.Length == 4 && numbers[2] >= 0 && numbers[3] >= 0 && numbers[2] + numbers[3] > 0
            ? (numbers[0], numbers[1], numbers[2] == 0 ? 1 : numbers[2], numbers[3] == 0 ? 1 : numbers[3])
            : null;
    }

    private static long Scale(double value, double span, long size) => (long)Math.Round(value / span * size);

    /// <summary>The numbers of a list separated by spaces or commas.</summary>
    private static IEnumerable<double> Numbers(string text)
    {
        foreach (string token in text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            {
                yield return number;
            }
        }
    }

    private static string[] Tokens(string text) => text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A path command and its parameters, in path space; the letters are the enhanced path's.</summary>
    private sealed record PathOp(char Command, double[] Values);

    /// <summary>The commands of an enhanced path, its parameters evaluated, in its own letters.</summary>
    private static List<PathOp> EnhancedPath(string path, Evaluator evaluator)
    {
        List<PathOp> ops = [];
        char command = 'M';
        List<double> values = [];
        int count = 0;

        void Flush()
        {
            int arity = Arity(command);
            if (arity == 0)
            {
                ops.Add(new(command, []));
                return;
            }

            for (int i = 0; i + arity <= values.Count; i += arity)
            {
                // A moveto's further pairs are linetos, as in SVG.
                char each = command == 'M' && i > 0 ? 'L' : command;
                ops.Add(new(each, values.GetRange(i, arity).ToArray()));
            }
        }

        bool pending = false;
        foreach (string token in PathTokens(path))
        {
            if (++count > 100_000)
            {
                throw new FormatException("The path is too long.");
            }

            if (token.Length == 1 && char.IsAsciiLetter(token[0]) && token[0] is not ('e' or 'E'))
            {
                if (pending)
                {
                    Flush();
                }

                command = char.ToUpperInvariant(token[0]);
                values.Clear();
                pending = true;
                if (Arity(command) == 0)
                {
                    Flush();
                    pending = false;
                }

                continue;
            }

            values.Add(evaluator.Value(token));
        }

        if (pending)
        {
            Flush();
        }

        return ops;
    }

    private static int Arity(char command) => command switch
    {
        'M' or 'L' or 'X' or 'Y' => 2,
        'C' => 6,
        'Q' => 4,
        'A' or 'B' or 'W' or 'V' => 8,
        'T' or 'U' => 6,
        'G' => 4,
        _ => 0,
    };

    /// <summary>A path's tokens: command letters, and parameters (numbers, ?name and $n references).</summary>
    private static IEnumerable<string> PathTokens(string path)
    {
        int i = 0;
        while (i < path.Length)
        {
            char c = path[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            int start = i;
            if (c is '?' or '$')
            {
                i++;
                while (i < path.Length && (char.IsAsciiLetterOrDigit(path[i]) || path[i] == '_'))
                {
                    i++;
                }

                yield return path[start..i];
                continue;
            }

            if (char.IsAsciiLetter(c))
            {
                i++;
                yield return path[start..i];
                continue;
            }

            if (char.IsAsciiDigit(c) || c is '-' or '+' or '.')
            {
                i++;
                while (i < path.Length && (char.IsAsciiDigit(path[i]) || path[i] == '.' || ((path[i] is 'e' or 'E') && i + 1 < path.Length && (char.IsAsciiDigit(path[i + 1]) || path[i + 1] is '-' or '+'))
                    || ((path[i] is '-' or '+') && path[i - 1] is 'e' or 'E')))
                {
                    i++;
                }

                yield return path[start..i];
                continue;
            }

            throw new FormatException($"The path holds '{c}'.");
        }
    }

    /// <summary>The ops of an SVG path (SVG 1.1, 8.3), absolute, as enhanced path letters (M, L, C, Q, Z and arcs as curves).</summary>
    private static List<PathOp> Svg(string data)
    {
        List<PathOp> ops = [];
        List<string> tokens = [.. SvgTokens(data)];
        int i = 0;
        char command = 'M';
        double cx = 0, cy = 0, sx = 0, sy = 0, lastControlX = 0, lastControlY = 0;
        char last = ' ';

        double Next()
        {
            if (i >= tokens.Count || !double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                throw new FormatException("The SVG path ends early.");
            }

            i++;
            return value;
        }

        bool HasNumber() => i < tokens.Count && !(tokens[i].Length == 1 && char.IsAsciiLetter(tokens[i][0]));

        // An arc's flags are one digit each and need nothing after them (SVG 1.1, 8.3.9): "0110 10" is 0, 1 and 10 10, and
        // after the second even a point starts the next number: "00.5.5" is 0, 0, .5 and .5.
        bool Flag(bool second = false)
        {
            if (i < tokens.Count && tokens[i] is ['0' or '1', ..] token && (token.Length == 1 || second || token[1] != '.'))
            {
                if (token.Length == 1)
                {
                    i++;
                }
                else
                {
                    tokens[i] = token[1..];
                }

                return token[0] == '1';
            }

            return Next() != 0;
        }

        while (i < tokens.Count)
        {
            if (ops.Count > 100_000)
            {
                throw new FormatException("The path is too long.");
            }

            if (tokens[i].Length == 1 && char.IsAsciiLetter(tokens[i][0]))
            {
                command = tokens[i][0];
                i++;
            }
            else if (last == ' ')
            {
                throw new FormatException("The SVG path does not start with a command.");
            }
            else if (last == 'Z')
            {
                // Only a command may follow one that takes no numbers (SVG 1.1, 8.3.3).
                throw new FormatException("The SVG path has a number after Z.");
            }

            bool relative = char.IsLower(command);
            char upper = char.ToUpperInvariant(command);
            double ox = relative ? cx : 0, oy = relative ? cy : 0;
            switch (upper)
            {
                case 'M':
                    cx = ox + Next();
                    cy = oy + Next();
                    sx = cx;
                    sy = cy;
                    ops.Add(new('M', [cx, cy]));
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    cx = ox + Next();
                    cy = oy + Next();
                    ops.Add(new('L', [cx, cy]));
                    break;
                case 'H':
                    cx = ox + Next();
                    ops.Add(new('L', [cx, cy]));
                    break;
                case 'V':
                    cy = (relative ? cy : 0) + Next();
                    ops.Add(new('L', [cx, cy]));
                    break;
                case 'C':
                    {
                        double x1 = ox + Next(), y1 = oy + Next(), x2 = ox + Next(), y2 = oy + Next();
                        cx = ox + Next();
                        cy = oy + Next();
                        ops.Add(new('C', [x1, y1, x2, y2, cx, cy]));
                        lastControlX = x2;
                        lastControlY = y2;
                        break;
                    }

                case 'S':
                    {
                        double x1 = last is 'C' or 'S' ? (2 * cx) - lastControlX : cx;
                        double y1 = last is 'C' or 'S' ? (2 * cy) - lastControlY : cy;
                        double x2 = ox + Next(), y2 = oy + Next();
                        cx = ox + Next();
                        cy = oy + Next();
                        ops.Add(new('C', [x1, y1, x2, y2, cx, cy]));
                        lastControlX = x2;
                        lastControlY = y2;
                        break;
                    }

                case 'Q':
                    {
                        double x1 = ox + Next(), y1 = oy + Next();
                        cx = ox + Next();
                        cy = oy + Next();
                        ops.Add(new('Q', [x1, y1, cx, cy]));
                        lastControlX = x1;
                        lastControlY = y1;
                        break;
                    }

                case 'T':
                    {
                        double x1 = last is 'Q' or 'T' ? (2 * cx) - lastControlX : cx;
                        double y1 = last is 'Q' or 'T' ? (2 * cy) - lastControlY : cy;
                        cx = ox + Next();
                        cy = oy + Next();
                        ops.Add(new('Q', [x1, y1, cx, cy]));
                        lastControlX = x1;
                        lastControlY = y1;
                        break;
                    }

                case 'A':
                    {
                        double rx = Math.Abs(Next()), ry = Math.Abs(Next()), rotation = Next();
                        bool large = Flag(), sweep = Flag(second: true);
                        double x = ox + Next(), y = oy + Next();
                        SvgArc(ops, cx, cy, rx, ry, rotation, large, sweep, x, y);
                        cx = x;
                        cy = y;
                        break;
                    }

                case 'Z':
                    // A path that closes before it has a point has nothing to close.
                    if (ops.Count > 0)
                    {
                        ops.Add(new('Z', []));
                    }

                    cx = sx;
                    cy = sy;
                    break;
                default:
                    throw new FormatException($"The SVG path has the command '{command}'.");
            }

            last = upper;
            if (upper != 'Z' && !HasNumber())
            {
                continue;
            }
        }

        return ops;
    }

    private static IEnumerable<string> SvgTokens(string data)
    {
        int i = 0;
        while (i < data.Length)
        {
            char c = data[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            if (char.IsAsciiLetter(c) && c is not ('e' or 'E'))
            {
                i++;
                yield return c.ToString();
                continue;
            }

            int start = i;
            bool dot = false;
            if (c is '-' or '+')
            {
                i++;
            }

            while (i < data.Length)
            {
                char d = data[i];
                if (char.IsAsciiDigit(d))
                {
                    i++;
                }
                else if (d == '.' && !dot)
                {
                    dot = true;
                    i++;
                }
                else if (d is 'e' or 'E' && i + 1 < data.Length && (char.IsAsciiDigit(data[i + 1]) || data[i + 1] is '-' or '+'))
                {
                    i += 2;
                }
                else
                {
                    break;
                }
            }

            if (i == start)
            {
                throw new FormatException($"The SVG path holds '{c}'.");
            }

            yield return data[start..i];
        }
    }

    /// <summary>An SVG elliptical arc as cubic Béziers (SVG 1.1, F.6.5 endpoint to centre conversion).</summary>
    private static void SvgArc(List<PathOp> ops, double x1, double y1, double rx, double ry, double rotation, bool large, bool sweep, double x2, double y2)
    {
        if (rx == 0 || ry == 0 || (x1 == x2 && y1 == y2))
        {
            ops.Add(new('L', [x2, y2]));
            return;
        }

        double phi = rotation * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (x1 - x2) / 2, dy = (y1 - y2) / 2;
        double px = (cos * dx) + (sin * dy), py = (-sin * dx) + (cos * dy);
        double lambda = (px * px / (rx * rx)) + (py * py / (ry * ry));
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        double num = (rx * rx * ry * ry) - (rx * rx * py * py) - (ry * ry * px * px);
        double den = (rx * rx * py * py) + (ry * ry * px * px);
        double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
        double cxp = coef * rx * py / ry, cyp = -coef * ry * px / rx;
        double centreX = (cos * cxp) - (sin * cyp) + ((x1 + x2) / 2), centreY = (sin * cxp) + (cos * cyp) + ((y1 + y2) / 2);
        double start = Math.Atan2((py - cyp) / ry, (px - cxp) / rx);
        double end = Math.Atan2((-py - cyp) / ry, (-px - cxp) / rx);
        double delta = end - start;
        if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }
        else if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }

        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2)));
        double step = delta / segments;
        double k = 4.0 / 3 * Math.Tan(step / 4);
        double t = start;
        for (int s = 0; s < segments; s++)
        {
            double t2 = t + step;
            (double ax, double ay) = Point(t);
            (double bx, double by) = Point(t2);
            (double adx, double ady) = Derivative(t);
            (double bdx, double bdy) = Derivative(t2);
            ops.Add(new('C', [ax + (k * adx), ay + (k * ady), bx - (k * bdx), by - (k * bdy), bx, by]));
            t = t2;
        }

        (double, double) Point(double angle)
        {
            double ex = rx * Math.Cos(angle), ey = ry * Math.Sin(angle);
            return ((cos * ex) - (sin * ey) + centreX, (sin * ex) + (cos * ey) + centreY);
        }

        (double, double) Derivative(double angle)
        {
            double ex = -rx * Math.Sin(angle), ey = ry * Math.Cos(angle);
            return ((cos * ex) - (sin * ey), (sin * ex) + (cos * ey));
        }
    }

    /// <summary>
    /// The custGeom of path ops in a viewBox: one a:path for each run up to an N (end path), in coordinates scaled so that the
    /// path space keeps its precision, with an F (no fill) or S (no stroke) on the a:path it applies to.
    /// </summary>
    private static XElement Custom(List<PathOp> ops, double x, double y, double w, double h, (long L, long T, long R, long B)? textArea)
    {
        double scale = Math.Max(1, Math.Ceiling(100_000 / Math.Max(w, h)));
        long pw = Math.Max(1, (long)Math.Round(w * scale)), ph = Math.Max(1, (long)Math.Round(h * scale));
        string X(double value) => ((long)Math.Round((value - x) * scale)).ToString(CultureInfo.InvariantCulture);
        string Y(double value) => ((long)Math.Round((value - y) * scale)).ToString(CultureInfo.InvariantCulture);
        XElement Pt(double px, double py) => new(A + "pt", new XAttribute("x", X(px)), new XAttribute("y", Y(py)));

        XElement pathList = new(A + "pathLst");
        XElement? path = null;
        double currentX = x, currentY = y, startX = x, startY = y;
        bool open = false;

        XElement Path()
        {
            if (path is null)
            {
                path = new XElement(A + "path", new XAttribute("w", pw), new XAttribute("h", ph));
                pathList.Add(path);
                open = false;
            }

            return path;
        }

        void MoveTo(double px, double py)
        {
            Path().Add(new XElement(A + "moveTo", Pt(px, py)));
            currentX = startX = px;
            currentY = startY = py;
            open = true;
        }

        void LineTo(double px, double py)
        {
            if (!open)
            {
                MoveTo(currentX, currentY);
            }

            Path().Add(new XElement(A + "lnTo", Pt(px, py)));
            currentX = px;
            currentY = py;
        }

        void Curve(double x1, double y1, double x2, double y2, double px, double py)
        {
            if (!open)
            {
                MoveTo(currentX, currentY);
            }

            Path().Add(new XElement(A + "cubicBezTo", Pt(x1, y1), Pt(x2, y2), Pt(px, py)));
            currentX = px;
            currentY = py;
        }

        // An elliptical arc from a parametric angle to another (radians, screen coordinates), as cubic curves.
        void Arc(double centreX, double centreY, double rx, double ry, double from, double sweep, bool move)
        {
            (double sx, double sy) = (centreX + (rx * Math.Cos(from)), centreY + (ry * Math.Sin(from)));
            if (move || !open)
            {
                MoveTo(sx, sy);
            }
            else if (Math.Abs(sx - currentX) > 1e-9 || Math.Abs(sy - currentY) > 1e-9)
            {
                LineTo(sx, sy);
            }

            if (rx <= 0 || ry <= 0 || sweep == 0)
            {
                return;
            }

            int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
            double step = sweep / segments, k = 4.0 / 3 * Math.Tan(step / 4), t = from;
            for (int s = 0; s < segments; s++)
            {
                double t2 = t + step;
                double ax = centreX + (rx * Math.Cos(t)), ay = centreY + (ry * Math.Sin(t));
                double bx = centreX + (rx * Math.Cos(t2)), by = centreY + (ry * Math.Sin(t2));
                Curve(ax - (k * rx * Math.Sin(t)), ay + (k * ry * Math.Cos(t)), bx + (k * rx * Math.Sin(t2)), by - (k * ry * Math.Cos(t2)), bx, by);
                t = t2;
            }
        }

        foreach (PathOp op in ops)
        {
            double[] v = op.Values;
            switch (op.Command)
            {
                case 'M':
                    MoveTo(v[0], v[1]);
                    break;
                case 'L':
                    LineTo(v[0], v[1]);
                    break;
                case 'C':
                    Curve(v[0], v[1], v[2], v[3], v[4], v[5]);
                    break;
                case 'Q':
                    if (!open)
                    {
                        MoveTo(currentX, currentY);
                    }

                    Path().Add(new XElement(A + "quadBezTo", Pt(v[0], v[1]), Pt(v[2], v[3])));
                    currentX = v[2];
                    currentY = v[3];
                    break;
                case 'Z':
                    if (open)
                    {
                        Path().Add(new XElement(A + "close"));
                        currentX = startX;
                        currentY = startY;
                        open = false;
                    }

                    break;
                case 'N':
                    path = null;
                    open = false;
                    break;
                case 'F':
                    Path().SetAttributeValue("fill", "none");
                    break;
                case 'S':
                    Path().SetAttributeValue("stroke", "0");
                    break;
                case 'H':
                    Path().SetAttributeValue("fill", "darken");
                    break;
                case 'I':
                    Path().SetAttributeValue("fill", "darkenLess");
                    break;
                case 'J':
                    Path().SetAttributeValue("fill", "lighten");
                    break;
                case 'K':
                    Path().SetAttributeValue("fill", "lightenLess");
                    break;
                case 'A' or 'B' or 'W' or 'V':
                    {
                        // The ellipse in a bounding box, from the angle of the start point to the angle of the end point:
                        // counter-clockwise (A, B) or clockwise (W, V) as the page shows it.
                        double left = Math.Min(v[0], v[2]), right = Math.Max(v[0], v[2]), top = Math.Min(v[1], v[3]), bottom = Math.Max(v[1], v[3]);
                        double rx = (right - left) / 2, ry = (bottom - top) / 2, ccx = (left + right) / 2, ccy = (top + bottom) / 2;
                        if (rx <= 0 || ry <= 0)
                        {
                            if (op.Command is 'B' or 'V')
                            {
                                MoveTo(v[4], v[5]);
                            }

                            LineTo(v[6], v[7]);
                            break;
                        }

                        double from = Math.Atan2((v[5] - ccy) / ry, (v[4] - ccx) / rx);
                        double to = Math.Atan2((v[7] - ccy) / ry, (v[6] - ccx) / rx);
                        bool clockwise = op.Command is 'W' or 'V';
                        double sweep = to - from;
                        if (clockwise)
                        {
                            while (sweep <= 1e-12)
                            {
                                sweep += 2 * Math.PI;
                            }
                        }
                        else
                        {
                            while (sweep >= -1e-12)
                            {
                                sweep -= 2 * Math.PI;
                            }
                        }

                        // The same start and end point: the whole ellipse.
                        Arc(ccx, ccy, rx, ry, from, sweep, op.Command is 'B' or 'V');
                        break;
                    }

                case 'T' or 'U':
                    {
                        // Centre, radii and angles in degrees, counter-clockwise as on a y-up page: an angle-ellipse.
                        // The sweep goes clockwise on the page, less than a whole turn. Angles of any size come into one turn
                        // by a remainder, not by a loop: subtracting a turn from 1e300 changes nothing.
                        double from = -v[4] * Math.PI / 180, to = -v[5] * Math.PI / 180;
                        if (!double.IsFinite(from) || !double.IsFinite(to))
                        {
                            break;
                        }

                        double sweep = (to - from) % (2 * Math.PI);
                        from %= 2 * Math.PI;
                        if (sweep >= -1e-12)
                        {
                            sweep -= 2 * Math.PI;
                        }

                        Arc(v[0], v[1], v[2], v[3], from, sweep, op.Command == 'U');
                        break;
                    }

                case 'G':
                    {
                        // An arc by radii, start angle and swing in degrees, clockwise on the page, from the current point
                        // (as DrawingML's arcTo).
                        double rx = v[0], ry = v[1], start = v[2] * Math.PI / 180, swing = v[3] * Math.PI / 180;
                        double t0 = Math.Atan2(rx * Math.Sin(start), ry * Math.Cos(start));
                        double t1 = Math.Atan2(rx * Math.Sin(start + swing), ry * Math.Cos(start + swing));
                        double sweep = t1 - t0;
                        if (swing > 0)
                        {
                            while (sweep < 0)
                            {
                                sweep += 2 * Math.PI;
                            }
                        }
                        else
                        {
                            while (sweep > 0)
                            {
                                sweep -= 2 * Math.PI;
                            }
                        }

                        if (Math.Abs(swing) >= 2 * Math.PI - 1e-9)
                        {
                            sweep = swing > 0 ? 2 * Math.PI : -2 * Math.PI;
                        }

                        double centreX = currentX - (rx * Math.Cos(t0)), centreY = currentY - (ry * Math.Sin(t0));
                        Arc(centreX, centreY, rx, ry, t0, sweep, move: false);
                        break;
                    }

                case 'X' or 'Y':
                    {
                        // A quarter ellipse to the point, starting along x (X) or along y (Y).
                        if (!open)
                        {
                            MoveTo(currentX, currentY);
                        }

                        double x0 = currentX, y0 = currentY, x1 = v[0], y1 = v[1];
                        if (op.Command == 'X')
                        {
                            Curve(x0 + (Kappa * (x1 - x0)), y0, x1, y1 - (Kappa * (y1 - y0)), x1, y1);
                        }
                        else
                        {
                            Curve(x0, y0 + (Kappa * (y1 - y0)), x1 - (Kappa * (x1 - x0)), y1, x1, y1);
                        }

                        break;
                    }
            }
        }

        // Paths with nothing to draw are dropped; a geometry with no path at all keeps an empty one, as a frame would.
        foreach (XElement empty in pathList.Elements().Where(p => !p.HasElements).ToList())
        {
            empty.Remove();
        }

        if (!pathList.HasElements)
        {
            pathList.Add(new XElement(A + "path", new XAttribute("w", pw), new XAttribute("h", ph)));
        }

        XElement rect = textArea is { } area
            ? new XElement(A + "rect", new XAttribute("l", area.L), new XAttribute("t", area.T), new XAttribute("r", area.R), new XAttribute("b", area.B))
            : new XElement(A + "rect", new XAttribute("l", "l"), new XAttribute("t", "t"), new XAttribute("r", "r"), new XAttribute("b", "b"));
        return new XElement(A + "custGeom", new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"), rect, pathList);
    }

    /// <summary>
    /// The value of enhanced geometry parameters and formulas (ODF 1.3 Part 3, 19.170): numbers, ?name for an equation, $n for
    /// a modifier, the names left, top, right, bottom, width, height, logwidth, logheight, xstretch, ystretch, hasfill,
    /// hasstroke and pi, the four operators, and the functions abs, sqrt, sin, cos, tan, atan, atan2, min, max and if.
    /// </summary>
    private sealed class Evaluator
    {
        private readonly Dictionary<string, string> formulas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> values = new(StringComparer.Ordinal);
        private readonly HashSet<string> evaluating = new(StringComparer.Ordinal);
        private readonly double[] modifiers;

        /// <summary>
        /// How deep the formulas nest now, across every equation an equation calls: one budget for the whole geometry, so that
        /// chained equations cannot multiply each formula's nesting.
        /// </summary>
        private int depth;
        private readonly double left, top, width, height, logWidth, logHeight, xStretch, yStretch;

        public Evaluator(XElement geometry, double x, double y, double w, double h, long widthEmu, long heightEmu)
        {
            foreach (XElement equation in geometry.Elements(DrawNs + "equation"))
            {
                if (equation.Attr(DrawNs, "name") is { } name && equation.Attr(DrawNs, "formula") is { } formula)
                {
                    formulas.TryAdd(name, formula);
                }

                if (formulas.Count > 10_000)
                {
                    throw new FormatException("The geometry has too many equations.");
                }
            }

            modifiers = [.. Numbers(geometry.Attr(DrawNs, "modifiers") ?? "")];
            left = x;
            top = y;
            width = w;
            height = h;

            // The shape's size in 1/100 mm.
            logWidth = widthEmu / 360.0;
            logHeight = heightEmu / 360.0;
            xStretch = double.TryParse(geometry.Attr(DrawNs, "path-stretchpoint-x"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sx) ? sx : 0;
            yStretch = double.TryParse(geometry.Attr(DrawNs, "path-stretchpoint-y"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sy) ? sy : 0;
        }

        /// <summary>A path parameter's value: a number, ?name or $n.</summary>
        public double Value(string token)
        {
            if (token.StartsWith('?'))
            {
                return Equation(token[1..]);
            }

            if (token.StartsWith('$'))
            {
                return int.TryParse(token[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < modifiers.Length ? modifiers[index] : 0;
            }

            return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : Formula(token);
        }

        private double Equation(string name)
        {
            if (values.TryGetValue(name, out double value))
            {
                return value;
            }

            if (!formulas.TryGetValue(name, out string? formula) || !evaluating.Add(name))
            {
                return 0;
            }

            try
            {
                value = Formula(formula);
            }
            finally
            {
                evaluating.Remove(name);
            }

            if (!double.IsFinite(value))
            {
                value = 0;
            }

            values[name] = value;
            return value;
        }

        private double Formula(string formula)
        {
            Parser parser = new(this, formula);
            double value = parser.Expression();
            return parser.AtEnd ? value : throw new FormatException($"The formula \"{formula}\" has more after its end.");
        }

        private double Name(string name) => name switch
        {
            "pi" => Math.PI,
            "left" => left,
            "top" => top,
            "right" => left + width,
            "bottom" => top + height,
            "width" => width,
            "height" => height,
            "logwidth" => logWidth,
            "logheight" => logHeight,
            "xstretch" => xStretch,
            "ystretch" => yStretch,
            "hasfill" or "hasstroke" => 1,
            _ => throw new FormatException($"The formula names \"{name}\"."),
        };

        /// <summary>The most formulas, parentheses and function calls may nest, equations calling equations included.</summary>
        private const int MaxDepth = 128;

        /// <summary>A recursive descent parser over one formula.</summary>
        private sealed class Parser(Evaluator evaluator, string text)
        {
            private int position;

            public bool AtEnd
            {
                get
                {
                    Skip();
                    return position >= text.Length;
                }
            }

            public double Expression()
            {
                if (++evaluator.depth > MaxDepth)
                {
                    evaluator.depth--;
                    throw new FormatException("The formula nests too deep.");
                }

                try
                {
                    double value = Term();
                    while (true)
                    {
                        Skip();
                        if (Take('+'))
                        {
                            value += Term();
                        }
                        else if (Take('-'))
                        {
                            value -= Term();
                        }
                        else
                        {
                            return value;
                        }
                    }
                }
                finally
                {
                    evaluator.depth--;
                }
            }

            private double Term()
            {
                double value = Unary();
                while (true)
                {
                    Skip();
                    if (Take('*'))
                    {
                        value *= Unary();
                    }
                    else if (Take('/'))
                    {
                        double divisor = Unary();
                        value = divisor == 0 ? 0 : value / divisor;
                    }
                    else
                    {
                        return value;
                    }
                }
            }

            private double Unary()
            {
                // Signs in a loop, not by recursion: a formula of a million minus signs must not take a frame each.
                bool negate = false;
                while (true)
                {
                    Skip();
                    if (Take('-'))
                    {
                        negate = !negate;
                    }
                    else if (!Take('+'))
                    {
                        break;
                    }
                }

                double value = Primary();
                return negate ? -value : value;
            }

            private double Primary()
            {
                Skip();
                if (position >= text.Length)
                {
                    throw new FormatException("The formula ends early.");
                }

                char c = text[position];
                if (Take('('))
                {
                    double inner = Expression();
                    Expect(')');
                    return inner;
                }

                if (c is '?' or '$')
                {
                    int start = position++;
                    while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_'))
                    {
                        position++;
                    }

                    return evaluator.Value(text[start..position]);
                }

                if (char.IsAsciiDigit(c) || c == '.')
                {
                    int start = position;
                    while (position < text.Length && (char.IsAsciiDigit(text[position]) || text[position] == '.'
                        || (text[position] is 'e' or 'E' && position + 1 < text.Length && (char.IsAsciiDigit(text[position + 1]) || text[position + 1] is '-' or '+'))
                        || (text[position] is '-' or '+' && text[position - 1] is 'e' or 'E')))
                    {
                        position++;
                    }

                    return double.TryParse(text.AsSpan(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : throw new FormatException("A bad number.");
                }

                if (char.IsAsciiLetter(c))
                {
                    int start = position;
                    while (position < text.Length && char.IsAsciiLetterOrDigit(text[position]))
                    {
                        position++;
                    }

                    string name = text[start..position];
                    Skip();
                    if (!Take('('))
                    {
                        return evaluator.Name(name);
                    }

                    List<double> arguments = [];
                    Skip();
                    if (!Take(')'))
                    {
                        do
                        {
                            arguments.Add(Expression());
                            Skip();
                        }
                        while (Take(','));
                        Expect(')');
                    }

                    double Arg(int i) => i < arguments.Count ? arguments[i] : 0;
                    return name switch
                    {
                        "abs" => Math.Abs(Arg(0)),
                        "sqrt" => Math.Sqrt(Math.Max(0, Arg(0))),
                        "sin" => Math.Sin(Arg(0)),
                        "cos" => Math.Cos(Arg(0)),
                        "tan" => Math.Tan(Arg(0)),
                        "atan" => Math.Atan(Arg(0)),
                        "atan2" => Math.Atan2(Arg(0), Arg(1)),
                        "min" => Math.Min(Arg(0), Arg(1)),
                        "max" => Math.Max(Arg(0), Arg(1)),
                        "if" => Arg(0) > 0 ? Arg(1) : Arg(2),
                        _ => throw new FormatException($"The formula calls \"{name}\"."),
                    };
                }

                throw new FormatException($"The formula holds '{c}'.");
            }

            private void Skip()
            {
                while (position < text.Length && char.IsWhiteSpace(text[position]))
                {
                    position++;
                }
            }

            private bool Take(char c)
            {
                if (position < text.Length && text[position] == c)
                {
                    position++;
                    return true;
                }

                return false;
            }

            private void Expect(char c)
            {
                Skip();
                if (!Take(c))
                {
                    throw new FormatException($"The formula lacks '{c}'.");
                }
            }
        }
    }
}
