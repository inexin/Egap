using System.Text;

using Egami.Fonts;

using Egap.Pdf.Content;
using Egap.Pdf.Fonts;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Text (PLRM 5.1-5.3, 5.6-5.7, 5.10-5.11 and 8.2): the <c>show</c> family, <c>stringwidth</c>, <c>charpath</c> and
/// <c>glyphshow</c>. A string is taken apart into glyphs by its font (a composite font's mapping or CMap first); each glyph
/// is placed at the current point, painted, and the current point moves by its advance and the operator's extras. Glyphs
/// with outlines become PDF text in an embedded font, so text stays text with its ToUnicode; Type 3 glyphs run their
/// BuildGlyph or BuildChar procedure once and become glyphs of a PDF Type 3 font.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    private PsObject? metricsName, cdevProcName;

    /// <summary>The deepest nesting of BuildGlyph procedures that show text themselves.</summary>
    private const int MaxBuildDepth = 8;

    /// <summary>The font <c>rootfont</c> gives while a descendant is current (in <c>cshow</c> and BuildGlyph).</summary>
    private PsObject rootFont;

    /// <summary>Where <c>charpath</c> gathers what a Type 3 glyph's procedure paints, instead of painting it.</summary>
    private PsPath? charPathTarget;

    /// <summary>charpath's operand: whether what a Type 3 glyph strokes is gathered as the stroke's outline.</summary>
    private bool charPathStroke;

    /// <summary>The Type 3 glyph being built: what <c>setcachedevice</c> and <c>setcharwidth</c> record.</summary>
    private GlyphBuild? build;

    private int buildDepth;

    /// <summary>What a glyph's procedure has said about it so far.</summary>
    private sealed class GlyphBuild
    {
        public bool Defined { get; set; }

        public bool Uncolored { get; set; }

        public double Wx { get; set; }

        public double Wy { get; set; }

        public double[]? Box { get; set; }

        public (double W1x, double W1y, double Vx, double Vy)? Vertical { get; set; }

        public bool Capturing { get; init; }
    }

    /// <summary>One glyph a string selects: the font that draws it, its glyph-to-user matrix, its code and what selects it.</summary>
    // About what one decoded glyph of a string takes in the list that holds them.
    private const long GlyphBytes = 112;

    private readonly record struct Glyph(PsDictionary Leaf, PsMatrix Matrix, int Code, int Selector, int WMode, bool Composite, string? CodeText, string? Name = null);

    private enum TextMode
    {
        Show,
        Measure,
        CharPath,
    }

    private void InstallTextOperators()
    {
        Define("show", static ip => ip.ShowOperator(0));
        Define("ashow", static ip => ip.ShowOperator(2));
        Define("widthshow", static ip => ip.ShowOperator(3));
        Define("awidthshow", static ip => ip.ShowOperator(5));
        Define("kshow", static ip => ip.KShow());
        Define("cshow", static ip => ip.CShow());
        Define("xshow", static ip => ip.XYShow(x: true, y: false));
        Define("yshow", static ip => ip.XYShow(x: false, y: true));
        Define("xyshow", static ip => ip.XYShow(x: true, y: true));
        Define("glyphshow", static ip => ip.GlyphShow());
        Define("stringwidth", static ip => ip.StringWidth());
        Define("setcharwidth", static ip => ip.SetCharWidth());
        Define("setcachedevice", static ip => ip.SetCacheDevice(10 - 4));
        Define("setcachedevice2", static ip => ip.SetCacheDevice(10));
    }

    // ----- the operators -----

    /// <summary>show, ashow, widthshow and awidthshow: <paramref name="extra"/> operands below the string.</summary>
    private PsError ShowOperator(int extra)
    {
        if (operandCount < extra + 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject text = Peek();
        if (text.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (text.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        double ax = 0, ay = 0, cx = 0, cy = 0;
        int ch = -1;
        if (extra == 2 || extra == 5)
        {
            if (!Peek(2).IsNumber || !Peek(1).IsNumber)
            {
                return PsError.TypeCheck;
            }

            ax = Peek(2).NumberValue;
            ay = Peek(1).NumberValue;
        }

        if (extra == 3 || extra == 5)
        {
            int at = extra == 3 ? 1 : 3;
            if (Peek(at).Type != PsType.Integer || !Peek(at + 1).IsNumber || !Peek(at + 2).IsNumber)
            {
                return PsError.TypeCheck;
            }

            ch = Peek(at).IntegerValue;
            bool composite = graphics.Font.Type == PsType.Dictionary && Lookup(graphics.Font.AsDictionary, "FontType") is { Type: PsType.Integer, IntegerValue: 0 };
            if (!composite && ch is < 0 or > 255)
            {
                return PsError.RangeCheck;
            }

            cx = Peek(at + 2).NumberValue;
            cy = Peek(at + 1).NumberValue;
        }

        PsError error = CheckShow(needPoint: true);
        if (error != PsError.None)
        {
            return error;
        }

        Pop(extra + 1);
        return Show(text, TextMode.Show, ax, ay, cx, cy, ch, PsObject.Null, null, false, false, out _, out _);
    }

    private static PsError CheckText(in PsObject text)
    {
        if (text.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        return text.Access >= PsAccess.ExecuteOnly ? PsError.InvalidAccess : PsError.None;
    }

    private PsError CheckShow(bool needPoint)
    {
        if (needPoint && !graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        return graphics.Font.Type != PsType.Dictionary ? PsError.InvalidFont : PsError.None;
    }

    /// <summary><c>kshow</c>: the procedure runs between each pair of characters with their codes; base fonts only.</summary>
    private PsError KShow()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!IsProcedure(Peek(1)))
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckText(Peek());
        if (error == PsError.None)
        {
            error = CheckShow(needPoint: true);
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (Lookup(graphics.Font.AsDictionary, "FontType") is { Type: PsType.Integer, IntegerValue: 0 })
        {
            return PsError.InvalidFont;
        }

        PsObject text = Peek(), proc = Peek(1);
        Pop(2);
        return Show(text, TextMode.Show, 0, 0, 0, 0, -1, proc, null, false, false, out _, out _);
    }

    /// <summary><c>cshow</c>: for each character the procedure runs with its code and advance; nothing is painted.</summary>
    private PsError CShow()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!IsProcedure(Peek(1)))
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckText(Peek());
        if (error == PsError.None)
        {
            error = CheckShow(needPoint: false);
        }

        if (error != PsError.None)
        {
            return error;
        }

        PsObject text = Peek(), proc = Peek(1);
        Pop(2);
        PsObject font = graphics.Font;
        // The glyphs are held while the procedure runs, which may show text of its own.
        long held = HoldGlyphs(text.Length);
        try
        {
            List<Glyph> glyphs = [];
            error = Decode(font.AsDictionary, FontMatrixOf(font.AsDictionary), text.StringSpan, glyphs);
            return error != PsError.None ? error : CShowGlyphs(glyphs, proc);
        }
        finally
        {
            Release(held);
        }
    }

    // Counts the glyph list of a string before it is made, a glyph a byte at most.
    private long HoldGlyphs(int length)
    {
        long bytes = length * GlyphBytes;
        Allocate(bytes, global: true);
        return bytes;
    }

    private PsError CShowGlyphs(List<Glyph> glyphs, PsObject proc)
    {
        PsError error;
        foreach (Glyph g in glyphs)
        {
            error = ShowGlyph(g, null, TextMode.Measure, out double wx, out double wy);
            if (error != PsError.None)
            {
                return error;
            }

            if (!FitsReal(wx) || !FitsReal(wy))
            {
                return PsError.UndefinedResult;
            }

            if (!HasRoom(3))
            {
                return PsError.StackOverflow;
            }

            Push(PsObject.Integer(g.Code));
            Push(PsObject.Real(wx));
            Push(PsObject.Real(wy));
            PsObject saved = graphics.Font;
            PsObject savedRoot = rootFont;
            if (g.Composite)
            {
                rootFont = saved;
                graphics.Font = PsObject.Dictionary(g.Leaf);
            }

            error = Call(proc);
            if (ReferenceEquals(graphics.Font.Reference, g.Leaf))
            {
                graphics.Font = saved;
            }

            rootFont = savedRoot;
            if (error != PsError.None)
            {
                return error;
            }
        }

        return PsError.None;
    }

    /// <summary>xshow, yshow and xyshow: each glyph's displacement from the numbers, not its advance.</summary>
    private PsError XYShow(bool x, bool y)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject numbers = Peek(), text = Peek(1);
        PsError textError = CheckText(text);
        if (textError != PsError.None)
        {
            return textError;
        }

        List<double> values = [];
        if (numbers.Type is PsType.Array or PsType.PackedArray)
        {
            Charge(numbers.Length / 4);
            values.Capacity = numbers.Length;
            foreach (PsObject n in numbers.ArraySpan)
            {
                if (!n.IsNumber)
                {
                    return PsError.TypeCheck;
                }

                values.Add(n.NumberValue);
            }
        }
        else if (numbers.Type == PsType.String)
        {
            Charge(numbers.Length / 8);
            PsError decoded = DecodeNumberString(numbers.StringSpan, values);
            if (decoded != PsError.None)
            {
                return decoded;
            }
        }
        else
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckShow(needPoint: true);
        if (error != PsError.None)
        {
            return error;
        }

        Pop(2);
        return Show(text, TextMode.Show, 0, 0, 0, 0, -1, PsObject.Null, values, x, y, out _, out _);
    }

    /// <summary><c>glyphshow</c>: one glyph by name in a base font, or by CID in a CIDFont.</summary>
    private PsError GlyphShow()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject selector = Peek();
        bool cidFont = graphics.Font.Type == PsType.Dictionary && Lookup(graphics.Font.AsDictionary, "FontType") is { Type: PsType.Integer, IntegerValue: 9 or 10 or 11 };
        if (selector.Type != (cidFont ? PsType.Integer : PsType.Name))
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckShow(needPoint: true);
        if (error != PsError.None)
        {
            return error;
        }

        PsDictionary font = graphics.Font.AsDictionary;
        int fontType = Lookup(font, "FontType") is { Type: PsType.Integer } t ? t.IntegerValue : 1;
        if (fontType == 0)
        {
            return PsError.InvalidFont;
        }

        bool cid = fontType is 9 or 10 or 11;
        if (cid ? selector.Type != PsType.Integer : selector.Type != PsType.Name)
        {
            return PsError.TypeCheck;
        }

        string? name = cid ? null : selector.AsName.ToString();
        Pop(1);
        Glyph glyph = new(font, CidMatrix(font, FontMatrixOf(font)), -1, cid ? selector.IntegerValue : -1, Wmode(font), false, null, name);
        return ShowGlyph(glyph, name, TextMode.Show, out _, out _);
    }

    private PsError StringWidth()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject text = Peek();
        PsError error = CheckText(text);
        if (error == PsError.None)
        {
            error = CheckShow(needPoint: false);
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Pop(1);
        error = Show(text, TextMode.Measure, 0, 0, 0, 0, -1, PsObject.Null, null, false, false, out double wx, out double wy);
        if (error == PsError.None && (!FitsReal(wx) || !FitsReal(wy)))
        {
            error = PsError.UndefinedResult;
        }

        if (error != PsError.None)
        {
            Push(text);
            return error;
        }

        Push(PsObject.Real(wx));
        Push(PsObject.Real(wy));
        return PsError.None;
    }

    /// <summary><c>charpath</c>: the glyphs' outlines appended to the current path, the current point moved past them.</summary>
    private PsError CharPath()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckText(Peek(1));
        if (error == PsError.None)
        {
            error = CheckShow(needPoint: true);
        }

        if (error != PsError.None)
        {
            return error;
        }

        PsObject text = Peek(1);
        bool stroke = Peek().BooleanValue;
        Pop(2);
        bool outer = charPathStroke;
        charPathStroke = stroke;
        try
        {
            return Show(text, TextMode.CharPath, 0, 0, 0, 0, -1, PsObject.Null, null, stroke, false, out _, out _);
        }
        finally
        {
            charPathStroke = outer;
        }
    }

    // ----- Type 3 glyph procedures -----

    private PsError SetCharWidth()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (build is null)
        {
            return PsError.Undefined;
        }

        if (!Peek().IsNumber || !Peek(1).IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (build.Defined)
        {
            // A second call changes nothing.
            Pop(2);
            return PsError.None;
        }

        build.Wx = Peek(1).NumberValue;
        build.Wy = Peek().NumberValue;
        build.Defined = true;
        Pop(2);
        return PsError.None;
    }

    /// <summary>setcachedevice (wx wy llx lly urx ury) and setcachedevice2 (w0x w0y llx lly urx ury w1x w1y vx vy).</summary>
    private PsError SetCacheDevice(int count)
    {
        if (operandCount < count)
        {
            return PsError.StackUnderflow;
        }

        if (build is null)
        {
            return PsError.Undefined;
        }

        for (int i = 0; i < count; i++)
        {
            if (!Peek(i).IsNumber)
            {
                return PsError.TypeCheck;
            }
        }

        if (build.Defined)
        {
            Pop(count);
            return PsError.None;
        }

        int b = count - 1;
        build.Wx = Peek(b).NumberValue;
        build.Wy = Peek(b - 1).NumberValue;
        build.Box = [Peek(b - 2).NumberValue, Peek(b - 3).NumberValue, Peek(b - 4).NumberValue, Peek(b - 5).NumberValue];
        if (count == 10)
        {
            build.Vertical = (Peek(3).NumberValue, Peek(2).NumberValue, Peek(1).NumberValue, Peek(0).NumberValue);
        }

        build.Defined = true;
        build.Uncolored = true;
        if (build.Capturing && Device is PostScriptPdfDevice pdf)
        {
            pdf.SetUncolored();
        }

        Pop(count);
        return PsError.None;
    }

    // ----- decoding strings into glyphs -----

    private int Wmode(PsDictionary font)
    {
        return Lookup(font, "WMode") is { Type: PsType.Integer } w ? w.IntegerValue & 1 : 0;
    }

    /// <summary>A CIDFontType 0 font's glyph matrix: its first FDArray entry's FontMatrix before the CIDFont's own.</summary>
    private PsMatrix CidMatrix(PsDictionary font, PsMatrix matrix)
    {
        if (Lookup(font, "FontType") is { Type: PsType.Integer, IntegerValue: 9 } && !outlineFaces.TryGetValue(font, out _)
            && Lookup(font, "FDArray") is { Type: PsType.Array or PsType.PackedArray } fd && fd.Length > 0
            && fd.ArraySpan[0].Type == PsType.Dictionary)
        {
            return FontMatrixOf(fd.ArraySpan[0].AsDictionary).Multiply(matrix);
        }

        return matrix;
    }

    /// <summary>
    /// The glyphs a string selects in a font: one per byte in a base font; in a composite font as its FMapType maps the
    /// bytes to a descendant and code (PLRM 5.10.3), or as its CMap maps them to CIDs (5.11.4).
    /// </summary>
    private PsError Decode(PsDictionary font, PsMatrix matrix, ReadOnlySpan<byte> text, List<Glyph> glyphs)
    {
        int fontType = Lookup(font, "FontType") is { Type: PsType.Integer } t ? t.IntegerValue : 1;
        if (fontType != 0)
        {
            bool cid = fontType is 9 or 10 or 11;
            PsMatrix m = CidMatrix(font, matrix);
            int wmode = Wmode(font);
            foreach (byte b in text)
            {
                glyphs.Add(new Glyph(font, m, b, b, wmode, false, null));
            }

            return PsError.None;
        }

        return DecodeComposite(font, matrix, text, glyphs);
    }

    private static string? CodeUnicode(int code, string cmapName)
    {
        if (cmapName.Contains("UTF32", StringComparison.Ordinal))
        {
            return code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(code) : null;
        }

        if (code is >= 0x10000 and <= 0x7FFFFFFF)
        {
            // A surrogate pair in one four-byte UTF-16 code.
            char high = (char)(code >> 16), low = (char)code;
            return char.IsSurrogatePair(high, low) ? new string([high, low]) : null;
        }

        return code is > 0 and < 0xD800 or > 0xDFFF and <= 0xFFFF ? ((char)code).ToString() : null;
    }

    /// <summary>The CMap behind a Type 0 font's CMap dictionary: one the program defined, or a predefined one by name.</summary>
    private CMap? CMapOf(PsDictionary font)
    {
        if (Lookup(font, "CMap") is not { Type: PsType.Dictionary } dict)
        {
            return null;
        }

        if (cmaps.TryGetValue(dict.AsDictionary, out CMap? known))
        {
            return known;
        }

        if (Lookup(dict.AsDictionary, "CMapName") is { } name && PredefinedCMaps.Get(Describe(name).TrimStart('/')) is CMap predefined)
        {
            cmaps.AddOrUpdate(dict.AsDictionary, predefined);
            return predefined;
        }

        return null;
    }

    // ----- showing -----

    /// <summary>
    /// The engine under every text operator: decodes the string, then for each glyph paints (or measures, or adds its
    /// outline), runs kshow's procedure between glyphs, and moves the current point. The total advance comes back for
    /// stringwidth.
    /// </summary>
    private PsError Show(in PsObject text, TextMode mode, double ax, double ay, double cx, double cy, int ch, PsObject kproc, List<double>? numbers, bool xNumbers, bool yNumbers, out double totalX, out double totalY)
    {
        long held = HoldGlyphs(text.Length);
        try
        {
            return ShowHeld(text, mode, ax, ay, cx, cy, ch, kproc, numbers, xNumbers, yNumbers, out totalX, out totalY);
        }
        finally
        {
            Release(held);
        }
    }

    private PsError ShowHeld(in PsObject text, TextMode mode, double ax, double ay, double cx, double cy, int ch, PsObject kproc, List<double>? numbers, bool xNumbers, bool yNumbers, out double totalX, out double totalY)
    {
        totalX = totalY = 0;
        PsDictionary font = graphics.Font.AsDictionary;
        List<Glyph> glyphs = new(Math.Min(text.Length, 4096));
        PsError error = mode == TextMode.Show && text.Length > 0 ? PreparePattern(graphics) : PsError.None;
        if (error == PsError.None)
        {
            error = Decode(font, FontMatrixOf(font), text.StringSpan, glyphs);
        }

        if (error != PsError.None)
        {
            return error;
        }

        bool stroke = mode == TextMode.CharPath && xNumbers;
        if (mode == TextMode.CharPath)
        {
            xNumbers = false;
        }

        if (numbers is not null && numbers.Count < glyphs.Count * ((xNumbers ? 1 : 0) + (yNumbers ? 1 : 0)))
        {
            return PsError.RangeCheck;
        }

        int number = 0;
        for (int i = 0; i < glyphs.Count; i++)
        {
            Glyph g = glyphs[i];
            error = ShowGlyph(g, null, mode, out double gx, out double gy, stroke);
            if (error != PsError.None)
            {
                return error;
            }

            // The user-space displacement: the advance, or the numbers given, plus ashow's and widthshow's extras.
            double wx = gx, wy = gy;
            if (numbers is not null)
            {
                wx = xNumbers ? numbers[number++] : 0;
                wy = yNumbers ? numbers[number++] : 0;
            }

            wx += ax;
            wy += ay;
            if (g.Code == ch)
            {
                wx += cx;
                wy += cy;
            }

            totalX += wx;
            totalY += wy;
            if (mode != TextMode.Measure)
            {
                if (wx != gx || wy != gy)
                {
                    // The advance ShowGlyph moved by is replaced by this displacement.
                    MoveCurrent(wx - gx, wy - gy);
                }

                if (kproc.Type != PsType.Null && i + 1 < glyphs.Count)
                {
                    if (!HasRoom(2))
                    {
                        return PsError.StackOverflow;
                    }

                    Push(PsObject.Integer(g.Code));
                    Push(PsObject.Integer(glyphs[i + 1].Code));
                    error = Call(kproc);
                    if (error != PsError.None)
                    {
                        return error;
                    }

                    if (!graphics.Path.HasCurrentPoint)
                    {
                        return PsError.NoCurrentPoint;
                    }
                }
            }
        }

        return PsError.None;
    }

    private void MoveCurrent(double ux, double uy)
    {
        if (!graphics.Path.HasCurrentPoint)
        {
            return;
        }

        (double dx, double dy) = graphics.Matrix.TransformDistance(ux, uy);
        double x = graphics.Path.CurrentX + dx, y = graphics.Path.CurrentY + dy;
        if (FitsReal(x) && FitsReal(y))
        {
            WritablePath().MoveTo(x, y);
        }
    }

    /// <summary>
    /// An outline glyph's advance in glyph space, and its vertical origin when it is written vertically: the font's Metrics
    /// or Metrics2 entry for <paramref name="name"/>, else that of the glyph <paramref name="faceName"/> in the face.
    /// </summary>
    private (double X, double Y) Advance(Glyph g, string? name, PsOutlineFace? face, string? faceName, out double vx, out double vy)
    {
        vx = vy = 0;
        PsDictionary leaf = g.Leaf;
        int fontType = FontTypeOf(leaf);
        ushort glyph = 0;
        bool found = face is not null && (faceName is not null ? face.TryGlyph(faceName, out glyph) : face.TryGlyph(g.Selector, out glyph));
        double w0 = face is null ? 0 : face.Advance(found ? glyph : (ushort)0, found ? faceName : ".notdef");
        double w0y = 0;
        double em = face is null ? 1000 : face.Face is null ? 1000 : face.Face.UnitsPerEm / face.Scale;
        PsObject metricsKey = name is not null ? NameObject(name) : PsObject.Integer(g.Selector);
        // Made once: these two are looked up for every glyph.
        if (leaf.Entries.TryGetValue(metricsName ??= NameObject("Metrics"), out PsObject metrics) && metrics.Type == PsType.Dictionary
            && metrics.AsDictionary.Entries.TryGetValue(metricsKey, out PsObject m))
        {
            if (m.IsNumber)
            {
                w0 = m.NumberValue;
            }
            else if (m.Type is PsType.Array or PsType.PackedArray && AllNumbers(m))
            {
                ReadOnlySpan<PsObject> v = m.ArraySpan;
                if (v.Length == 2)
                {
                    w0 = v[1].NumberValue;
                }
                else if (v.Length == 4)
                {
                    w0 = v[2].NumberValue;
                    w0y = v[3].NumberValue;
                }
            }
        }

        PsObject? cdev = leaf.Entries.TryGetValue(cdevProcName ??= NameObject("CDevProc"), out PsObject given) && IsProcedure(given) ? given : null;
        if (g.WMode == 0 && cdev is null)
        {
            return (w0, w0y);
        }

        double w1x = 0, w1y = -em;
        vx = w0 / 2;
        vy = em * 0.88;
        if (fontType is 11 or 42 && face is { Tables: { } tables, Face: { } trueType } && tables.TryVertical(glyph, out int down, out int top))
        {
            // The font's own vertical metrics (supplement 3010 and 3011, table 5.1), which Metrics2 and CDevProc override.
            w1y = -down / face.Scale;
            vy = (top + trueType.GetGlyphExtents(glyph).YMax) / face.Scale;
        }

        if (Lookup(leaf, "Metrics2") is { Type: PsType.Dictionary } metrics2 && metrics2.AsDictionary.Entries.TryGetValue(metricsKey, out PsObject m2)
            && m2.Type is PsType.Array or PsType.PackedArray && m2.Length == 4 && AllNumbers(m2))
        {
            ReadOnlySpan<PsObject> v = m2.ArraySpan;
            (w1x, w1y, vx, vy) = (v[0].NumberValue, v[1].NumberValue, v[2].NumberValue, v[3].NumberValue);
        }

        // CDevProc may change the metrics of either mode; it runs after the dictionaries, with the eleven values (PLRM 5.9.3).
        if (cdev is { } procedure && HasRoom(12))
        {
            Push(PsObject.Real(w0));
            Push(PsObject.Real(w0y));
            for (int k = 0; k < 4; k++)
            {
                Push(PsObject.Real(0));
            }

            Push(PsObject.Real(w1x));
            Push(PsObject.Real(w1y));
            Push(PsObject.Real(vx));
            Push(PsObject.Real(vy));
            Push(g.Selector >= 0 && name is null ? PsObject.Integer(g.Selector) : NameObject(name ?? ".notdef"));
            int before = operandCount - 11;
            if (Call(procedure) == PsError.None && operandCount >= before + 10)
            {
                double Num(int depth) => Peek(depth).IsNumber ? Peek(depth).NumberValue : 0;
                (w0, w0y, w1x, w1y, vx, vy) = (Num(9), Num(8), Num(3), Num(2), Num(1), Num(0));
            }

            if (operandCount > before)
            {
                Pop(operandCount - before);
            }
        }

        if (g.WMode == 0)
        {
            vx = vy = 0;
            return (w0, w0y);
        }

        return (w1x, w1y);
    }

    /// <summary>The glyph name a glyph is selected by in a base font (its code through the Encoding), or null for a CID.</summary>
    private string? GlyphName(Glyph g, string? given)
    {
        if ((given ?? g.Name) is { } named)
        {
            return named;
        }

        int fontType = Lookup(g.Leaf, "FontType") is { Type: PsType.Integer } t ? t.IntegerValue : 1;
        if (fontType is 9 or 10 or 11 || g.Selector < 0)
        {
            return null;
        }

        if (Lookup(g.Leaf, "Encoding") is { Type: PsType.Array or PsType.PackedArray } encoding && g.Selector < encoding.Length)
        {
            PsObject n = encoding.ArraySpan[g.Selector];
            return n.Type switch
            {
                PsType.Name => n.AsName.ToString(),
                PsType.String => Encoding.Latin1.GetString(n.StringSpan),
                _ => ".notdef",
            };
        }

        return ".notdef";
    }

    private static long Type3Key(Glyph g, string? name)
    {
        return name is not null ? (long)(uint)name.GetHashCode(StringComparison.Ordinal) << 16 | (uint)(g.Selector & 0xFFFF) : (1L << 62) | (uint)g.Selector;
    }

    /// <summary>
    /// Paints one glyph at the current point (or measures it, or adds its outline) and moves the current point by its
    /// advance; the advance in user space comes back.
    /// </summary>
    private PsError ShowGlyph(Glyph g, string? givenName, TextMode mode, out double ux, out double uy, bool strokePath = false)
    {
        ux = uy = 0;
        Charge(4);
        PsDictionary leaf = g.Leaf;
        int fontType = FontTypeOf(leaf);
        string? name = GlyphName(g, givenName), faceName = name;
        double wx, wy, vx = 0, vy = 0;
        PsError error;
        PsObject procedure = PsObject.Null;
        PsOutlineFace? face = fontType is 0 or 3 or 10 or 32 ? null : GlyphFace(leaf, ref faceName, out procedure);
        if (fontType is 3 or 10 or 32 || procedure.Type != PsType.Null)
        {
            error = Type3Glyph(g, name, mode, procedure, out wx, out wy, out vx, out vy);
            if (error != PsError.None)
            {
                return error;
            }
        }
        else if (fontType is 0)
        {
            return PsError.InvalidFont;
        }
        else
        {
            (wx, wy) = Advance(g, name, face, faceName, out vx, out vy);
            if (mode != TextMode.Measure && graphics.Path.HasCurrentPoint)
            {
                error = OutlineGlyph(g, name, face, faceName, mode, vx, vy, strokePath);
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        (ux, uy) = g.Matrix.TransformDistance(wx, wy);
        if (mode != TextMode.Measure)
        {
            MoveCurrent(ux, uy);
        }

        return PsError.None;
    }

    /// <summary>
    /// The text a glyph stands for: what the font says itself, else from its name by the glyph list or the number in it, or from
    /// its CID through the font's ordering.
    /// </summary>
    private string? GlyphText(Glyph g, string? name, PsOutlineFace? face)
    {
        if (g.CodeText is { } fromCode)
        {
            return fromCode;
        }

        if (FontInfoText(g.Leaf, name, g.Selector) is { } given)
        {
            return given;
        }

        if (name == ".notdef")
        {
            // Some drivers leave the space out of the font and show the empty .notdef for it.
            return g is { Selector: ' ', Composite: false } ? " " : null;
        }

        if (name is not null)
        {
            // In a composite font a leaf's codes are parts of longer ones, and no characters of their own.
            return GlyphList.ToUnicode(name, face?.Dingbats == true) ?? (face is null || g.Composite ? null : NumberedGlyphText(g.Leaf, name, g.Selector));
        }

        if (Lookup(g.Leaf, "CIDSystemInfo") is { Type: PsType.Dictionary } info && Lookup(info.AsDictionary, "Ordering") is { } ordering)
        {
            string o = ordering.Type == PsType.String ? Encoding.Latin1.GetString(ordering.StringSpan) : Describe(ordering).TrimStart('/');
            if (PredefinedCMaps.CidToUnicode(o, g.Selector) is int c and > 0 && c <= 0x10FFFF && c is not (>= 0xD800 and <= 0xDFFF))
            {
                return char.ConvertFromUtf32(c);
            }
        }

        return null;
    }

    /// <summary>
    /// The text of a Type 3 glyph whose name the glyph list does not know, as bitmap fonts name them (dvips names its glyphs
    /// by number): its code when that is printable ASCII, which TeX's text fonts keep for letters, digits and punctuation.
    /// </summary>
    private static string? Type3CodeText(Glyph g, string? name)
    {
        return name is not null and not ".notdef" && g.Selector is >= 33 and <= 126 ? ((char)g.Selector).ToString() : null;
    }

    /// <summary>An outline glyph: PDF text in the face's embedded font, or its outline for charpath (or when it cannot be embedded).</summary>
    private PsError OutlineGlyph(Glyph g, string? name, PsOutlineFace? face, string? faceName, TextMode mode, double vx, double vy, bool strokePath)
    {
        if (face?.Face is not Typeface typeface)
        {
            return PsError.None;
        }

        bool found = faceName is not null ? face.TryGlyph(faceName, out ushort glyph) : face.TryGlyph(g.Selector, out glyph);
        if (face.IsSubstitute && (!found || faceName == ".notdef"))
        {
            // The substitute's .notdef is a box; the font it stands in for shows nothing.
            return PsError.None;
        }

        if (!found)
        {
            glyph = faceName is not null && face.TryGlyph(".notdef", out ushort notdef) ? notdef : (ushort)0;
        }

        if (!face.Reads(glyph))
        {
            Warn(PdfWarningCode.PostScriptError, "glyph:" + typeface.PostScriptName, $"The font {typeface.PostScriptName} has damaged glyphs; they were left out.");
            return PsError.None;
        }

        // Glyph space to device space, the origin at the current point (less the vertical origin in vertical writing).
        PsMatrix toUser = g.Matrix;
        (double ox, double oy) = (graphics.Path.CurrentX, graphics.Path.CurrentY);
        if (g.WMode == 1)
        {
            (double dvx, double dvy) = graphics.Matrix.TransformDistance(toUser.TransformDistance(vx, vy).X, toUser.TransformDistance(vx, vy).Y);
            ox -= dvx;
            oy -= dvy;
        }

        PsMatrix ctm = graphics.Matrix;
        PsMatrix glyphToDevice = new PsMatrix(1 / face.Scale, 0, 0, 1 / face.Scale, 0, 0).Multiply(toUser).Multiply(new PsMatrix(ctm.A, ctm.B, ctm.C, ctm.D, 0, 0));

        // The font matrix may move the glyph too, as [xs 0 0 -ys 0 ascent] makefont does (Windows drivers).
        glyphToDevice = glyphToDevice with { E = ox + glyphToDevice.E, F = oy + glyphToDevice.F };
        int paintType = Lookup(g.Leaf, "PaintType") is { Type: PsType.Integer } pt ? pt.IntegerValue : 0;
        if (mode == TextMode.CharPath || charPathTarget is not null)
        {
            PsPath outline = GlyphOutline(typeface, glyph, glyphToDevice);
            if (paintType == 2 && strokePath)
            {
                PsGraphicsState pen = graphics.Copy();
                pen.LineWidth = StrokeWidthOf(g.Leaf);
                pen.Matrix = new PsMatrix(1, 0, 0, 1, 0, 0).Multiply(toUser).Multiply(ctm);
                outline = StrokeOutline(outline, pen) ?? outline;
            }

            Charge(outline.PointCount);
            if (graphics.Path.PointCount + outline.PointCount > limits.MaxPathPoints)
            {
                return PsError.LimitCheck;
            }

            PsPath target = charPathTarget ?? WritablePath();
            double cx = graphics.Path.CurrentX, cy = graphics.Path.CurrentY;
            target.Append(outline);
            if (charPathTarget is null)
            {
                WritablePath().MoveTo(cx, cy);
            }

            return PsError.None;
        }

        if (!Painting || Device is not PostScriptPdfDevice pdf)
        {
            return PsError.None;
        }

        face.Embedded ??= face.Tables?.Embedded;
        if (face.Embedded is null && !face.CannotEmbed)
        {
            if (EmbeddedFont.CanEmbed(typeface) && Subsets(typeface))
            {
                face.Embedded = EmbeddedFont.For(pdf.ParentDocument, typeface);
                if (face.Tables is { } tables)
                {
                    tables.Embedded = face.Embedded;
                }
            }
            else
            {
                face.CannotEmbed = true;
            }
        }

        if (face.Embedded is not { } embedded)
        {
            // A face whose licence bits forbid embedding: its outline is filled.
            PsPath outline = GlyphOutline(typeface, glyph, glyphToDevice);
            Device.Fill(this, graphics, outline, evenOdd: false);
            return PsError.None;
        }

        int mode2 = paintType == 2 ? 1 : 0;
        double lineWidth = paintType == 2 ? StrokeWidthOf(g.Leaf) * Math.Sqrt(Math.Abs(toUser.Multiply(ctm).Determinant)) : 0;
        if (!pdf.ContinuesText(graphics, mode2, lineWidth))
        {
            if (!pdf.BeginText(this, graphics, mode2, lineWidth))
            {
                return PsError.None;
            }
        }

        double unitsPerEm = typeface.UnitsPerEm;
        PsMatrix textMatrix = new PsMatrix(unitsPerEm, 0, 0, unitsPerEm, 0, 0).Multiply(glyphToDevice);
        pdf.ShowGlyph(embedded.Reference, textMatrix, [(byte)(glyph >> 8), (byte)glyph], embedded.Width(glyph) / 1000);
        embedded.Use(glyph, GlyphText(g, name, face));
        return PsError.None;
    }

    /// <summary>Whether a face's tables hold together well enough to write a subset; a damaged one is drawn as outlines.</summary>
    private static bool Subsets(Typeface face)
    {
        try
        {
            _ = FontSubsetter.Subset(face, [(ushort)0], new SubsetOptions
            {
                Format = face.Outlines == FontOutlines.Cff ? SubsetFormat.BareCff : SubsetFormat.TrueType,
                RetainGlyphIds = true,
            });
            return true;
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    private double StrokeWidthOf(PsDictionary font)
    {
        return Lookup(font, "StrokeWidth") is { } w && w.IsNumber ? w.NumberValue : 0;
    }

    /// <summary>A glyph's outline as a device-space path.</summary>
    private static PsPath GlyphOutline(Typeface face, ushort glyph, PsMatrix toDevice)
    {
        OutlineToPath sink = new(toDevice);
        face.GetGlyphOutline(glyph, sink);
        return sink.Path;
    }

    private sealed class OutlineToPath(PsMatrix m) : IGlyphOutlineSink
    {
        private double lastX, lastY;

        public PsPath Path { get; } = new();

        public void MoveTo(float x, float y)
        {
            (double dx, double dy) = m.Transform(x, y);
            Path.MoveTo(dx, dy);
            (lastX, lastY) = (x, y);
        }

        public void LineTo(float x, float y)
        {
            (double dx, double dy) = m.Transform(x, y);
            Path.LineTo(dx, dy);
            (lastX, lastY) = (x, y);
        }

        public void QuadTo(float cx, float cy, float x, float y)
        {
            double c1x = lastX + ((2.0 / 3) * (cx - lastX)), c1y = lastY + ((2.0 / 3) * (cy - lastY));
            double c2x = x + ((2.0 / 3) * (cx - x)), c2y = y + ((2.0 / 3) * (cy - y));
            CubicTo((float)c1x, (float)c1y, (float)c2x, (float)c2y, x, y);
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            (double ax, double ay) = m.Transform(c1x, c1y);
            (double bx, double by) = m.Transform(c2x, c2y);
            (double dx, double dy) = m.Transform(x, y);
            Path.CurveTo(ax, ay, bx, by, dx, dy);
            (lastX, lastY) = (x, y);
        }

        public void Close()
        {
            Path.ClosePath();
        }
    }

    /// <summary>
    /// A Type 3 glyph (or CIDFontType 1), or a glyph whose CharStrings entry is a procedure, given in
    /// <paramref name="charStringsProcedure"/> (PLRM 5.9.3): shown from the PDF Type 3 font when <c>setcachedevice</c> let it be cached (a
    /// <c>setcharwidth</c> glyph is built for every show, as it takes the colour in force then); else its procedure runs
    /// with the CTM at glyph space, captured into the glyph's content stream when painting, gathered into the path for
    /// charpath, or run with painting off to measure it.
    /// </summary>
    private PsError Type3Glyph(Glyph g, string? name, TextMode mode, in PsObject charStringsProcedure, out double wx, out double wy, out double vx, out double vy)
    {
        wx = wy = vx = vy = 0;
        PsDictionary leaf = g.Leaf;
        int fid = Lookup(leaf, "FID") is { Type: PsType.FontId } f ? f.IntegerValue : 0;
        PostScriptPdfDevice? pdf = Device as PostScriptPdfDevice;
        bool painting = mode == TextMode.Show && Painting && pdf is not null && charPathTarget is null;
        if (!type3Faces.TryGetValue(fid, out PsType3Face? t3) && pdf is not null)
        {
            t3 = new PsType3Face(pdf.ParentDocument, Type3Em(leaf));
            type3Faces[fid] = t3;
        }

        long key = Type3Key(g, name);
        PsMatrix ctm = graphics.Matrix;
        (double ox, double oy) = (graphics.Path.CurrentX, graphics.Path.CurrentY);
        bool hasPoint = graphics.Path.HasCurrentPoint;
        if (mode != TextMode.CharPath && t3 is not null && t3.TryGet(key, out PdfReference cachedFont, out byte cachedCode, out wx, out wy, out var cachedVertical))
        {
            if (g.WMode == 1 && cachedVertical is { } kept)
            {
                (wx, wy, vx, vy) = kept;
                (double sx, double sy) = VerticalShift(g, ctm, vx, vy);
                (ox, oy) = (ox - sx, oy - sy);
            }

            if (painting && hasPoint)
            {
                ShowType3(pdf!, g, cachedFont, cachedCode, wx, ox, oy);
            }

            return PsError.None;
        }

        PsObject procedure;
        PsObject selector;
        bool inFont = charStringsProcedure.Type != PsType.Null;
        if (inFont)
        {
            // It takes the code when text is shown, or the name glyphshow was given.
            procedure = charStringsProcedure;
            selector = g.Selector >= 0 ? PsObject.Integer(g.Selector) : NameObject(name!);
        }
        else if (Lookup(leaf, "CIDFontType") is { Type: PsType.Integer, IntegerValue: 4 })
        {
            procedure = BitmapGlyphProcedure();
            selector = PsObject.Integer(g.Selector);
        }
        else if (Lookup(leaf, "BuildGlyph") is { } glyphProc && IsProcedure(glyphProc))
        {
            procedure = glyphProc;
            selector = name is not null ? NameObject(name) : PsObject.Integer(g.Selector);
        }
        else if (Lookup(leaf, "BuildChar") is { } charProc && IsProcedure(charProc))
        {
            procedure = charProc;
            selector = PsObject.Integer(g.Selector & 0xFF);
        }
        else
        {
            return PsError.InvalidFont;
        }

        if (buildDepth >= MaxBuildDepth)
        {
            return PsError.LimitCheck;
        }

        // The glyph's CTM: the font matrix, then the CTM moved to the current point.
        PsMatrix glyphCtm = g.Matrix.Multiply(new PsMatrix(ctm.A, ctm.B, ctm.C, ctm.D, hasPoint ? ox : ctm.E, hasPoint ? oy : ctm.F));
        bool capture = painting && hasPoint && glyphCtm.TryInvert(out _);
        GlyphBuild glyphBuild = new() { Capturing = capture };
        GlyphBuild? outer = build;
        PsPath? outerTarget = charPathTarget;
        int depth = graphicsStack.Count;
        PsError gsave = GSave();
        if (gsave != PsError.None)
        {
            return gsave;
        }

        graphics.Matrix = glyphCtm;
        graphics.Path = new PsPath();
        graphics.PathShared = false;
        if (hasPoint)
        {
            // The glyph origin is the current point (PLRM 5.7).
            graphics.Path.MoveTo(glyphCtm.E, glyphCtm.F);
        }

        if (mode == TextMode.Measure || (!capture && mode != TextMode.CharPath))
        {
            graphics.NullDevice = true;
        }

        PsPath? gathered = mode == TextMode.CharPath ? new PsPath() : null;
        (PdfReference Font, byte Code)? captured = null;
        charPathTarget = gathered ?? (capture ? null : charPathTarget);
        if (capture)
        {
            glyphCtm.TryInvert(out PsMatrix toGlyph);

            // The clip in force applies to the text as shown; the glyph's content holds only the clips it sets itself.
            graphics.Clip = null;
            pdf!.BeginGlyph(toGlyph, null);
        }

        build = glyphBuild;
        buildDepth++;
        PsError error;
        bool captureOpen = capture;
        try
        {
            if (!HasRoom(2))
            {
                error = PsError.StackOverflow;
            }
            else
            {
                int dictionariesBefore = dictionaryCount;
                if (!inFont)
                {
                    Push(PsObject.Dictionary(leaf));
                }

                Push(selector);
                PsObject savedRoot = rootFont;
                if (g.Composite)
                {
                    rootFont = graphics.Font;
                }

                graphics.Font = PsObject.Dictionary(leaf);
                error = inFont ? Begin(dictionaries[0]) : PsError.None;
                if (inFont && error == PsError.None)
                {
                    error = Begin(PsObject.Dictionary(leaf));
                }

                if (error == PsError.None)
                {
                    error = Call(procedure);
                }

                while (inFont && dictionaryCount > dictionariesBefore && End() == PsError.None)
                {
                }

                rootFont = savedRoot;
            }

            if (capture)
            {
                captureOpen = false;
                (byte[] content, PdfDictionary resources) = pdf!.EndGlyph();
                if (error == PsError.None)
                {
                    string prefix = glyphBuild.Uncolored && glyphBuild.Box is { } box
                        ? FormattableString.Invariant($"{Real(glyphBuild.Wx)} {Real(glyphBuild.Wy)} {Real(box[0])} {Real(box[1])} {Real(box[2])} {Real(box[3])} d1\n")
                        : FormattableString.Invariant($"{Real(glyphBuild.Wx)} {Real(glyphBuild.Wy)} d0\n");
                    byte[] stream = [.. Encoding.ASCII.GetBytes(prefix), .. content];
                    string? text = g.Composite ? null : GlyphText(g, name, null) ?? Type3CodeText(g, name);
                    int fontCount = t3!.FontCount;
                    captured = t3.Add(key, glyphBuild.Uncolored, g.Composite || name is null ? -1 : g.Selector & 0xFF, g.Composite ? null : name, text, stream, resources, glyphBuild.Wx, glyphBuild.Wy, glyphBuild.Uncolored ? glyphBuild.Box : null, out bool added, glyphBuild.Vertical);
                    if (added)
                    {
                        // A PDF font holds tables of 256 codes.
                        Charge(64 + (stream.Length / 16));
                        Allocate(stream.Length + 512 + ((t3.FontCount - fontCount) * 8192L));
                    }
                }
            }
        }
        finally
        {
            if (captureOpen)
            {
                pdf!.EndGlyph();
            }

            buildDepth--;
            build = outer;
            charPathTarget = outerTarget;

            // Whatever gsaves the procedure left go with it, and its own grestore of the glyph's state is not done twice.
            while (graphicsStack.Count > depth + 1 && graphicsStack[^1].SaveLevel == 0)
            {
                graphicsStack.RemoveAt(graphicsStack.Count - 1);
            }

            if (graphicsStack.Count > depth)
            {
                GRestore();
            }
        }

        if (error != PsError.None)
        {
            return error;
        }

        wx = glyphBuild.Wx;
        wy = glyphBuild.Wy;
        double shiftX = 0, shiftY = 0;
        if (g.WMode == 1 && glyphBuild.Vertical is { } v)
        {
            // The glyph's origin lies v before the current point (PLRM 5.4).
            (wx, wy, vx, vy) = v;
            (shiftX, shiftY) = VerticalShift(g, ctm, vx, vy);
        }

        if (gathered is not null)
        {
            Charge(gathered.PointCount);
            PsPath target = outerTarget ?? WritablePath();
            if (target.PointCount + gathered.PointCount > limits.MaxPathPoints)
            {
                return PsError.LimitCheck;
            }

            target.Append(gathered, -shiftX, -shiftY);
            if (outerTarget is null)
            {
                WritablePath().MoveTo(ox, oy);
            }
        }
        else if (captured is { } shown)
        {
            ShowType3(pdf!, g, shown.Font, shown.Code, wx, ox - shiftX, oy - shiftY);
        }

        return PsError.None;
    }

    /// <summary>The vector v of a glyph written vertically, from glyph space to device space.</summary>
    private static (double X, double Y) VerticalShift(Glyph g, in PsMatrix ctm, double vx, double vy)
    {
        (double x, double y) = g.Matrix.TransformDistance(vx, vy);
        return ctm.TransformDistance(x, y);
    }

    private void ShowType3(PostScriptPdfDevice pdf, Glyph g, PdfReference font, byte code, double wx, double ox, double oy)
    {
        if (!pdf.ContinuesText(graphics, 0, 0))
        {
            if (!pdf.BeginText(this, graphics, 0, 0))
            {
                return;
            }
        }

        PsMatrix ctm = graphics.Matrix;
        PsMatrix m = g.Matrix.Multiply(new PsMatrix(ctm.A, ctm.B, ctm.C, ctm.D, 0, 0));
        double em = type3Faces.TryGetValue(Lookup(g.Leaf, "FID") is { Type: PsType.FontId } f ? f.IntegerValue : 0, out PsType3Face? face) ? face.Em : 1;
        pdf.ShowGlyph(font, new PsMatrix(m.A * em, m.B * em, m.C * em, m.D * em, ox + m.E, oy + m.F), [code], wx / em);
    }

    /// <summary>
    /// A Type 3 font's em in glyph units: its FontBBox's height when it has one (bitmap fonts use pixels), else 0, and the
    /// first glyph decides (<see cref="PsType3Face.Em"/>).
    /// </summary>
    private double Type3Em(PsDictionary leaf)
    {
        double em = 0;
        if (Lookup(leaf, "FontBBox") is { Type: PsType.Array or PsType.PackedArray, Length: 4 } box && box.Access < PsAccess.ExecuteOnly)
        {
            ReadOnlySpan<PsObject> b = box.ArraySpan;
            if (b[1].IsNumber && b[3].IsNumber)
            {
                em = Math.Abs(b[3].NumberValue - b[1].NumberValue);
            }
        }

        return double.IsFinite(em) && em is >= 1e-3 and <= 1e6 ? em : 0;
    }

    private static string Real(double value)
    {
        return Math.Round(value, 5).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
    }
}
