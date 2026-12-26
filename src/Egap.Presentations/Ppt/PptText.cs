using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>A colour of text ([MS-PPT] 2.12.2 ColorIndexStruct): red, green, blue and an index (0-7 a scheme colour, 0xFE the RGB).</summary>
internal readonly record struct PptColor(byte Red, byte Green, byte Blue, byte Index)
{
    public static PptColor From(uint value) => new((byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24));
}

/// <summary>A paragraph's formatting as a TextPFException holds it ([MS-PPT] 2.9.18); null where it does not say.</summary>
internal sealed class PptParagraphFormat
{
    public bool? HasBullet { get; set; }

    public bool? BulletHasFont { get; set; }

    public bool? BulletHasColor { get; set; }

    public bool? BulletHasSize { get; set; }

    public char? BulletChar { get; set; }

    public int? BulletFont { get; set; }

    public int? BulletSize { get; set; }

    public PptColor? BulletColor { get; set; }

    public int? Align { get; set; }

    public int? LineSpacing { get; set; }

    public int? SpaceBefore { get; set; }

    public int? SpaceAfter { get; set; }

    public int? LeftMargin { get; set; }

    public int? Indent { get; set; }

    public int? DefaultTab { get; set; }

    public List<(int Position, int Kind)>? Tabs { get; set; }

    public int? FontAlign { get; set; }

    public int? Direction { get; set; }

    /// <summary>The automatic numbering scheme (TextAutoNumberSchemeEnum, [MS-PPT] 2.13.28) from the PowerPoint 2000 extension; null for a bullet character.</summary>
    public int? AutoNumberScheme { get; set; }

    /// <summary>The first number of the automatic numbering.</summary>
    public int? AutoNumberStart { get; set; }

    /// <summary>This format with <paramref name="over"/>'s values on top.</summary>
    public PptParagraphFormat With(PptParagraphFormat? over)
    {
        if (over is null)
        {
            return this;
        }

        return new PptParagraphFormat
        {
            HasBullet = over.HasBullet ?? HasBullet,
            BulletHasFont = over.BulletHasFont ?? BulletHasFont,
            BulletHasColor = over.BulletHasColor ?? BulletHasColor,
            BulletHasSize = over.BulletHasSize ?? BulletHasSize,
            BulletChar = over.BulletChar ?? BulletChar,
            BulletFont = over.BulletFont ?? BulletFont,
            BulletSize = over.BulletSize ?? BulletSize,
            BulletColor = over.BulletColor ?? BulletColor,
            Align = over.Align ?? Align,
            LineSpacing = over.LineSpacing ?? LineSpacing,
            SpaceBefore = over.SpaceBefore ?? SpaceBefore,
            SpaceAfter = over.SpaceAfter ?? SpaceAfter,
            LeftMargin = over.LeftMargin ?? LeftMargin,
            Indent = over.Indent ?? Indent,
            DefaultTab = over.DefaultTab ?? DefaultTab,
            Tabs = over.Tabs ?? Tabs,
            FontAlign = over.FontAlign ?? FontAlign,
            Direction = over.Direction ?? Direction,
            AutoNumberScheme = over.AutoNumberScheme ?? AutoNumberScheme,
            AutoNumberStart = over.AutoNumberStart ?? AutoNumberStart,
        };
    }
}

/// <summary>A run's formatting as a TextCFException holds it ([MS-PPT] 2.9.6); null where it does not say.</summary>
internal sealed class PptRunFormat
{
    public bool? Bold { get; set; }

    public bool? Italic { get; set; }

    public bool? Underline { get; set; }

    public bool? Shadow { get; set; }

    public bool? Emboss { get; set; }

    public int? Font { get; set; }

    public int? EastAsianFont { get; set; }

    public int? SymbolFont { get; set; }

    public int? Size { get; set; }

    public PptColor? Color { get; set; }

    public int? Position { get; set; }

    /// <summary>The index of the run's entry in the StyleTextProp9Atom (the pp9rt bits of its style), or null.</summary>
    public int? Style9 { get; set; }

    public PptRunFormat With(PptRunFormat? over)
    {
        if (over is null)
        {
            return this;
        }

        return new PptRunFormat
        {
            Bold = over.Bold ?? Bold,
            Italic = over.Italic ?? Italic,
            Underline = over.Underline ?? Underline,
            Shadow = over.Shadow ?? Shadow,
            Emboss = over.Emboss ?? Emboss,
            Font = over.Font ?? Font,
            EastAsianFont = over.EastAsianFont ?? EastAsianFont,
            SymbolFont = over.SymbolFont ?? SymbolFont,
            Size = over.Size ?? Size,
            Color = over.Color ?? Color,
            Position = over.Position ?? Position,
            Style9 = over.Style9 ?? Style9,
        };
    }
}

/// <summary>A text type's master levels (TxMasterStyleAtom, [MS-PPT] 2.9.35): a paragraph and a run format for each of five levels.</summary>
internal sealed class PptMasterStyle
{
    public PptParagraphFormat[] Paragraphs { get; } = [.. Enumerable.Range(0, 5).Select(_ => new PptParagraphFormat())];

    public PptRunFormat[] Runs { get; } = [.. Enumerable.Range(0, 5).Select(_ => new PptRunFormat())];
}

/// <summary>A paragraph of a text body: its level, format and runs (the text of each with its format), the mark's format last.</summary>
internal sealed record PptParagraph(int Level, PptParagraphFormat Format, List<(string Text, PptRunFormat Format, int Start)> Runs, PptRunFormat End);

/// <summary>
/// Text of PowerPoint 97-2003 records ([MS-PPT] 2.9): the formatting exceptions of StyleTextPropAtom and TxMasterStyleAtom,
/// and text bodies cut into paragraphs and runs, written as DrawingML.
/// </summary>
internal static class PptText
{
    private const double EmuPerMaster = 914400.0 / 576;

    /// <summary>Text types ([MS-PPT] 2.13.33 TextTypeEnum).</summary>
    public const int Title = 0, Body = 1, Notes = 2, Other = 4, CenterBody = 5, CenterTitle = 6, HalfBody = 7, QuarterBody = 8;

    /// <summary>A TextPFException at <paramref name="at"/>; moves past it.</summary>
    public static PptParagraphFormat ReadParagraph(ReadOnlySpan<byte> data, ref int at)
    {
        PptParagraphFormat format = new();
        uint masks = U32(data, ref at);
        if ((masks & 0xF) != 0)
        {
            int flags = U16(data, ref at);
            if ((masks & 0x1) != 0)
            {
                format.HasBullet = (flags & 0x1) != 0;
            }

            if ((masks & 0x2) != 0)
            {
                format.BulletHasFont = (flags & 0x2) != 0;
            }

            if ((masks & 0x4) != 0)
            {
                format.BulletHasColor = (flags & 0x4) != 0;
            }

            if ((masks & 0x8) != 0)
            {
                format.BulletHasSize = (flags & 0x8) != 0;
            }
        }

        if ((masks & 0x80) != 0)
        {
            format.BulletChar = (char)U16(data, ref at);
        }

        if ((masks & 0x10) != 0)
        {
            format.BulletFont = U16(data, ref at);
        }

        if ((masks & 0x40) != 0)
        {
            format.BulletSize = S16(data, ref at);
        }

        if ((masks & 0x20) != 0)
        {
            format.BulletColor = PptColor.From(U32(data, ref at));
        }

        if ((masks & 0x800) != 0)
        {
            format.Align = U16(data, ref at);
        }

        if ((masks & 0x1000) != 0)
        {
            format.LineSpacing = S16(data, ref at);
        }

        if ((masks & 0x2000) != 0)
        {
            format.SpaceBefore = S16(data, ref at);
        }

        if ((masks & 0x4000) != 0)
        {
            format.SpaceAfter = S16(data, ref at);
        }

        if ((masks & 0x100) != 0)
        {
            format.LeftMargin = S16(data, ref at);
        }

        if ((masks & 0x400) != 0)
        {
            format.Indent = S16(data, ref at);
        }

        if ((masks & 0x8000) != 0)
        {
            format.DefaultTab = U16(data, ref at);
        }

        if ((masks & 0x100000) != 0)
        {
            format.Tabs = Tabs(data, ref at);
        }

        if ((masks & 0x10000) != 0)
        {
            format.FontAlign = U16(data, ref at);
        }

        if ((masks & 0xE0000) != 0)
        {
            U16(data, ref at);
        }

        if ((masks & 0x200000) != 0)
        {
            format.Direction = U16(data, ref at);
        }

        return format;
    }

    /// <summary>A TextCFException at <paramref name="at"/>; moves past it.</summary>
    public static PptRunFormat ReadRun(ReadOnlySpan<byte> data, ref int at)
    {
        PptRunFormat format = new();
        uint masks = U32(data, ref at);
        if ((masks & 0xFFFF) != 0)
        {
            int style = U16(data, ref at);
            if ((masks & 0x1) != 0)
            {
                format.Bold = (style & 0x1) != 0;
            }

            if ((masks & 0x2) != 0)
            {
                format.Italic = (style & 0x2) != 0;
            }

            if ((masks & 0x4) != 0)
            {
                format.Underline = (style & 0x4) != 0;
            }

            if ((masks & 0x10) != 0)
            {
                format.Shadow = (style & 0x10) != 0;
            }

            if ((masks & 0x200) != 0)
            {
                format.Emboss = (style & 0x200) != 0;
            }

            if ((masks & 0x3C00) != 0)
            {
                format.Style9 = (style >> 10) & 0xF;
            }
        }

        if ((masks & 0x10000) != 0)
        {
            format.Font = U16(data, ref at);
        }

        if ((masks & 0x200000) != 0)
        {
            format.EastAsianFont = U16(data, ref at);
        }

        if ((masks & 0x400000) != 0)
        {
            U16(data, ref at);
        }

        if ((masks & 0x800000) != 0)
        {
            format.SymbolFont = U16(data, ref at);
        }

        if ((masks & 0x20000) != 0)
        {
            format.Size = U16(data, ref at);
        }

        if ((masks & 0x40000) != 0)
        {
            format.Color = PptColor.From(U32(data, ref at));
        }

        if ((masks & 0x80000) != 0)
        {
            format.Position = S16(data, ref at);
        }

        return format;
    }

    /// <summary>A TxMasterStyleAtom's levels; the center and half/quarter body types give each level's number first.</summary>
    public static PptMasterStyle ReadMaster(PptRecord atom, PptMasterStyle? inherited = null)
    {
        PptMasterStyle style = new();
        if (inherited is not null)
        {
            for (int i = 0; i < 5; i++)
            {
                style.Paragraphs[i] = inherited.Paragraphs[i];
                style.Runs[i] = inherited.Runs[i];
            }
        }

        ReadOnlySpan<byte> data = atom.Bytes;
        int at = 0;
        int levels = Math.Min(U16(data, ref at), 5);
        for (int i = 0; i < levels && at < data.Length; i++)
        {
            int level = i;
            if (atom.Instance >= CenterBody)
            {
                level = Math.Clamp(U16(data, ref at), 0, 4);
            }

            style.Paragraphs[level] = style.Paragraphs[level].With(ReadParagraph(data, ref at));
            style.Runs[level] = style.Runs[level].With(ReadRun(data, ref at));
        }

        return style;
    }

    /// <summary>
    /// The paragraphs of a text body: the text (paragraphs end at a carriage return) with a StyleTextPropAtom's paragraph runs
    /// (character count, level, format) and character runs. The paragraphs, their tab stops, their runs and line breaks
    /// count against <paramref name="reader"/>'s limit on elements.
    /// </summary>
    public static List<PptParagraph> Paragraphs(PptReader reader, string text, PptRecord style, PptRecord style9 = default)
    {
        List<(int? Scheme, int? Start)?> numbering = Numbering(style9);
        List<(int Count, int Level, PptParagraphFormat Format)> paragraphRuns = [];
        List<(int Count, PptRunFormat Format)> characterRuns = [];
        if (!style.IsEmpty)
        {
            ReadOnlySpan<byte> data = style.Bytes;
            int at = 0;
            int covered = 0;
            while (covered <= text.Length && at + 6 <= data.Length)
            {
                int count = (int)Math.Min(U32(data, ref at), int.MaxValue);
                int level = U16(data, ref at);
                paragraphRuns.Add((count, level, ReadParagraph(data, ref at)));
                covered += Math.Max(count, 1);
            }

            covered = 0;
            while (covered <= text.Length && at + 4 <= data.Length)
            {
                int count = (int)Math.Min(U32(data, ref at), int.MaxValue);
                characterRuns.Add((count, ReadRun(data, ref at)));
                covered += Math.Max(count, 1);
            }
        }

        bool breaks = text.Contains('\v', StringComparison.Ordinal);
        List<PptParagraph> paragraphs = [];
        int start = 0;
        int paragraphRun = 0, paragraphRunStart = 0;
        int characterRun = 0, characterRunStart = 0;
        while (start <= text.Length)
        {
            int end = text.IndexOf('\r', start);
            if (end < 0)
            {
                end = text.Length;
            }

            while (paragraphRun < paragraphRuns.Count - 1 && start >= paragraphRunStart + paragraphRuns[paragraphRun].Count)
            {
                paragraphRunStart += paragraphRuns[paragraphRun].Count;
                paragraphRun++;
            }

            (int _, int level, PptParagraphFormat format) = paragraphRun < paragraphRuns.Count ? paragraphRuns[paragraphRun] : (0, 0, new PptParagraphFormat());
            List<(string, PptRunFormat, int)> runs = [];
            int at = start;
            while (at < end)
            {
                while (characterRun < characterRuns.Count - 1 && at >= characterRunStart + characterRuns[characterRun].Count)
                {
                    characterRunStart += characterRuns[characterRun].Count;
                    characterRun++;
                }

                PptRunFormat run = characterRun < characterRuns.Count ? characterRuns[characterRun].Format : new PptRunFormat();
                int runEnd = characterRun < characterRuns.Count && characterRun < characterRuns.Count - 1 ? Math.Min(end, characterRunStart + characterRuns[characterRun].Count) : end;
                if (runEnd <= at)
                {
                    runEnd = end;
                }

                reader.Count(breaks ? 1 + text.AsSpan(at, runEnd - at).Count('\v') : 1);
                runs.Add((text[at..runEnd], run, at));
                at = runEnd;
            }

            while (characterRun < characterRuns.Count - 1 && end >= characterRunStart + characterRuns[characterRun].Count)
            {
                characterRunStart += characterRuns[characterRun].Count;
                characterRun++;
            }

            PptRunFormat mark = characterRun < characterRuns.Count ? characterRuns[characterRun].Format : new PptRunFormat();
            int entry = (runs.Count > 0 ? runs[0].Item2 : mark).Style9 ?? 0;
            if (entry < numbering.Count && numbering[entry] is { } number)
            {
                format = format.With(new PptParagraphFormat { AutoNumberScheme = number.Scheme ?? 3, AutoNumberStart = number.Start ?? 1 });
            }

            reader.Count(1 + (format.Tabs?.Count ?? 0));
            paragraphs.Add(new PptParagraph(Math.Clamp(level, 0, 4), format, runs, mark));
            start = end + 1;
        }

        return paragraphs;
    }

    /// <summary>
    /// The automatic numbering of each entry of a StyleTextProp9Atom ([MS-PPT] 2.9.20): an entry is a TextPFException9, a
    /// TextCFException9 and a TextSIException; its numbering is null unless fBulletHasAutoNumber is on, and its scheme and
    /// start null where it does not say. Entries stop at one this reader cannot step over.
    /// </summary>
    private static List<(int? Scheme, int? Start)?> Numbering(PptRecord style9)
    {
        List<(int? Scheme, int? Start)?> entries = [];
        if (style9.IsEmpty)
        {
            return entries;
        }

        ReadOnlySpan<byte> data = style9.Bytes;
        int at = 0;
        while (at + 12 <= data.Length && entries.Count < 16)
        {
            uint pf = U32(data, ref at);
            if ((pf & ~0x03800000u) != 0)
            {
                break;
            }

            if ((pf & 0x00800000) != 0)
            {
                at += 2;
            }

            bool numbered = (pf & 0x02000000) != 0 && U16(data, ref at) != 0;
            int? scheme = null, start = null;
            if ((pf & 0x01000000) != 0)
            {
                scheme = U16(data, ref at);
                start = (short)U16(data, ref at);
            }

            uint cf = U32(data, ref at);
            if ((cf & ~0x00100000u) != 0)
            {
                break;
            }

            if ((cf & 0x00100000) != 0)
            {
                at += 4;
            }

            uint si = U32(data, ref at);
            if ((si & ~0x267u) != 0)
            {
                break;
            }

            at += 2 * (int)(si & 1) + 2 * (int)((si >> 1) & 1) + 2 * (int)((si >> 2) & 1) + 2 * (int)((si >> 6) & 1) + 4 * (int)((si >> 5) & 1);
            if ((si & 0x200) != 0)
            {
                int count = (int)Math.Min(U32(data, ref at), (uint)data.Length);
                at += count * 4;
            }

            if (at > data.Length)
            {
                break;
            }

            entries.Add(numbered ? (scheme, start) : null);
        }

        return entries;
    }

    /// <summary>The DrawingML names of TextAutoNumberSchemeEnum ([MS-PPT] 2.13.28), by value.</summary>
    private static readonly string[] AutoNumberSchemes =
    [
        "alphaLcPeriod", "alphaUcPeriod", "arabicParenR", "arabicPeriod", "romanLcParenBoth", "romanLcParenR", "romanLcPeriod",
        "romanUcPeriod", "alphaLcParenBoth", "alphaLcParenR", "alphaUcParenBoth", "alphaUcParenR", "arabicParenBoth", "arabicPlain",
        "romanUcParenBoth", "romanUcParenR", "ea1ChsPlain", "ea1ChsPeriod", "circleNumDbPlain", "circleNumWdWhitePlain",
        "circleNumWdBlackPlain", "ea1ChtPlain", "ea1ChtPeriod", "arabic1Minus", "arabic2Minus", "hebrew2Minus", "ea1JpnKorPlain",
        "ea1JpnKorPeriod", "arabicDbPlain", "arabicDbPeriod", "thaiAlphaPeriod", "thaiAlphaParenR", "thaiAlphaParenBoth",
        "thaiNumPeriod", "thaiNumParenR", "thaiNumParenBoth", "hindiAlphaPeriod", "hindiNumPeriod", "ea1JpnChsDbPeriod",
        "hindiNumParenR", "hindiAlpha1Period",
    ];

    /// <summary>A length in master units (576 an inch) as EMUs.</summary>
    public static long Emu(int master) => (long)Math.Round(master * EmuPerMaster);

    /// <summary>A paragraph format as an <c>a:pPr</c> or level element (<paramref name="name"/>), its run format as the level's <c>a:defRPr</c> when given.</summary>
    public static XElement ParagraphProperties(XName name, PptParagraphFormat format, int? level, PptRunFormat? defaults, PptStyleContext context)
    {
        XNamespace a = PptxNames.A;
        XElement pPr = new(name);
        if (format.LeftMargin is { } left)
        {
            pPr.Add(new XAttribute("marL", Emu(left)));
            if (format.Indent is { } indent)
            {
                pPr.Add(new XAttribute("indent", Emu(indent - left)));
            }
        }
        else if (format.Indent is { } indent)
        {
            pPr.Add(new XAttribute("indent", Emu(indent)));
        }

        if (level is > 0)
        {
            pPr.Add(new XAttribute("lvl", level.Value));
        }

        if (format.Align is { } align)
        {
            pPr.Add(new XAttribute("algn", align switch
            {
                1 => "ctr",
                2 => "r",
                3 => "just",
                4 => "dist",
                5 => "thaiDist",
                6 => "justLow",
                _ => "l",
            }));
        }

        if (format.DefaultTab is { } tab)
        {
            pPr.Add(new XAttribute("defTabSz", Emu(tab)));
        }

        if (format.FontAlign is { } fontAlign)
        {
            pPr.Add(new XAttribute("fontAlgn", fontAlign switch { 0 => "base", 1 => "t", 2 => "ctr", 3 => "b", _ => "auto" }));
        }

        if (format.Direction is 1)
        {
            pPr.Add(new XAttribute("rtl", "1"));
        }

        Spacing(pPr, a + "lnSpc", format.LineSpacing);
        Spacing(pPr, a + "spcBef", format.SpaceBefore);
        Spacing(pPr, a + "spcAft", format.SpaceAfter);
        if (format.HasBullet == false)
        {
            pPr.Add(new XElement(a + "buNone"));
        }
        else if (format.HasBullet == true || format.AutoNumberScheme is not null)
        {
            if (format.BulletHasColor == true && format.BulletColor is { } color && context.Color(color) is { } fill)
            {
                pPr.Add(new XElement(a + "buClr", fill));
            }

            if (format.BulletHasSize == true && format.BulletSize is { } size)
            {
                pPr.Add(size > 0
                    ? new XElement(a + "buSzPct", new XAttribute("val", Math.Clamp(size, 25, 400) * 1000))
                    : new XElement(a + "buSzPts", new XAttribute("val", Math.Clamp(-size, 1, 4000) * 100)));
            }

            if (format.BulletHasFont == true && format.BulletFont is { } font && context.FontName(font) is { } typeface)
            {
                pPr.Add(new XElement(a + "buFont", new XAttribute("typeface", typeface)));
            }

            if (format.AutoNumberScheme is { } scheme)
            {
                XElement autoNumber = new(a + "buAutoNum", new XAttribute("type", AutoNumberSchemes[scheme is >= 0 and < 41 ? scheme : 3]));
                if (format.AutoNumberStart is { } first and not 1)
                {
                    autoNumber.Add(new XAttribute("startAt", Math.Clamp(first, 1, 32767)));
                }

                pPr.Add(autoNumber);
            }
            else
            {
                char bullet = format.BulletChar is { } c && c >= ' ' ? c : '•';
                pPr.Add(new XElement(a + "buChar", new XAttribute("char", bullet.ToString())));
            }
        }

        if (format.Tabs is { Count: > 0 } tabs)
        {
            pPr.Add(new XElement(a + "tabLst", tabs.OrderBy(t => t.Position).Select(t => new XElement(a + "tab",
                new XAttribute("pos", Emu(t.Position)), new XAttribute("algn", t.Kind switch { 1 => "ctr", 2 => "r", 3 => "dec", _ => "l" })))));
        }

        if (defaults is not null)
        {
            pPr.Add(RunProperties(a + "defRPr", defaults, context, null));
        }

        return pPr;
    }

    /// <summary>A run format as an <c>a:rPr</c> (or <c>a:defRPr</c>, <c>a:endParaRPr</c>): <paramref name="name"/>.</summary>
    public static XElement RunProperties(XName name, PptRunFormat format, PptStyleContext context, XElement? link)
    {
        XNamespace a = PptxNames.A;
        XElement rPr = new(name);
        if (format.Size is { } size and > 0)
        {
            rPr.Add(new XAttribute("sz", Math.Clamp(size, 1, 4000) * 100));
        }

        if (format.Bold is { } bold)
        {
            rPr.Add(new XAttribute("b", bold ? "1" : "0"));
        }

        if (format.Italic is { } italic)
        {
            rPr.Add(new XAttribute("i", italic ? "1" : "0"));
        }

        if (format.Underline is { } underline)
        {
            rPr.Add(new XAttribute("u", underline ? "sng" : "none"));
        }

        if (format.Position is { } position && position != 0)
        {
            rPr.Add(new XAttribute("baseline", Math.Clamp(position, -100, 100) * 1000));
        }

        if (format.Color is { } color && context.Color(color) is { } fill)
        {
            rPr.Add(new XElement(a + "solidFill", fill));
        }

        if (format.Shadow == true)
        {
            rPr.Add(new XElement(a + "effectLst", new XElement(a + "outerShdw", new XAttribute("blurRad", 38100), new XAttribute("dist", 38100), new XAttribute("dir", 2700000), new XAttribute("algn", "tl"),
                new XElement(a + "srgbClr", new XAttribute("val", "000000"), new XElement(a + "alpha", new XAttribute("val", 43137))))));
        }

        if (format.Font is { } font && context.FontName(font) is { } latin)
        {
            rPr.Add(new XElement(a + "latin", new XAttribute("typeface", latin)));
        }

        if (format.EastAsianFont is { } ea && context.FontName(ea) is { } eaName)
        {
            rPr.Add(new XElement(a + "ea", new XAttribute("typeface", eaName)));
        }

        if (format.Font is { } cs && context.FontName(cs) is { } csName)
        {
            rPr.Add(new XElement(a + "cs", new XAttribute("typeface", csName)));
        }

        if (format.SymbolFont is { } symbol && context.FontName(symbol) is { } symbolName)
        {
            rPr.Add(new XElement(a + "sym", new XAttribute("typeface", symbolName)));
        }

        if (link is not null)
        {
            rPr.Add(link);
        }

        return rPr;
    }

    /// <summary>
    /// The text body's paragraphs as <c>a:p</c> elements: runs with their own formats, a line break for a vertical tab, the
    /// slide number and date fields where the text's meta characters are, and links over the ranges that have them.
    /// </summary>
    public static IEnumerable<XElement> Write(List<PptParagraph> paragraphs, PptStyleContext context, IReadOnlyDictionary<int, string> fields, IReadOnlyList<(int Start, int End, XElement Link)> links)
    {
        XNamespace a = PptxNames.A;
        (int Start, XElement? Link)[] segments = Segments(links);
        bool linked = segments.Length > 0;
        int next = 0;
        foreach (PptParagraph paragraph in paragraphs)
        {
            XElement p = new(a + "p");
            XElement pPr = ParagraphProperties(a + "pPr", paragraph.Format, paragraph.Level, null, context);
            if (pPr.HasAttributes || pPr.HasElements)
            {
                p.Add(pPr);
            }

            foreach ((string text, PptRunFormat format, int start) in paragraph.Runs)
            {
                StringBuilder pending = new();
                int pendingStart = start;
                void Flush(int upTo)
                {
                    if (pending.Length == 0)
                    {
                        return;
                    }

                    XElement? link = LinkAt(segments, pendingStart);
                    p.Add(new XElement(a + "r", RunProperties(a + "rPr", format, context, link is null ? null : new XElement(link)), new XElement(a + "t", pending.ToString())));
                    pending.Clear();
                    pendingStart = upTo;
                }

                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    int position = start + i;

                    // A run ends where a link starts or ends.
                    if (linked)
                    {
                        while (next < segments.Length && segments[next].Start < position)
                        {
                            next++;
                        }

                        if (next < segments.Length && segments[next].Start == position)
                        {
                            Flush(position);
                        }
                    }

                    if (c == '\v')
                    {
                        Flush(position);
                        p.Add(new XElement(a + "br", RunProperties(a + "rPr", format, context, null)));
                        pendingStart = position + 1;
                    }
                    else if (fields.TryGetValue(position, out string? field) && field.StartsWith('='))
                    {
                        // Literal text for the meta character.
                        if (pending.Length == 0)
                        {
                            pendingStart = position;
                        }

                        pending.Append(field, 1, field.Length - 1);
                    }
                    else if (field is not null)
                    {
                        Flush(position);
                        p.Add(new XElement(a + "fld", new XAttribute("id", "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}"), new XAttribute("type", field),
                            RunProperties(a + "rPr", format, context, null), new XElement(a + "t", field == "slidenum" ? "‹#›" : DateTime.Today.ToString("d", CultureInfo.CurrentCulture))));
                        pendingStart = position + 1;
                    }
                    else
                    {
                        if (pending.Length == 0)
                        {
                            pendingStart = position;
                        }

                        pending.Append(c < ' ' && c != '\t' ? ' ' : c);
                    }
                }

                Flush(start + text.Length);
            }

            p.Add(RunProperties(a + "endParaRPr", paragraph.End, context, null));
            yield return p;
        }
    }

    /// <summary>
    /// The text cut where links start and end: each piece's first position and its link, the first of the list that covers it,
    /// in order.
    /// </summary>
    private static (int Start, XElement? Link)[] Segments(IReadOnlyList<(int Start, int End, XElement Link)> links)
    {
        if (links.Count == 0)
        {
            return [];
        }

        int[] borders = [.. links.SelectMany(l => (int[])[l.Start, l.End]).Distinct().Order()];
        int[] byStart = [.. Enumerable.Range(0, links.Count).OrderBy(i => links[i].Start)];
        PriorityQueue<int, int> open = new();
        (int, XElement?)[] segments = new (int, XElement?)[borders.Length];
        int started = 0;
        for (int i = 0; i < borders.Length; i++)
        {
            int at = borders[i];
            for (; started < byStart.Length && links[byStart[started]].Start <= at; started++)
            {
                open.Enqueue(byStart[started], byStart[started]);
            }

            while (open.TryPeek(out int first, out _) && links[first].End <= at)
            {
                open.Dequeue();
            }

            segments[i] = (at, open.TryPeek(out int link, out _) ? links[link].Link : null);
        }

        return segments;
    }

    /// <summary>The link of the piece a position is in, or null.</summary>
    private static XElement? LinkAt((int Start, XElement? Link)[] segments, int position)
    {
        int low = 0, high = segments.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (segments[middle].Start <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low > 0 ? segments[low - 1].Link : null;
    }

    private static void Spacing(XElement pPr, XName name, int? value)
    {
        if (value is not { } v)
        {
            return;
        }

        XNamespace a = PptxNames.A;
        pPr.Add(new XElement(name, v >= 0
            ? new XElement(a + "spcPct", new XAttribute("val", Math.Min(v, 13200) * 1000))
            : new XElement(a + "spcPts", new XAttribute("val", Math.Min(-v * 100 / 8, 158400)))));
    }

    internal static List<(int Position, int Kind)> Tabs(ReadOnlySpan<byte> data, ref int at)
    {
        int count = U16(data, ref at);
        List<(int, int)> tabs = [];
        for (int i = 0; i < count && at + 4 <= data.Length; i++)
        {
            int position = S16(data, ref at);
            int kind = U16(data, ref at);
            tabs.Add((position, kind));
        }

        return tabs;
    }

    public static int U16(ReadOnlySpan<byte> data, ref int at)
    {
        int value = at + 2 <= data.Length ? data[at] | (data[at + 1] << 8) : 0;
        at += 2;
        return value;
    }

    public static int S16(ReadOnlySpan<byte> data, ref int at) => (short)U16(data, ref at);

    public static uint U32(ReadOnlySpan<byte> data, ref int at)
    {
        uint value = at + 4 <= data.Length ? (uint)(data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24)) : 0;
        at += 4;
        return value;
    }
}

/// <summary>What text formatting refers to: the deck's fonts and the colour scheme of the slide being read.</summary>
internal sealed class PptStyleContext(IReadOnlyList<string> fonts, IReadOnlyList<uint> scheme)
{
    public IReadOnlyList<uint> Scheme { get; } = scheme;

    public string? FontName(int index) => index >= 0 && index < fonts.Count && fonts[index].Length > 0 ? fonts[index] : null;

    /// <summary>A text colour as a DrawingML colour: a scheme index's RGB, or the RGB itself.</summary>
    public XElement? Color(PptColor color)
    {
        uint rgb;
        if (color.Index < 8 && color.Index < Scheme.Count)
        {
            rgb = Scheme[color.Index];
        }
        else if (color.Index == 0xFE)
        {
            rgb = (uint)(color.Red | (color.Green << 8) | (color.Blue << 16));
        }
        else
        {
            return null;
        }

        return Srgb(rgb);
    }

    /// <summary>A COLORREF (red low) as an <c>a:srgbClr</c>.</summary>
    public static XElement Srgb(uint rgb) =>
        new(PptxNames.A + "srgbClr", new XAttribute("val", ((rgb & 0xFF) << 16 | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF)).ToString("X6", CultureInfo.InvariantCulture)));
}
