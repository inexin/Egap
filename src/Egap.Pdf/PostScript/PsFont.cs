using Egami.Fonts;

using Egap.Pdf.Content;
using Egap.Pdf.Fonts;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// The outlines behind a PostScript font whose glyphs are not procedures: a Type 1 font converted to CFF, a Type 42 or
/// CIDFontType 2 font's TrueType tables, a CFF font from <c>StartData</c>, or the substitute for a font the job does not
/// have. Glyphs are found by name or CID and drawn as glyph ids of <see cref="Face"/>, embedded through
/// <see cref="EmbeddedFont"/>.
/// </summary>
internal sealed class PsOutlineFace
{
    private readonly Dictionary<string, ushort> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ushort> byCid = [];

    public PsOutlineFace(Typeface? face, double scale)
    {
        Face = face;
        Scale = scale;
    }

    /// <summary>The outlines, or null when the font's program could not be read (glyphs then move the pen and draw nothing).</summary>
    public Typeface? Face { get; }

    /// <summary>Face units in one unit of the PostScript font's glyph space: 1 for Type 1 and CFF, the em for TrueType.</summary>
    public double Scale { get; }

    /// <summary>For a converted Type 1 font: each glyph's side bearing and advance from its charstring, in glyph units.</summary>
    public Dictionary<string, (double SideBearing, double Width)>? CharStringMetrics { get; init; }

    /// <summary>For a substitute of a standard 14 font: the font's own widths, in thousandths of the em.</summary>
    public Standard14Font? StandardMetrics { get; init; }

    /// <summary>The size or version of the source the face was made from, to tell when a program added glyphs after it was made.</summary>
    public int SourceCount { get; init; }

    /// <summary>For a font converted from charstrings: each glyph's name and converted charstring, by glyph id.</summary>
    public (IReadOnlyList<string> Names, IReadOnlyList<byte[]> CharStrings)? Converted { get; init; }

    /// <summary>The font's GlyphDirectory, and its <see cref="PsComposite.Version"/> when the face was made.</summary>
    public (object? Directory, int Version) Directory { get; init; }

    /// <summary>For a TrueType font: its tables, for the vertical metrics and the embedded font that faces of the same tables share.</summary>
    public PsTrueType? Tables { get; init; }

    /// <summary>Whether this face stands in for a font the job does not have.</summary>
    public bool IsSubstitute { get; init; }

    /// <summary>Whether glyph names are read with ZapfDingbats' names (a4, a5, …).</summary>
    public bool Dingbats { get; init; }

    /// <summary>Whether only the names given with <see cref="AddName"/> have glyphs: a Type 42 font's CharStrings say which glyph a name is (5012, 4.4).</summary>
    public bool NamesOnly { get; init; }

    /// <summary>For CIDFontType 2: CID to glyph id, when the font maps them other than one to one.</summary>
    public Func<int, int>? CidToGlyph { get; init; }

    /// <summary>For a font whose copy has other names for the same outlines: the face both share their embedded font through.</summary>
    public PsOutlineFace? Original { get; init; }

    private EmbeddedFont? embedded;
    private bool cannotEmbed;

    /// <summary>The embedded font in the job's document, made the first time a glyph is shown.</summary>
    public EmbeddedFont? Embedded
    {
        get => Original is { } original ? original.Embedded : embedded;
        set
        {
            if (Original is { } original)
            {
                original.Embedded = value;
            }
            else
            {
                embedded = value;
            }
        }
    }

    /// <summary>Whether <see cref="Embedded"/> could not be made, so glyphs are drawn as paths instead.</summary>
    public bool CannotEmbed
    {
        get => Original?.CannotEmbed ?? cannotEmbed;
        set
        {
            if (Original is { } original)
            {
                original.CannotEmbed = value;
            }
            else
            {
                cannotEmbed = value;
            }
        }
    }

    /// <summary>Names looked up that have no glyph.</summary>
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);

    /// <summary>
    /// Keeps the embedded font of the face this one replaces, when the program only added glyphs: a font filled while its
    /// text is shown stays one font in the PDF, not one for every glyph added.
    /// </summary>
    public void Continue(PsOutlineFace older)
    {
        if (older.Embedded is not { } embedded || Face is null || Converted is not { } now || older.Converted is not { } then || now.Names.Count < then.Names.Count)
        {
            return;
        }

        for (int g = 0; g < then.Names.Count; g++)
        {
            if (now.Names[g] != then.Names[g] || !now.CharStrings[g].AsSpan().SequenceEqual(then.CharStrings[g]))
            {
                return;
            }
        }

        embedded.Continue(Face);
        Embedded = embedded;
    }

    /// <summary>Adds a name the face's own tables do not have, such as the glyph names of a converted Type 1 font.</summary>
    public void AddName(string name, ushort glyph)
    {
        byName[name] = glyph;
        missing.Remove(name);
    }

    /// <summary>The glyph id for a glyph name: the names given, the face's own, then the character the name stands for.</summary>
    public bool TryGlyph(string name, out ushort glyph)
    {
        if (byName.TryGetValue(name, out glyph))
        {
            return true;
        }

        glyph = 0;
        if (Face is null || NamesOnly || missing.Contains(name))
        {
            return false;
        }

        bool found = Face.TryGetGlyphByName(name, out glyph);
        if (!found && Face.HasCharacterMap && GlyphList.ToUnicode(name, Dingbats) is { Length: > 0 } text)
        {
            int c = char.ConvertToUtf32(text, 0);
            found = Face.TryGetGlyph(c, out glyph) && glyph != 0;
        }

        if (!found)
        {
            glyph = 0;
            if (missing.Count < 65536)
            {
                missing.Add(name);
            }
        }
        else if (byName.Count < 65536)
        {
            byName[name] = glyph;
        }

        return found;
    }

    /// <summary>The glyph id for a CID.</summary>
    public bool TryGlyph(int cid, out ushort glyph)
    {
        if (byCid.TryGetValue(cid, out glyph))
        {
            return glyph != 0 || cid == 0;
        }

        glyph = 0;
        bool found = false;
        if (CidToGlyph is { } map)
        {
            int g = map(cid);
            found = g >= 0 && Face is not null && g < Face.GlyphCount;
            glyph = found ? (ushort)g : (ushort)0;
        }
        else if (Face is not null)
        {
            found = Face.TryGetGlyphByCid(cid, out glyph);
            if (!found && byName.TryGetValue("cid" + cid.ToString(System.Globalization.CultureInfo.InvariantCulture), out glyph))
            {
                found = true;
            }
        }

        // As a later lookup says: glyph 0 is .notdef, which only CID 0 has.
        found &= glyph != 0 || cid == 0;
        if (byCid.Count < 65536)
        {
            byCid[cid] = glyph;
        }

        return found;
    }

    private readonly Dictionary<ushort, bool> reads = [];

    /// <summary>Whether a glyph's outline can be read: a damaged one would stop the font's subset from being written.</summary>
    public bool Reads(ushort glyph)
    {
        if (!reads.TryGetValue(glyph, out bool ok))
        {
            try
            {
                _ = Face!.GetGlyphExtents(glyph);
                ok = true;
            }
            catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException)
            {
                ok = false;
            }

            reads[glyph] = ok;
        }

        return ok;
    }

    /// <summary>A glyph's advance in glyph units: the charstring's, the standard metrics', else the face's.</summary>
    public double Advance(ushort glyph, string? name)
    {
        if (name is not null && CharStringMetrics is { } metrics && metrics.TryGetValue(name, out (double SideBearing, double Width) m))
        {
            return m.Width;
        }

        // The fonts a substitute stands in for have an empty .notdef as wide as their space.
        string? standard = IsSubstitute && name == ".notdef" ? "space" : name;
        if (standard is not null && StandardMetrics?.Width(standard) is int w)
        {
            return w;
        }

        if (IsSubstitute && name == ".notdef" && TryGlyph("space", out ushort space))
        {
            glyph = space;
        }

        return Face is null ? 0 : Face.GetAdvance(glyph) / Scale;
    }
}

/// <summary>
/// A PostScript Type 3 font (or CIDFontType 1) as PDF Type 3 fonts: each glyph its procedure's capture, made once,
/// or for a glyph that may not be cached once for each content its procedure gave (another colour, say).
/// <paramref name="em"/> is the font's em in glyph units, or 0 when the font does not say; the PDF fonts' FontMatrix is
/// 1/em, so a text unit is an em and text extraction judges word gaps and lines by the real type size.
/// </summary>
internal sealed class PsType3Face(PdfDocument document, double em)
{
    /// <summary>
    /// Gets the em in glyph units: text shown with these fonts uses a text matrix this many times the glyph matrix. A font
    /// that does not say (FontBBox all zeros, as dvips writes) takes it from its first glyph's box and width.
    /// </summary>
    public double Em { get; private set; } = em;

    private readonly List<PdfType3Font> fonts = [];
    private readonly Dictionary<long, (int Font, byte Code, (double W1x, double W1y, double Vx, double Vy)? Vertical)> slots = [];

    /// <summary>The glyphs built for every show, by their content too, so equal ones share a code.</summary>
    private readonly Dictionary<(long Selector, string Content), (int Font, byte Code)> uncached = [];

    /// <summary>For each code, the first PDF font that does not use it yet; codes are never given back.</summary>
    private readonly int[] firstFree = new int[256];

    /// <summary>The first PDF font with any code left.</summary>
    private int firstWithRoom;

    /// <summary>How many PDF fonts the glyphs take.</summary>
    public int FontCount => fonts.Count;

    /// <summary>A cached glyph captured before: the PDF font and code that show it, and its advance in glyph space.</summary>
    public bool TryGet(long selector, out PdfReference font, out byte code, out double wx, out double wy, out (double W1x, double W1y, double Vx, double Vy)? vertical)
    {
        if (slots.TryGetValue(selector, out (int Font, byte Code, (double W1x, double W1y, double Vx, double Vy)? Vertical) slot))
        {
            vertical = slot.Vertical;
            PdfType3Font f = fonts[slot.Font];
            font = f.Reference;
            code = slot.Code;
            (wx, wy) = f.Advances[slot.Code];
            return true;
        }

        font = null!;
        code = 0;
        wx = wy = 0;
        vertical = null;
        return false;
    }

    /// <summary>
    /// Adds a captured glyph, <paramref name="cached"/> when later shows may use it without running its procedure; one with
    /// the same content as before gives that one's code. <paramref name="preferredCode"/> is the code a simple font shows it by, kept so text extraction
    /// reads codes as the program wrote them; CIDs (-1) take the next free code, in a new PDF font when one is full.
    /// </summary>
    public (PdfReference Font, byte Code) Add(long selector, bool cached, int preferredCode, string? glyphName, string? text, byte[] content, PdfDictionary resources, double wx, double wy, double[]? box, out bool added, (double W1x, double W1y, double Vx, double Vy)? vertical = null)
    {
        // Resource names are the document's, so equal content uses equal resources.
        (long, string) contentKey = (selector, cached ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)));
        added = false;
        if (!cached && uncached.TryGetValue(contentKey, out (int Font, byte Code) same))
        {
            return (fonts[same.Font].Reference, same.Code);
        }

        added = true;
        if (!(Em > 0))
        {
            // A cap height is about 0.7 em and a wide letter's advance about 0.6 em; a guess within a factor of two keeps
            // word gaps and kerns in proportion.
            double height = box is { Length: 4 } ? Math.Abs(box[3] - box[1]) : 0;
            double guess = Math.Max(height / 0.7, Math.Abs(wx) / 0.6);
            Em = double.IsFinite(guess) && guess is >= 1e-3 and <= 1e6 ? guess : 1;
        }

        int index = -1;
        int code = -1;
        if (preferredCode is >= 0 and < 256)
        {
            ref int next = ref firstFree[preferredCode];
            while (next < fonts.Count && fonts[next].Used[preferredCode])
            {
                next++;
            }

            index = next < fonts.Count ? next : -1;

            code = preferredCode;
        }
        else
        {
            for (; firstWithRoom < fonts.Count && index < 0; firstWithRoom += index < 0 ? 1 : 0)
            {
                int free = Array.IndexOf(fonts[firstWithRoom].Used, false);
                if (free >= 0)
                {
                    index = firstWithRoom;
                    code = free;
                }
            }

            if (index < 0)
            {
                code = 0;
            }
        }

        if (index < 0)
        {
            fonts.Add(new PdfType3Font(document, Em));
            index = fonts.Count - 1;
        }

        PdfType3Font font = fonts[index];
        font.Add((byte)code, glyphName, text, content, resources, wx, wy, box);
        if (cached)
        {
            slots[selector] = (index, (byte)code, vertical);
        }
        else
        {
            uncached[contentKey] = (index, (byte)code);
        }

        return (font.Reference, (byte)code);
    }

    /// <summary>One PDF Type 3 font: glyph space is the PostScript font's own glyph space, scaled by 1/em into text space.</summary>
    private sealed class PdfType3Font
    {
        private readonly PdfDocument document;
        private readonly PdfDictionary dictionary;
        private readonly PdfDictionary charProcs = [];
        private readonly PdfDictionary resources = [];
        private readonly string?[] names = new string?[256];
        private readonly string?[] texts = new string?[256];
        private double[] bounds = [0, 0, 0, 0];
        private bool anyBox;

        public PdfType3Font(PdfDocument document, double em)
        {
            this.document = document;
            dictionary = new PdfDictionary
            {
                ["Type"] = PdfName.Get("Font"),
                ["Subtype"] = PdfName.Get("Type3"),
                ["FontMatrix"] = new PdfArray { 1 / em, 0, 0, 1 / em, 0, 0 },
                ["CharProcs"] = charProcs,
                ["Resources"] = resources,
            };
            Reference = document.Objects.Add(dictionary);
        }

        public PdfReference Reference { get; }

        public bool[] Used { get; } = new bool[256];

        public (double X, double Y)[] Advances { get; } = new (double, double)[256];

        public void Add(byte code, string? glyphName, string? text, byte[] content, PdfDictionary glyphResources, double wx, double wy, double[]? box)
        {
            Used[code] = true;
            Advances[code] = (wx, wy);
            string name = glyphName is { Length: > 0 and < 100 } && Array.IndexOf(names, glyphName) < 0 && !glyphName.Contains(' ', StringComparison.Ordinal)
                ? glyphName
                : "g" + code.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (name != glyphName)
            {
                // The program's own glyphs may be named this way too.
                string made = name;
                for (int n = 2; Array.IndexOf(names, name) >= 0; n++)
                {
                    name = made + "." + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            names[code] = name;
            texts[code] = text;
            PdfStream proc = new();
            proc.SetDecodedBytes(content, compress: content.Length > 64);
            charProcs[name] = document.Objects.Add(proc);
            foreach (KeyValuePair<PdfName, PdfObject> kind in glyphResources)
            {
                if (kind.Value is PdfDictionary entries)
                {
                    if (resources[kind.Key] is not PdfDictionary merged)
                    {
                        merged = [];
                        resources[kind.Key] = merged;
                    }

                    foreach (KeyValuePair<PdfName, PdfObject> entry in entries)
                    {
                        // The glyph's own resources stay where they are; the font gets copies of direct objects.
                        merged[entry.Key] = entry.Value switch
                        {
                            PdfDictionary d => d.Clone(),
                            PdfArray a => a.Clone(),
                            _ => entry.Value,
                        };
                    }
                }
            }

            if (box is { Length: 4 } && box.All(double.IsFinite))
            {
                bounds = anyBox
                    ? [Math.Min(bounds[0], box[0]), Math.Min(bounds[1], box[1]), Math.Max(bounds[2], box[2]), Math.Max(bounds[3], box[3])]
                    : [.. box];
                anyBox = true;
            }

            Update();
        }

        private void Update()
        {
            int first = Array.IndexOf(Used, true), last = Array.LastIndexOf(Used, true);
            PdfArray widths = [];
            PdfArray differences = [];
            int previous = -2;
            for (int c = first; c <= last; c++)
            {
                widths.Add(Used[c] ? Advances[c].X : 0);
                if (Used[c])
                {
                    if (c != previous + 1)
                    {
                        differences.Add(c);
                    }

                    differences.Add(PdfName.Get(names[c]!));
                    previous = c;
                }
            }

            dictionary["FirstChar"] = first;
            dictionary["LastChar"] = last;
            dictionary["Widths"] = widths;
            dictionary["FontBBox"] = new PdfArray { bounds[0], bounds[1], bounds[2], bounds[3] };
            dictionary["Encoding"] = new PdfDictionary { ["Type"] = PdfName.Get("Encoding"), ["Differences"] = differences };
            System.Text.StringBuilder map = new();
            int count = 0;
            for (int c = 0; c < 256; c++)
            {
                if (Used[c] && texts[c] is { Length: > 0 })
                {
                    count++;
                }
            }

            if (count == 0)
            {
                dictionary.Remove(PdfName.Get("ToUnicode"));
                return;
            }

            map.Append("/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n/CMapName /Egap-PS-Type3 def /CMapType 2 def\n");
            map.Append("1 begincodespacerange <00> <FF> endcodespacerange\n");
            // bfchar blocks of at most 100 entries (5014 and the CMap spec).
            int inBlock = 0;
            for (int c = 0; c < 256; c++)
            {
                if (!Used[c] || texts[c] is not { Length: > 0 } text)
                {
                    continue;
                }

                if (inBlock == 0)
                {
                    map.Append(Math.Min(100, count).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
                }

                map.Append('<').Append(c.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)).Append("> <");
                foreach (char ch in text)
                {
                    map.Append(((int)ch).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                }

                map.Append(">\n");
                count--;
                if (++inBlock == 100 || count == 0)
                {
                    map.Append("endbfchar\n");
                    inBlock = 0;
                }
            }

            map.Append("endcmap CMapName currentdict /CMap defineresource pop end end\n");
            PdfStream toUnicode = new();
            toUnicode.SetDecodedBytes(System.Text.Encoding.ASCII.GetBytes(map.ToString()), compress: true);
            if (dictionary["ToUnicode"] is PdfReference existing)
            {
                document.Objects.Set(existing, toUnicode);
            }
            else
            {
                dictionary["ToUnicode"] = document.Objects.Add(toUnicode);
            }
        }
    }
}
