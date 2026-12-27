using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

using Egami.Fonts;

using Egap.Pdf.Fonts;

// Egami.Fonts has its own Type1Font since 1.7.0; this file means Egap's.
using Type1Font = Egap.Pdf.Fonts.Type1Font;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Fonts (PLRM 5.1-5.4, 5.6, 5.8-5.11 and 8.2): font dictionaries defined by the program or made for a name the job lacks,
/// the font directories and the Font resource, and the outlines behind each font type. A Type 1 font's charstrings, as its
/// program left them in its dictionaries after <c>eexec</c>, are converted to CFF without hints; Type 42 and CIDFontType 2
/// fonts are their TrueType tables; CFF fonts come from <c>StartData</c>. A font the job does not have is first offered to
/// <see cref="FontResolver"/>, then the base 35 get their bundled substitute and other names one chosen by the words in the
/// name, with a <see cref="PdfWarningCode.PostScriptFontSubstituted"/> warning.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The fonts every PostScript 3 printer has (PLRM appendix E's base 35 and their family).</summary>
    private static readonly HashSet<string> Base35 = new(StringComparer.Ordinal)
    {
        "AvantGarde-Book", "AvantGarde-BookOblique", "AvantGarde-Demi", "AvantGarde-DemiOblique",
        "Bookman-Demi", "Bookman-DemiItalic", "Bookman-Light", "Bookman-LightItalic",
        "Courier", "Courier-Bold", "Courier-BoldOblique", "Courier-Oblique",
        "Helvetica", "Helvetica-Bold", "Helvetica-BoldOblique", "Helvetica-Oblique",
        "Helvetica-Narrow", "Helvetica-Narrow-Bold", "Helvetica-Narrow-BoldOblique", "Helvetica-Narrow-Oblique",
        "NewCenturySchlbk-Bold", "NewCenturySchlbk-BoldItalic", "NewCenturySchlbk-Italic", "NewCenturySchlbk-Roman",
        "Palatino-Bold", "Palatino-BoldItalic", "Palatino-Italic", "Palatino-Roman",
        "Symbol", "Times-Bold", "Times-BoldItalic", "Times-Italic", "Times-Roman", "ZapfChancery-MediumItalic", "ZapfDingbats",
    };

    /// <summary>The glyph names of ISOLatin1Encoding above 0x7F (PLRM appendix E.6), from 0x90.</summary>
    private static readonly string[] IsoLatin1Upper =
    [
        "dotlessi", "grave", "acute", "circumflex", "tilde", "macron", "breve", "dotaccent", "dieresis", ".notdef", "ring", "cedilla", ".notdef", "hungarumlaut", "ogonek", "caron",
        "space", "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section", "dieresis", "copyright", "ordfeminine", "guillemotleft", "logicalnot", "hyphen", "registered", "macron",
        "degree", "plusminus", "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered", "cedilla", "onesuperior", "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown",
        "Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla", "Egrave", "Eacute", "Ecircumflex", "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis",
        "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "multiply", "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn", "germandbls",
        "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla", "egrave", "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis",
        "eth", "ntilde", "ograve", "oacute", "ocircumflex", "otilde", "odieresis", "divide", "oslash", "ugrave", "uacute", "ucircumflex", "udieresis", "yacute", "thorn", "ydieresis",
    ];

    /// <summary>The most charstring operators one font's conversion may run, whatever budget is left.</summary>
    private const long MaxCharStringOperations = 50_000_000;

    /// <summary>The charstring operators a font's conversion may run: eight for each step the job has left.</summary>
    private long CharStringBudget => Math.Clamp(limits.MaxSteps - steps, 0, MaxCharStringOperations / 8) * 8;

    /// <summary>The fonts <c>findfont</c> made for names the job lacks, by name, so a name finds the same font each time.</summary>
    private readonly Dictionary<PsObject, PsObject> standInFonts = new(PsKeyComparer.Instance);

    /// <summary>
    /// Every substitute made, also those the program has defined its own font over: jobs that re-encode a font under its own
    /// name on every page find the substitute again after the page's <c>restore</c>.
    /// </summary>
    private readonly Dictionary<PsObject, PsObject> substitutes = new(PsKeyComparer.Instance);

    /// <summary>The outlines behind fonts, keyed by what their copies share: CharStrings, sfnts or FDArray.</summary>
    private static PsOutlineFace Keep(ConditionalWeakTable<object, PsOutlineFace> faces, object key, PsOutlineFace face)
    {
        faces.AddOrUpdate(key, face);
        return face;
    }

    // Weakly: what restore drops takes its face with it.
    private readonly ConditionalWeakTable<object, PsOutlineFace> outlineFaces = [];

    /// <summary>For the CharStrings dictionary last looked at: its version, and whether its values say themselves which glyph each is.</summary>
    private (PsDictionary? CharStrings, GlyphValues? Values) lastGlyphValues;

    /// <summary>What <see cref="HasOwnGlyphValues"/> found, by CharStrings dictionary.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PsDictionary, GlyphValues> glyphValues = [];

    private sealed class GlyphValues
    {
        public int Version { get; set; } = -1;

        public bool Own { get; set; }
    }

    /// <summary>The TrueType fonts read from sfnts arrays.</summary>
    private readonly Dictionary<object, (Typeface? Face, PsTrueType Tables, (object? Directory, int Version) Version)> trueTypeFonts = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Faces made from data fonts may share, by that data and what else picks their glyphs: an sfnts array with a CharStrings
    /// dictionary or a CIDMap (or offset) and its GDBytes, or an FDArray with the glyph data and its map's offset.
    /// </summary>
    private readonly Dictionary<(object Data, object? Glyphs, int Offset, int GdBytes), PsOutlineFace> sharedFaces = [];

    /// <summary>Type 3 fonts as PDF fonts, by FID.</summary>
    private readonly Dictionary<int, PsType3Face> type3Faces = [];

    /// <summary>The CMaps behind CMap dictionaries, by dictionary.</summary>
    private readonly ConditionalWeakTable<object, CMap> cmaps = [];

    private PsObject standardEncoding, isoLatin1Encoding, symbolEncoding, dingbatsEncoding;
    private PsObject localFontDirectory, globalFontDirectory;
    private PsObject lastDefinedFont;
    private int nextFontId;

    /// <summary>How many fonts scalefont and makefont keep for reuse before starting over.</summary>
    private const int MaxDerivedFonts = 4096;

    /// <summary>The fonts scalefont and makefont made, by source font and matrix.</summary>
    private readonly Dictionary<(PsDictionary, double, double, double, double, double, double, bool), PsObject> derivedFonts = new();
    private int resolverDepth;

    /// <summary>Finds a font the job uses and does not define: its program (Type 1, TrueType or OpenType), or null.</summary>
    public Func<string, byte[]?>? FontResolver { get; init; }

    private void InstallFontOperators()
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        standardEncoding = EncodingArray(FontEncodings.Standard);
        string?[] latin1 = new string?[256];
        for (int c = 32; c < 127; c++)
        {
            latin1[c] = FontEncodings.Standard[c];
        }

        latin1[39] = "quoteright";
        latin1[45] = "minus";
        latin1[96] = "quoteleft";
        for (int c = 0x90; c < 256; c++)
        {
            latin1[c] = IsoLatin1Upper[c - 0x90];
        }

        isoLatin1Encoding = EncodingArray(latin1);
        symbolEncoding = EncodingArray(FontEncodings.Symbol);
        dingbatsEncoding = EncodingArray(FontEncodings.ZapfDingbats);
        globalFontDirectory = NewDictionary(64);
        GlobalAllocation = false;
        localFontDirectory = NewDictionary(64);
        globalFontDirectory.AsDictionary.Access = PsAccess.ReadOnly;
        localFontDirectory.AsDictionary.Access = PsAccess.ReadOnly;
        GlobalAllocation = global;
        DefineValue("StandardEncoding", standardEncoding);
        DefineValue("ISOLatin1Encoding", isoLatin1Encoding);
        DefineValue("FontDirectory", localFontDirectory);
        DefineValue("GlobalFontDirectory", globalFontDirectory);
        DefineValue("SharedFontDirectory", globalFontDirectory);

        Define("findfont", static ip => ip.FindFont());
        Define("definefont", static ip => ip.DefineFont());
        Define("undefinefont", static ip =>
        {
            if (ip.operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            ip.Push(ip.NameObject("Font"));
            PsError error = ip.UndefineResource();
            if (error != PsError.None)
            {
                ip.Pop(1);
            }

            return error;
        });
        Define("scalefont", static ip => ip.TransformFont(scale: true));
        Define("makefont", static ip => ip.TransformFont(scale: false));
        Define("setfont", static ip => ip.SetFont());
        Define("currentfont", static ip => ip.PushChecked(ip.CurrentFontObject()));
        Define("rootfont", static ip => ip.PushChecked(ip.rootFont.Type == PsType.Dictionary ? ip.rootFont : ip.CurrentFontObject()));
        Define("selectfont", static ip => ip.SelectFont());
        Define("composefont", static ip => ip.ComposeFont());
        Define("findencoding", static ip =>
        {
            if (ip.operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            ip.Push(ip.NameObject("Encoding"));
            PsError error = ip.FindResource();
            if (error != PsError.None)
            {
                ip.Pop(1);
            }

            return error;
        });
        InstallTextOperators();
        InstallFontProcSets();
    }

    private PsObject EncodingArray(string?[] names)
    {
        PsObject[] items = new PsObject[256];
        for (int c = 0; c < 256; c++)
        {
            items[c] = NameObject(c < names.Length && names[c] is { } n ? n : ".notdef");
        }

        return MakeArray(items).WithAccess(PsAccess.ReadOnly);
    }

    // ----- findfont and the fonts the job lacks -----

    /// <summary>
    /// <c>findfont</c>: a font the program defined, else one <see cref="FontResolver"/> gives, else a substitute (made once
    /// per name).
    /// </summary>
    private PsError FindFont()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject key = Peek();
        PsError keyError = CheckKey(key);
        if (keyError != PsError.None)
        {
            return keyError;
        }

        if (DefinedInstance("Font", key, out PsObject font) || standInFonts.TryGetValue(Key(key), out font)
            || localFontDirectory.AsDictionary.Entries.TryGetValue(Key(key), out font) || globalFontDirectory.AsDictionary.Entries.TryGetValue(Key(key), out font))
        {
            Peek() = font;
            return PsError.None;
        }

        string name = key.Type switch
        {
            PsType.Name => key.AsName.ToString(),
            PsType.String => Encoding.Latin1.GetString(key.StringSpan),
            _ => Describe(key),
        };
        if (ResolveFont(name) is not { } made && !substitutes.TryGetValue(Key(key), out made))
        {
            substitutes[Key(key)] = made = Substitute(name, key);
        }

        standInFonts[Key(key)] = made;
        Peek() = made;
        return PsError.None;
    }

    /// <summary>The font <see cref="FontResolver"/> gives for a name, run or read as its format says; null when it gives none.</summary>
    private PsObject? ResolveFont(string name)
    {
        if (FontResolver is null || resolverDepth > 0)
        {
            return null;
        }

        byte[]? data;
        try
        {
            data = FontResolver(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Warn(PdfWarningCode.PostScriptFontSubstituted, "resolver:" + name, $"The font resolver failed for {name}: {e.Message}");
            return null;
        }

        if (data is not { Length: > 4 })
        {
            return null;
        }

        Charge(data.Length / 16);
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (tag is 0x00010000 or 0x74727565 or 0x4F54544F or 0x74746366)
        {
            try
            {
                Typeface face = Typeface.FromMemory(data);
                return FontFromTypeface(name, face);
            }
            catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException)
            {
                Warn(PdfWarningCode.PostScriptFontSubstituted, "resolver:" + name, $"The font the resolver gave for {name} could not be read: {e.Message}");
                return null;
            }
        }

        // A Type 1 program (PFA, or PFB with its segment headers taken off): run as the job would run it.
        byte[] program = data[0] == 0x80 ? Type1Font.StripPfb(data) : data;
        int operands = operandCount;
        lastDefinedFont = PsObject.Null;
        resolverDepth++;
        bool global = GlobalAllocation;
        try
        {
            GlobalAllocation = true;
            PsFile file = new(program, isProgram: false);
            PsError error = Call(PsObject.File(file, executable: true, access: PsAccess.ReadOnly));
            if (error != PsError.None)
            {
                Warn(PdfWarningCode.PostScriptFontSubstituted, "resolver:" + name, $"The font program the resolver gave for {name} stopped with {ErrorName(error)}.");
            }
        }
        finally
        {
            GlobalAllocation = global;
            resolverDepth--;
            if (operandCount > operands)
            {
                Pop(operandCount - operands);
            }
        }

        if (DefinedInstance("Font", NameObject(name), out PsObject font))
        {
            return font;
        }

        return lastDefinedFont.Type == PsType.Dictionary ? lastDefinedFont : null;
    }

    /// <summary>
    /// A font for a name the job lacks: the bundled substitute its name suggests, as a Type 1 font dictionary with the
    /// entries programs look at. The standard 14 fonts and Helvetica-Narrow keep Adobe's widths; other fonts have the
    /// substitute's own, since Egap has no metrics for them.
    /// </summary>
    private PsObject Substitute(string name, in PsObject key)
    {
        if (!Base35.Contains(name))
        {
            Warn(PdfWarningCode.PostScriptFontSubstituted, "font:" + name, $"The font {name} is not in the job; a substitute was used.");
        }

        SubstituteFont? substitute = SubstituteFonts.ForName(name);
        // Helvetica-Narrow is Helvetica at 82 % of its width, which its FontMatrix says here.
        bool narrow = name.StartsWith("Helvetica-Narrow", StringComparison.Ordinal);
        string wide = name.Replace("-Narrow-", "-", StringComparison.Ordinal).Replace("-Narrow", "", StringComparison.Ordinal);
        Standard14Font? metrics = Standard14Font.Get(narrow ? wide : name);
        bool symbol = name.StartsWith("Symbol", StringComparison.Ordinal);
        bool dingbats = name.Contains("Dingbats", StringComparison.Ordinal);
        Typeface? face = substitute?.Program.Typeface;
        PsOutlineFace outline = new(face, face is null ? 1 : face.UnitsPerEm / 1000.0)
        {
            StandardMetrics = metrics,
            IsSubstitute = true,
            Dingbats = dingbats,
        };

        bool global = GlobalAllocation;
        GlobalAllocation = true;
        try
        {
            PsObject encoding = symbol ? symbolEncoding : dingbats ? dingbatsEncoding : standardEncoding;
            PsObject charStrings = NewDictionary(320);
            PsDictionary cs = charStrings.AsDictionary;
            void Add(string glyphName)
            {
                if (cs.Entries.TryAdd(NameObject(glyphName), PsObject.String(new PsStandInGlyph(outline, glyphName, cs, global: true, SaveLevel), 0, 0, access: PsAccess.ReadOnly)))
                {
                    Allocate(128);
                }
            }

            // Every glyph the font it stands in for has, not only the encoded ones: a program looks here for eacute or Euro
            // before it re-encodes the font or adds the glyph itself.
            Add(".notdef");
            foreach (PsObject glyph in encoding.ArraySpan)
            {
                Add(glyph.AsName.ToString());
            }

            IEnumerable<string?> others = symbol || dingbats ? [] : metrics?.GlyphNames ?? FontEncodings.ForName("WinAnsiEncoding")!.Concat(FontEncodings.ForName("MacRomanEncoding")!).Concat(isoLatin1Encoding.ArraySpan.ToArray().Select(n => n.AsName.ToString()));
            foreach (string? glyphName in others)
            {
                if (glyphName is not null && outline.TryGlyph(glyphName, out _))
                {
                    Add(glyphName);
                }
            }

            Charge(cs.Count);
            cs.Access = PsAccess.ReadOnly;
            outlineFaces.AddOrUpdate(cs, outline);
            PsObject made = NewDictionary(12);
            PsDictionary d = made.AsDictionary;
            d.Entries[NameObject("FontName")] = key.Type == PsType.String ? NameObject(key.StringSpan) : key;
            d.Entries[NameObject("FontType")] = PsObject.Integer(1);
            d.Entries[NameObject("PaintType")] = PsObject.Integer(0);
            d.Entries[NameObject("FontMatrix")] = MakeNumbers(narrow ? 0.00082 : 0.001, 0, 0, 0.001, 0, 0).WithAccess(PsAccess.ReadOnly);
            PdfRectangle? box = metrics?.BoundingBox;
            d.Entries[NameObject("FontBBox")] = box is { } b
                ? MakeNumbers(b.Left, b.Bottom, b.Right, b.Top).WithAccess(PsAccess.ReadOnly)
                : MakeNumbers(-200, -250, 1000, 900).WithAccess(PsAccess.ReadOnly);
            d.Entries[NameObject("Encoding")] = encoding;
            d.Entries[NameObject("CharStrings")] = charStrings;
            PsObject priv = NewDictionary(2);
            priv.AsDictionary.Access = PsAccess.ReadOnly;
            d.Entries[NameObject("Private")] = priv;
            d.Entries[NameObject("FID")] = NewFontId(d);
            d.Access = PsAccess.ReadOnly;
            return made;
        }
        finally
        {
            GlobalAllocation = global;
        }
    }

    /// <summary>A Type 42 font dictionary for a TrueType or OpenType face the resolver gave: glyphs by name, StandardEncoding.</summary>
    private PsObject FontFromTypeface(string name, Typeface face)
    {
        PsOutlineFace outline = new(face, face.UnitsPerEm);
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        try
        {
            PsObject charStrings = NewDictionary(Math.Min(face.GlyphCount, 4096));
            PsDictionary cs = charStrings.AsDictionary;
            for (int g = 0; g < Math.Min(face.GlyphCount, 65535); g++)
            {
                if (face.GetGlyphName((ushort)g) is { Length: > 0 } glyphName)
                {
                    cs.Entries.TryAdd(NameObject(glyphName), PsObject.Integer(g));
                }
            }

            foreach (string? glyphName in FontEncodings.Standard)
            {
                if (glyphName is not null && outline.TryGlyph(glyphName, out ushort glyph))
                {
                    cs.Entries.TryAdd(NameObject(glyphName), PsObject.Integer(glyph));
                }
            }

            cs.Entries.TryAdd(NameObject(".notdef"), PsObject.Integer(0));
            cs.Access = PsAccess.ReadOnly;
            Allocate(cs.Count * 48L);
            outlineFaces.AddOrUpdate(cs, outline);
            double em = face.UnitsPerEm;
            FontExtents extents = face.Extents;
            PsObject made = NewDictionary(10);
            PsDictionary d = made.AsDictionary;
            d.Entries[NameObject("FontName")] = NameObject(name);
            d.Entries[NameObject("FontType")] = PsObject.Integer(42);
            d.Entries[NameObject("PaintType")] = PsObject.Integer(0);
            d.Entries[NameObject("FontMatrix")] = MakeNumbers(1, 0, 0, 1, 0, 0).WithAccess(PsAccess.ReadOnly);
            d.Entries[NameObject("FontBBox")] = MakeNumbers(0, -Math.Abs(extents.Descent) / em, 1, extents.Ascent / em).WithAccess(PsAccess.ReadOnly);
            d.Entries[NameObject("Encoding")] = standardEncoding;
            d.Entries[NameObject("CharStrings")] = charStrings;

            // The tables themselves stay with the resolver's font; a copy with a changed CharStrings finds its outlines by this.
            PsObject sfnts = NewArray(0).WithAccess(PsAccess.None);
            d.Entries[NameObject("sfnts")] = sfnts;
            outlineFaces.AddOrUpdate(sfnts.AsArray, outline);
            d.Entries[NameObject("FID")] = NewFontId(d);
            d.Access = PsAccess.ReadOnly;
            return made;
        }
        finally
        {
            GlobalAllocation = global;
        }
    }

    // ----- definefont -----

    /// <summary><c>definefont</c>: <c>/Font defineresource</c> (PLRM 8.2, definefont).</summary>
    private PsError DefineFont()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        Push(NameObject("Font"));
        PsError error = DefineResource();
        if (error != PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    /// <summary>
    /// What <c>definefont</c> checks (PLRM table 5.2 and 5.10): every font a FontType and a six-number FontMatrix, base fonts
    /// an Encoding array, Type 1 a FontBBox, CharStrings and Private, Type 3 a BuildGlyph or BuildChar procedure, Type 42
    /// sfnts and CharStrings, Type 0 its mapping and descendants.
    /// </summary>
    private PsError ValidateFont(PsDictionary font, bool cid)
    {
        if (font.Access == PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        if (cid)
        {
            // CIDFonts (CIDFontType 0, 1, 2): a CIDSystemInfo and the entries each type needs.
            if (Lookup(font, "CIDFontType") is not { Type: PsType.Integer } cidType || cidType.IntegerValue is < 0 or > 4)
            {
                return PsError.InvalidFont;
            }

            if (cidType.IntegerValue != 4 && Lookup(font, "CIDSystemInfo") is not { Type: PsType.Dictionary })
            {
                return PsError.InvalidFont;
            }

            if (font.Access == PsAccess.Unlimited && !font.Entries.ContainsKey(NameObject("FontType")))
            {
                BeforeWrite(font);
                font.Entries[NameObject("FontType")] = PsObject.Integer(cidType.IntegerValue switch { 4 => 32, int kind => 9 + kind });
            }

            if (Lookup(font, "FontMatrix") is not { } cidMatrix || ReadMatrix(cidMatrix, out _) != PsError.None)
            {
                if (font.Access == PsAccess.Unlimited)
                {
                    BeforeWrite(font);
                    font.Entries[NameObject("FontMatrix")] = MakeNumbers(1, 0, 0, 1, 0, 0);
                }
            }

            return PsError.None;
        }

        if (Lookup(font, "FontType") is not { Type: PsType.Integer } type)
        {
            return PsError.InvalidFont;
        }

        if (Lookup(font, "FontMatrix") is not { } matrix || ReadMatrix(matrix, out _) != PsError.None)
        {
            return PsError.InvalidFont;
        }

        int fontType = type.IntegerValue;
        switch (fontType)
        {
            case 0:
                return ValidateComposite(font);
            case 1 or 2 or 4:
                if (Lookup(font, "Encoding") is not { Type: PsType.Array or PsType.PackedArray }
                    || Lookup(font, "CharStrings") is not { Type: PsType.Dictionary }
                    || (fontType != 2 && Lookup(font, "Private") is not { Type: PsType.Dictionary })
                    || Lookup(font, "FontBBox") is not { Type: PsType.Array or PsType.PackedArray })
                {
                    return PsError.InvalidFont;
                }

                return PsError.None;
            case 3:
                if (Lookup(font, "Encoding") is not { Type: PsType.Array or PsType.PackedArray }
                    || (Lookup(font, "BuildGlyph") is not { } glyph || !IsProcedure(glyph)) && (Lookup(font, "BuildChar") is not { } character || !IsProcedure(character)))
                {
                    return PsError.InvalidFont;
                }

                return PsError.None;
            case 42:
                if (Lookup(font, "Encoding") is not { Type: PsType.Array or PsType.PackedArray }
                    || Lookup(font, "CharStrings") is not { Type: PsType.Dictionary }
                    || (Lookup(font, "sfnts") is not { Type: PsType.Array or PsType.PackedArray } && !outlineFaces.TryGetValue(Lookup(font, "CharStrings")!.Value.AsDictionary, out _)))
                {
                    return PsError.InvalidFont;
                }

                return PsError.None;
            case 9 or 10 or 11:
                // A CIDFont made into a font with definefont: as composefont's descendants are.
                return PsError.None;
            default:
                return PsError.InvalidFont;
        }
    }

    /// <summary>A Type 0 font: FMapType 2 to 9, an Encoding of descendant indexes and an FDepVector of fonts, or a CMap for 9.</summary>
    private PsError ValidateComposite(PsDictionary font)
    {
        if (Lookup(font, "FMapType") is not { Type: PsType.Integer } map || map.IntegerValue is < 2 or > 9)
        {
            return PsError.InvalidFont;
        }

        if (Lookup(font, "FDepVector") is not { Type: PsType.Array or PsType.PackedArray } vector || vector.Length == 0)
        {
            return PsError.InvalidFont;
        }

        foreach (PsObject descendant in vector.ArraySpan)
        {
            if (descendant.Type != PsType.Dictionary)
            {
                return PsError.TypeCheck;
            }
        }

        if (map.IntegerValue == 9)
        {
            if (Lookup(font, "CMap") is not { Type: PsType.Dictionary })
            {
                return PsError.InvalidFont;
            }
        }
        else if (Lookup(font, "Encoding") is not { Type: PsType.Array or PsType.PackedArray } encoding)
        {
            return PsError.InvalidFont;
        }
        else
        {
            foreach (PsObject index in encoding.ArraySpan)
            {
                if (index.Type != PsType.Integer)
                {
                    return PsError.InvalidFont;
                }
            }
        }

        if (map.IntegerValue == 6 && Lookup(font, "SubsVector") is not { Type: PsType.String })
        {
            return PsError.InvalidFont;
        }

        return PsError.None;
    }

    /// <summary>
    /// What <c>defineresource</c> does for a font before storing it: the checks, a FID unless it has one, and the entry in
    /// <c>FontDirectory</c> (and <c>GlobalFontDirectory</c> in global VM).
    /// </summary>
    private PsError PrepareFont(PsDictionary font, bool cid)
    {
        PsError error = ValidateFont(font, cid);
        if (error != PsError.None)
        {
            return error;
        }

        bool defined = font.Entries.TryGetValue(NameObject("FID"), out PsObject fid) && fid.Type == PsType.FontId;
        error = AddFontId(font);
        return error == PsError.None && !defined && !cid && FontTypeOf(font) == 0 ? CompleteComposite(font) : error;
    }

    private void RegisterFont(in PsObject key, in PsObject font)
    {
        PsObject k = Key(key);
        PsDictionary local = localFontDirectory.AsDictionary;
        BeforeWrite(local);
        local.Entries[k] = font;
        if (GlobalAllocation)
        {
            PsDictionary global = globalFontDirectory.AsDictionary;
            BeforeWrite(global);
            global.Entries[k] = font;
        }

        standInFonts.Remove(k);
        lastDefinedFont = font;
    }

    private void UnregisterFont(in PsObject key)
    {
        PsObject k = Key(key);
        foreach (PsObject directory in (ReadOnlySpan<PsObject>)[localFontDirectory, globalFontDirectory])
        {
            PsDictionary d = directory.AsDictionary;
            if (d.Entries.ContainsKey(k) && (!d.Global || GlobalAllocation))
            {
                BeforeWrite(d);
                d.Entries.Remove(k);
            }
        }

        standInFonts.Remove(k);
    }

    /// <summary>The font each FID was given to, to tell a changed copy that still has the FID from the font itself.</summary>
    private readonly Dictionary<int, WeakReference<PsDictionary>> fontIds = [];

    private PsObject NewFontId(PsDictionary font)
    {
        Allocate(64);
        fontIds[++nextFontId] = new WeakReference<PsDictionary>(font);
        return PsObject.FontId(nextFontId);
    }

    /// <summary>Whether a font that has a FID already needs one of its own: a copy of another font that draws other glyphs (PLRM 5.9.1, step 1).</summary>
    private bool IsChangedCopy(PsDictionary font, int id)
    {
        if (font.Access != PsAccess.Unlimited || FontTypeOf(font) is 0 or 9 or 10 or 11 or 32
            || !fontIds.TryGetValue(id, out WeakReference<PsDictionary>? reference) || !reference.TryGetTarget(out PsDictionary? owner) || ReferenceEquals(owner, font))
        {
            return false;
        }

        Charge(font.Count / 4);
        PsObject matrix = NameObject("FontMatrix"), name = NameObject("FontName"), encoding = NameObject("Encoding");
        foreach (KeyValuePair<PsObject, PsObject> entry in font.Entries)
        {
            // A scaled, renamed or re-encoded copy has the same glyphs: they are cached by name.
            if (!PsKeyComparer.Instance.Equals(entry.Key, matrix) && !PsKeyComparer.Instance.Equals(entry.Key, name) && !PsKeyComparer.Instance.Equals(entry.Key, encoding)
                && !(owner.Entries.TryGetValue(entry.Key, out PsObject value) && value.PsEquals(entry.Value)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds the FID entry a font gets when it is defined, unless it has its own.</summary>
    private PsError AddFontId(PsDictionary font)
    {
        PsObject fid = NameObject("FID");
        if (font.Entries.TryGetValue(fid, out PsObject existing) && existing.Type == PsType.FontId && !IsChangedCopy(font, existing.IntegerValue))
        {
            return PsError.None;
        }

        if (font.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        BeforeWrite(font);
        font.Entries[fid] = NewFontId(font);
        return PsError.None;
    }

    // ----- makefont, scalefont, setfont, selectfont -----

    /// <summary><c>scalefont</c> and <c>makefont</c>: a copy of the font with its FontMatrix scaled or transformed; the FID stays.</summary>
    private PsError TransformFont(bool scale)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsMatrix by;
        if (scale)
        {
            if (!Peek().IsNumber)
            {
                return PsError.TypeCheck;
            }

            double s = Peek().NumberValue;
            by = new PsMatrix(s, 0, 0, s, 0, 0);
        }
        else
        {
            PsError error = ReadMatrix(Peek(), out by);
            if (error != PsError.None)
            {
                return error;
            }
        }

        if (Peek(1).Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary source = Peek(1).AsDictionary;
        if (source.Access == PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        if (!source.Entries.ContainsKey(NameObject("FID")))
        {
            return PsError.InvalidFont;
        }

        PsError failed = DeriveFont(source, by, 1, out PsObject derived);
        if (failed != PsError.None)
        {
            return failed;
        }

        Pop(2);
        Push(derived);
        return PsError.None;
    }

    /// <summary>
    /// A font's copy under a matrix. Composite fonts below a composite font are copied with it, so each one's FontMatrix
    /// holds those of the fonts above it (PLRM 5.10.3); base fonts and CIDFonts stay as they are.
    /// </summary>
    private PsError DeriveFont(PsDictionary source, PsMatrix by, int depth, out PsObject copy)
    {
        PsMatrix fontMatrix = FontMatrixOf(source);
        PsMatrix result = fontMatrix.Multiply(by);
        if (!result.IsFinite)
        {
            copy = PsObject.Null;
            return PsError.UndefinedResult;
        }

        // The same font at the same matrix is the same dictionary (PLRM 5.4: makefont keeps the fonts it made); programs that
        // scale a font for every string then share one.
        (PsDictionary, double, double, double, double, double, double, bool) cacheKey = (source, by.A, by.B, by.C, by.D, by.E, by.F, GlobalAllocation);
        if (derivedFonts.TryGetValue(cacheKey, out copy))
        {
            return PsError.None;
        }

        // The copy takes what its entries take, however many there are; a new dictionary counts the first 1,024 itself.
        Allocate(64L * Math.Max(0, source.Count + 2 - 1024));
        Charge(source.Count / 4);
        copy = NewDictionary(source.Count + 2);
        foreach (KeyValuePair<PsObject, PsObject> entry in source.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        copy.AsDictionary.Entries[NameObject("FontMatrix")] = MakeNumbers(result.A, result.B, result.C, result.D, result.E, result.F).WithAccess(PsAccess.ReadOnly);
        if (source.Entries.TryGetValue(NameObject("ScaleMatrix"), out PsObject scaleMatrix) && ReadMatrix(scaleMatrix, out PsMatrix sm) == PsError.None)
        {
            PsMatrix combined = sm.Multiply(by);
            copy.AsDictionary.Entries[NameObject("ScaleMatrix")] = MakeNumbers(combined.A, combined.B, combined.C, combined.D, combined.E, combined.F).WithAccess(PsAccess.ReadOnly);
        }
        else if (Lookup(source, "FontType") is { Type: PsType.Integer, IntegerValue: 0 })
        {
            copy.AsDictionary.Entries[NameObject("ScaleMatrix")] = MakeNumbers(by.A, by.B, by.C, by.D, by.E, by.F).WithAccess(PsAccess.ReadOnly);
        }

        PsError error = DeriveDescendants(source, copy.AsDictionary, by, depth);
        if (error != PsError.None)
        {
            return error;
        }

        copy.AsDictionary.Access = PsAccess.ReadOnly;
        if (derivedFonts.Count >= MaxDerivedFonts)
        {
            derivedFonts.Clear();
        }

        derivedFonts[cacheKey] = copy;
        return PsError.None;
    }

    /// <summary>Forgets the fonts made in local VM since the save being restored, which ends with them.</summary>
    private void DropDerivedFonts(int saveLevel)
    {
        Charge(derivedFonts.Count / 64);
        foreach (((PsDictionary, double, double, double, double, double, double, bool) key, PsObject font) in derivedFonts)
        {
            if (font.AsDictionary is { Global: false } local && local.SaveLevel >= saveLevel)
            {
                derivedFonts.Remove(key);
            }
        }
    }

    /// <summary>Gives <paramref name="target"/> a new FDepVector when <paramref name="source"/> has composite descendants, each under the matrix.</summary>
    private PsError DeriveDescendants(PsDictionary source, PsDictionary target, PsMatrix by, int depth)
    {
        if (FontTypeOf(source) != 0 || Lookup(source, "FDepVector") is not { Type: PsType.Array or PsType.PackedArray } vector)
        {
            return PsError.None;
        }

        PsObject[]? changed = null;
        for (int i = 0; i < vector.Length; i++)
        {
            PsObject item = vector.ArraySpan[i];
            if (item.Type != PsType.Dictionary || FontTypeOf(item.AsDictionary) != 0)
            {
                continue;
            }

            if (depth >= MaxCompositeDepth)
            {
                return PsError.InvalidFont;
            }

            PsError error = DeriveFont(item.AsDictionary, by, depth + 1, out PsObject derived);
            if (error != PsError.None)
            {
                return error;
            }

            changed ??= vector.ArraySpan.ToArray();
            changed[i] = derived;
            Charge(8);
        }

        if (changed is not null)
        {
            target.Entries[NameObject("FDepVector")] = MakeArray(changed);
        }

        return PsError.None;
    }

    /// <summary>
    /// What <c>definefont</c> adds to a Type 0 font (PLRM 5.10.2 and 5.10.3): the escape or shift codes its mapping needs, and
    /// its FontMatrix in the composite fonts below it.
    /// </summary>
    private PsError CompleteComposite(PsDictionary font)
    {
        int mapType = FMapTypeOf(font);
        foreach ((string key, int value, bool needed) in (ReadOnlySpan<(string, int, bool)>)[("EscChar", 255, mapType is 3 or 7), ("ShiftIn", 15, mapType == 8), ("ShiftOut", 14, mapType == 8)])
        {
            if (needed && !font.Entries.ContainsKey(NameObject(key)))
            {
                font.Entries[NameObject(key)] = PsObject.Integer(value);
            }
        }

        PsMatrix matrix = FontMatrixOf(font);
        return matrix is { A: 1, B: 0, C: 0, D: 1, E: 0, F: 0 } ? PsError.None : DeriveDescendants(font, font, matrix, 1);
    }

    /// <summary>A font's FontMatrix, or the 1000-unit one when it has none that reads.</summary>
    private PsMatrix FontMatrixOf(PsDictionary font)
    {
        return font.Entries.TryGetValue(NameObject("FontMatrix"), out PsObject m) && ReadMatrix(m, out PsMatrix read) == PsError.None
            ? read
            : new PsMatrix(0.001, 0, 0, 0.001, 0, 0);
    }

    private PsError SetFont()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        if (!Peek().AsDictionary.Entries.ContainsKey(NameObject("FID")))
        {
            return PsError.InvalidFont;
        }

        graphics.Font = Peek();
        rootFont = PsObject.Null;
        Pop(1);
        return PsError.None;
    }

    private PsError SelectFont()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject size = Peek();
        if (!size.IsNumber && size.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        Pop(1);
        PsError error = FindFont();
        if (error == PsError.None)
        {
            Push(size);
            error = TransformFont(size.IsNumber);
            if (error != PsError.None)
            {
                Pop(1);
            }
        }

        return error == PsError.None ? SetFont() : error;
    }

    /// <summary>The current font, or a stand-in (Courier at 1 unit, as a printer starts with) when none was set.</summary>
    private PsObject CurrentFontObject()
    {
        if (graphics.Font.Type == PsType.Dictionary)
        {
            return graphics.Font;
        }

        Push(NameObject("Courier"));
        FindFont();
        PsObject font = Peek();
        Pop(1);
        return font;
    }

    // ----- composefont -----

    /// <summary>
    /// <c>composefont</c> (PLRM 8.2): a Type 0 font of FMapType 9 over a CMap and the CIDFonts (or base fonts) it uses,
    /// defined as a font under the key.
    /// </summary>
    private PsError ComposeFont()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsObject key = Peek(2), cmapOperand = Peek(1), fontsOperand = Peek();
        if (fontsOperand.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        PsError error = CheckKey(key);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject cmap;
        if (cmapOperand.Type == PsType.Dictionary)
        {
            cmap = cmapOperand;
        }
        else if (cmapOperand.Type is PsType.Name or PsType.String)
        {
            Push(cmapOperand);
            Push(NameObject("CMap"));
            error = FindResource();
            if (error != PsError.None)
            {
                Pop(2);
                return error;
            }

            cmap = Peek();
            Pop(1);
        }
        else
        {
            return PsError.TypeCheck;
        }

        if (cmap.Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        List<PsObject> descendants = [];
        foreach (PsObject item in fontsOperand.ArraySpan)
        {
            PsObject descendant = item;
            if (item.Type is PsType.Name or PsType.String)
            {
                Push(item);
                Push(NameObject("CIDFont"));
                error = FindResource();
                if (error == PsError.UndefinedResource)
                {
                    Pop(1);
                    error = FindFont();
                }
                else if (error != PsError.None)
                {
                    Pop(2);
                    return error;
                }

                if (error != PsError.None)
                {
                    Pop(1);
                    return error;
                }

                descendant = Peek();
                Pop(1);
            }

            if (descendant.Type != PsType.Dictionary)
            {
                return PsError.TypeCheck;
            }

            descendants.Add(descendant);
        }

        if (descendants.Count == 0)
        {
            return PsError.RangeCheck;
        }

        PsObject font = NewDictionary(10);
        PsDictionary d = font.AsDictionary;
        d.Entries[NameObject("FontType")] = PsObject.Integer(0);
        d.Entries[NameObject("FMapType")] = PsObject.Integer(9);
        d.Entries[NameObject("FontMatrix")] = MakeNumbers(1, 0, 0, 1, 0, 0);
        d.Entries[NameObject("FontName")] = Key(key);
        d.Entries[NameObject("CMap")] = cmap;
        d.Entries[NameObject("FDepVector")] = MakeArray(descendants.ToArray());
        PsObject[] indexes = new PsObject[descendants.Count];
        for (int i = 0; i < indexes.Length; i++)
        {
            indexes[i] = PsObject.Integer(i);
        }

        d.Entries[NameObject("Encoding")] = MakeArray(indexes);
        int wmode = Lookup(cmap.AsDictionary, "WMode") is { Type: PsType.Integer } w ? w.IntegerValue : 0;
        d.Entries[NameObject("WMode")] = PsObject.Integer(wmode);
        Pop(3);
        Push(key);
        Push(font);
        return DefineFont();
    }

    // ----- the outlines behind a font -----

    /// <summary>
    /// The outlines of a base font or CIDFont whose glyphs are not procedures, made the first time a glyph is needed and
    /// kept with what the font's copies share; null when the font has none that read.
    /// </summary>
    private PsOutlineFace? OutlineFace(PsDictionary font)
    {
        int fontType = Lookup(font, "FontType") is { Type: PsType.Integer } t ? t.IntegerValue : 1;
        switch (fontType)
        {
            case 1 or 2 or 4:
                {
                    if (Lookup(font, "CharStrings") is not { Type: PsType.Dictionary } charStrings)
                    {
                        return null;
                    }

                    PsDictionary cs = charStrings.AsDictionary;
                    if (outlineFaces.TryGetValue(cs, out PsOutlineFace? known) && (known.IsSubstitute || known.SourceCount == cs.Version))
                    {
                        return known;
                    }

                    if (fontType == 2 && Lookup(font, "Private") is { Type: PsType.Dictionary } priv && outlineFaces.TryGetValue(priv.AsDictionary, out PsOutlineFace? fontSet))
                    {
                        return Keep(outlineFaces, cs, Renamed(fontSet, cs));
                    }

                    PsOutlineFace made = ConvertType1(font, cs, known);
                    outlineFaces.AddOrUpdate(cs, made);
                    return made;
                }

            case 42:
                {
                    if (Lookup(font, "CharStrings") is not { Type: PsType.Dictionary } cs42)
                    {
                        return null;
                    }

                    if (outlineFaces.TryGetValue(cs42.AsDictionary, out PsOutlineFace? fromResolver) && (fromResolver.Original is null || fromResolver.SourceCount == cs42.AsDictionary.Version))
                    {
                        return fromResolver;
                    }

                    if (Lookup(font, "sfnts") is { Type: PsType.Array } own && outlineFaces.TryGetValue(own.AsArray, out PsOutlineFace? resolved))
                    {
                        return Keep(outlineFaces, cs42.AsDictionary, Renamed(resolved, cs42.AsDictionary));
                    }

                    return Lookup(font, "sfnts") is { Type: PsType.Array or PsType.PackedArray } sfnts ? Type42Face(sfnts, cs42.AsDictionary, font) : null;
                }

            case 9:
                {
                    if (outlineFaces.TryGetValue(font, out PsOutlineFace? cff))
                    {
                        return cff;
                    }

                    if (Lookup(font, "FDArray") is not { Type: PsType.Array or PsType.PackedArray } fdArray)
                    {
                        return null;
                    }

                    // Two CIDFonts may share an FDArray and hold different glyphs.
                    object? glyphSource = (Lookup(font, "GlyphDirectory") ?? Lookup(font, "GlyphData"))?.Reference;
                    (object, object?, int, int) key = (fdArray.AsArray, glyphSource, CodeEntry(font, "CIDMapOffset", 0), 0);
                    if (sharedFaces.TryGetValue(key, out PsOutlineFace? known) && known.SourceCount == GlyphSourceCount(font) && known.Directory == DirectoryOf(font))
                    {
                        return known;
                    }

                    PsOutlineFace made = ConvertCidType0(font, fdArray, known);
                    sharedFaces[key] = made;
                    return made;
                }

            case 11:
                return Lookup(font, "sfnts") is { Type: PsType.Array or PsType.PackedArray } cidSfnts ? CidTrueTypeFace(cidSfnts, font) : null;
            default:
                return null;
        }
    }

    /// <summary>The outlines of a face under the names a copy of its CharStrings gives their glyph indexes.</summary>
    private PsOutlineFace Renamed(PsOutlineFace face, PsDictionary charStrings)
    {
        PsOutlineFace made = new(face.Face, face.Scale) { NamesOnly = true, SourceCount = charStrings.Version, Original = face.Original ?? face };
        Charge(charStrings.Count);
        Allocate(charStrings.Count * 48L);
        AddNames(made, charStrings);
        return made;
    }

    /// <summary>The names a CharStrings dictionary gives glyph indexes of a face.</summary>
    private static void AddNames(PsOutlineFace face, PsDictionary charStrings)
    {
        int count = face.Face?.GlyphCount ?? 0;
        foreach (KeyValuePair<PsObject, PsObject> entry in charStrings.Entries)
        {
            if (entry.Key.Type == PsType.Name && entry.Value.Type == PsType.Integer && entry.Value.IntegerValue >= 0 && entry.Value.IntegerValue < count)
            {
                face.AddName(entry.Key.AsName.ToString(), (ushort)entry.Value.IntegerValue);
            }
        }
    }

    /// <summary>
    /// Where a glyph of a base font comes from when its CharStrings was copied and altered (PLRM 5.9.3): a procedure, given in
    /// <paramref name="procedure"/>; a glyph of the font the copy was made of, under the name it has there; or else the
    /// font's own outlines.
    /// </summary>
    private PsOutlineFace? GlyphFace(PsDictionary font, ref string? name, out PsObject procedure)
    {
        procedure = PsObject.Null;
        if (name is null || FontTypeOf(font) is not (1 or 2 or 4 or 42) || Lookup(font, "CharStrings") is not { Type: PsType.Dictionary } charStrings
            || !HasOwnGlyphValues(charStrings.AsDictionary))
        {
            return OutlineFace(font);
        }

        PsDictionary cs = charStrings.AsDictionary;
        PsObject key = NameObject(name);
        if (!cs.Entries.TryGetValue(key, out PsObject value))
        {
            if (!cs.Entries.TryGetValue(NameObject(".notdef"), out value))
            {
                return OutlineFace(font);
            }

            // A glyph the substitute has that its own CharStrings does not list is not one the program took away.
            if (value.Reference is PsStandInGlyph other && !other.CharStrings.Entries.ContainsKey(key) && other.Face.TryGlyph(name, out _))
            {
                return other.Face;
            }

            name = ".notdef";
        }

        if (IsProcedure(value))
        {
            procedure = value;
            return null;
        }

        if (value.Reference is PsStandInGlyph glyph)
        {
            name = glyph.Name;
            return glyph.Face;
        }

        return OutlineFace(font);
    }

    /// <summary>Whether a CharStrings dictionary other than a substitute's own has procedures or a substitute's glyphs among its values.</summary>
    private bool HasOwnGlyphValues(PsDictionary charStrings)
    {
        (PsDictionary? last, GlyphValues? values) = lastGlyphValues;
        if (!ReferenceEquals(last, charStrings) || values is null)
        {
            values = glyphValues.GetOrCreateValue(charStrings);
            lastGlyphValues = (charStrings, values);
        }

        if (values.Version == charStrings.Version)
        {
            return values.Own;
        }

        bool own = false;
        if (!outlineFaces.TryGetValue(charStrings, out PsOutlineFace? face) || !face.IsSubstitute)
        {
            Charge(charStrings.Count / 16);
            foreach (PsObject value in charStrings.Entries.Values)
            {
                if (value.Reference is PsStandInGlyph || IsProcedure(value))
                {
                    own = true;
                    break;
                }
            }
        }

        values.Version = charStrings.Version;
        values.Own = own;
        return own;
    }

    /// <summary>
    /// A Type 1 font converted to CFF: each charstring decrypted with the font's lenIV and run with its Subrs, as many
    /// charstring operators as the job's step budget allows (charged at one step for eight).
    /// </summary>
    private PsOutlineFace ConvertType1(PsDictionary font, PsDictionary charStrings, PsOutlineFace? older)
    {
        int lenIV = 4;
        long copied = 0;
        List<byte[]?> subrs = [];
        if (Lookup(font, "Private") is { Type: PsType.Dictionary } priv)
        {
            if (Lookup(priv.AsDictionary, "lenIV") is { Type: PsType.Integer } l)
            {
                lenIV = l.IntegerValue;
            }

            if (Lookup(priv.AsDictionary, "Subrs") is { Type: PsType.Array or PsType.PackedArray } subrArray)
            {
                foreach (PsObject subr in subrArray.ArraySpan)
                {
                    subrs.Add(DecryptSubr(subr, lenIV, ref copied));
                }
            }
        }

        List<(string Name, byte[] CharString, IReadOnlyList<byte[]?> Subrs)> glyphs = [];
        foreach (KeyValuePair<PsObject, PsObject> entry in charStrings.Entries)
        {
            if (entry.Value.Type == PsType.String && entry.Key.Type == PsType.Name && entry.Value.Reference is not PsStandInGlyph)
            {
                Reserve(ref copied, entry.Value.Length + 64L);
                glyphs.Add((entry.Key.AsName.ToString(), Decrypt(entry.Value.StringSpan, lenIV), subrs));
            }
        }

        string name = Lookup(font, "FontName") is { } fontName ? Describe(fontName).TrimStart('/') : "Type1";
        double[] box = Lookup(font, "FontBBox") is { Type: PsType.Array or PsType.PackedArray } fb && fb.Length == 4 && AllNumbers(fb)
            ? [.. fb.ArraySpan.ToArray().Select(o => o.NumberValue)]
            : [0, 0, 0, 0];
        long budget = CharStringBudget;
        Type1Font converted = Type1Font.FromParts(PdfSafeName(name), box, InOrderOf(older, glyphs), budget);
        Charge(converted.Operations / 8);
        Allocate(converted.Cff.Length * 2L);
        if (converted.BudgetExhausted)
        {
            Warn(PdfWarningCode.PostScriptLimitReached, "charstrings:" + name, $"The font {name} runs more charstring operators than the job's budget allows; some glyphs are incomplete.");
        }

        Typeface? face = null;
        try
        {
            face = Typeface.FromCff(converted.Cff);
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException)
        {
            Warn(PdfWarningCode.PostScriptError, "font:" + name, $"The font {name} could not be converted: {e.Message}");
        }

        Dictionary<string, (double, double)> metrics = converted.Metrics;
        PsOutlineFace outline = new(face, face is null ? 1 : face.UnitsPerEm / 1000.0)
        {
            CharStringMetrics = metrics,
            SourceCount = charStrings.Version,
            Converted = (converted.GlyphNames, converted.Type2CharStrings),
        };
        for (int g = 0; g < converted.GlyphNames.Count; g++)
        {
            outline.AddName(converted.GlyphNames[g], (ushort)g);
        }

        if (older is not null)
        {
            outline.Continue(older);
        }

        return outline;
    }

    /// <summary>A font's glyphs, those an older version of it had first and in its order, so they keep their glyph ids.</summary>
    private static IEnumerable<(string Name, byte[] CharString, IReadOnlyList<byte[]?> Subrs)> InOrderOf(PsOutlineFace? older, List<(string Name, byte[] CharString, IReadOnlyList<byte[]?> Subrs)> glyphs)
    {
        if (older?.Converted is not { } then)
        {
            return glyphs;
        }

        Dictionary<string, int> order = new(StringComparer.Ordinal);
        for (int g = 0; g < then.Names.Count; g++)
        {
            order[then.Names[g]] = g;
        }

        return glyphs.OrderBy(g => order.GetValueOrDefault(g.Name, int.MaxValue));
    }

    private static bool AllNumbers(in PsObject array)
    {
        foreach (PsObject o in array.ArraySpan)
        {
            if (!o.IsNumber)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A font name kept to the characters a PDF name and a CFF name take.</summary>
    private static string PdfSafeName(string name)
    {
        StringBuilder safe = new();
        foreach (char c in name)
        {
            if (c is > ' ' and < '\u007f' and not ('(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%' or '#'))
            {
                safe.Append(c);
            }

            if (safe.Length >= 60)
            {
                break;
            }
        }

        return safe.Length > 0 ? safe.ToString() : "Font";
    }

    /// <summary>A Subrs entry decrypted, its copy counted first; null when it is no string.</summary>
    private byte[]? DecryptSubr(in PsObject subr, int lenIV, ref long copied)
    {
        Reserve(ref copied, subr.Type == PsType.String ? subr.Length + 32L : 8);
        return subr.Type == PsType.String ? Decrypt(subr.StringSpan, lenIV) : null;
    }

    /// <summary>Charstring decryption (Type 1 spec 7.2, key 4330), the first lenIV bytes dropped; lenIV -1 means not encrypted.</summary>
    internal static byte[] Decrypt(ReadOnlySpan<byte> data, int lenIV)
    {
        if (lenIV < 0)
        {
            return data.ToArray();
        }

        ushort r = 4330;
        byte[] plain = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            byte c = data[i];
            plain[i] = (byte)(c ^ (r >> 8));
            r = (ushort)(((c + r) * 52845) + 22719);
        }

        return lenIV <= plain.Length ? plain[lenIV..] : [];
    }

    /// <summary>
    /// The TrueType tables of a Type 42 font or CIDFontType 2 CIDFont, joined from its sfnts strings (each string's odd last
    /// byte is padding, Type 42 spec 4) and kept with the sfnts array; null when they do not read.
    /// </summary>
    private (Typeface? Face, PsTrueType Tables) TrueTypeFont(in PsObject sfnts, PsDictionary font)
    {
        PsObject? directory = Lookup(font, "GlyphDirectory");
        object key = sfnts.AsArray;
        (object? Directory, int Version) version = DirectoryOf(font);
        if (trueTypeFonts.TryGetValue(key, out (Typeface? Face, PsTrueType Tables, (object? Directory, int Version) Version) known) && (known.Version == version || known.Version.Directory == key))
        {
            return (known.Face, known.Tables);
        }

        byte[] tables = Join(sfnts, evenParts: true);
        Allocate(tables.Length);
        PsTrueType parsed = new(tables);
        if (!parsed.IsIncremental)
        {
            // It has its own glyphs, so no GlyphDirectory changes it.
            version = (key, 0);
        }

        if (directory is { Type: PsType.Dictionary or PsType.Array or PsType.PackedArray } glyphs && parsed.IsIncremental)
        {
            tables = WithGlyphDirectory(parsed, glyphs, CodeEntry(font, "MetricsCount", 0));
            parsed = new PsTrueType(tables);
        }

        Typeface? face = null;
        try
        {
            face = Typeface.FromMemory(tables);
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            Warn(PdfWarningCode.PostScriptError, "sfnts", $"A TrueType font's tables could not be read: {e.Message}");
        }

        if (face is not null && known.Tables?.Embedded is { } embedded && parsed.Keeps(known.Tables, embedded.Glyphs))
        {
            // Glyphs were added while the font's text is shown: it stays one font in the PDF.
            embedded.Continue(face);
            parsed.Embedded = embedded;
        }

        trueTypeFonts[key] = (face, parsed, version);
        return (face, parsed);
    }

    /// <summary>
    /// A TrueType font without glyphs of its own, with those its GlyphDirectory has so far (PLRM 5.9.4 and 5.11.3): Windows'
    /// PostScript driver adds each glyph there just before it is first shown.
    /// </summary>
    private byte[] WithGlyphDirectory(PsTrueType font, PsObject directory, int metricsCount)
    {
        int count = font.GlyphCount;
        Charge(count / 8);
        long total = 0;
        for (int i = 0; i < count; i++)
        {
            total += Glyph(i).Length;
        }

        long size = font.SizeWithGlyphs(total);
        long copied = 0;
        Reserve(ref copied, size);
        Charge((int)Math.Min(int.MaxValue, size / 256));
        Allocate(size);
        return font.WithGlyphs(Glyph, metricsCount);

        ReadOnlyMemory<byte> Glyph(int index)
        {
            PsObject value;
            if (directory.Type == PsType.Dictionary)
            {
                if (!directory.AsDictionary.Entries.TryGetValue(PsObject.Integer(index), out value))
                {
                    return default;
                }
            }
            else if (index < directory.Length)
            {
                value = directory.ArraySpan[index];
            }
            else
            {
                return default;
            }

            return value.Type == PsType.String ? ((PsString)value.Reference!).Bytes.AsMemory(value.Start, value.Length) : default;
        }
    }

    /// <summary>A font's GlyphDirectory and the writes it has had, to tell when glyphs were added.</summary>
    private (object? Directory, int Version) DirectoryOf(PsDictionary font)
    {
        return Lookup(font, "GlyphDirectory") is { Reference: PsComposite directory } ? (directory, directory.Version) : default;
    }

    /// <summary>The strings of an array as one, counted before they are copied.</summary>
    private byte[] Join(in PsObject parts, bool evenParts = false)
    {
        long total = 0;
        foreach (PsObject part in parts.ArraySpan)
        {
            Reserve(ref total, part.Type == PsType.String ? part.Length : 0);
        }

        byte[] joined = new byte[total];
        int at = 0;
        foreach (PsObject part in parts.ArraySpan)
        {
            if (part.Type == PsType.String)
            {
                ReadOnlySpan<byte> bytes = part.StringSpan;
                bytes = evenParts && bytes.Length % 2 == 1 ? bytes[..^1] : bytes;
                bytes.CopyTo(joined.AsSpan(at));
                at += bytes.Length;
            }
        }

        return at == joined.Length ? joined : joined[..at];
    }

    /// <summary>A Type 42 font's glyphs: CharStrings gives each name's glyph index, whatever the font's post and cmap tables say (5012, 4.4).</summary>
    private PsOutlineFace Type42Face(in PsObject sfnts, PsDictionary charStrings, PsDictionary font)
    {
        (object? Directory, int Version) version = DirectoryOf(font);
        (object, object?, int, int) key = (sfnts.AsArray, charStrings, 0, 0);
        if (sharedFaces.TryGetValue(key, out PsOutlineFace? known) && known.SourceCount == charStrings.Version && known.Directory == version)
        {
            return known;
        }

        (Typeface? face, PsTrueType tables) = TrueTypeFont(sfnts, font);
        PsOutlineFace made = new(face, face?.UnitsPerEm ?? 1) { NamesOnly = true, SourceCount = charStrings.Version, Directory = version, Tables = tables };
        Charge(charStrings.Count);
        Allocate(charStrings.Count * 48L);
        AddNames(made, charStrings);
        sharedFaces[key] = made;
        return made;
    }

    /// <summary>A CIDFontType 2 CIDFont's glyphs, through its CIDMap.</summary>
    private PsOutlineFace CidTrueTypeFace(in PsObject sfnts, PsDictionary font)
    {
        PsObject? map = Lookup(font, "CIDMap");
        (object, object?, int, int) key = (sfnts.AsArray, map?.Reference, map is { Type: PsType.Integer } offset ? offset.IntegerValue : 0, GdBytesOf(font));
        (object? Directory, int Version) version = DirectoryOf(font);
        if (sharedFaces.TryGetValue(key, out PsOutlineFace? known) && known.Directory == version)
        {
            return known;
        }

        (Typeface? face, PsTrueType tables) = TrueTypeFont(sfnts, font);
        PsOutlineFace made = new(face, face?.UnitsPerEm ?? 1) { CidToGlyph = CidMap(font) ?? (static cid => cid), Directory = version, Tables = tables };
        sharedFaces[key] = made;
        return made;
    }

    private int GdBytesOf(PsDictionary font)
    {
        return Lookup(font, "GDBytes") is { Type: PsType.Integer } g ? Math.Clamp(g.IntegerValue, 1, 4) : 2;
    }

    /// <summary>A CIDFontType 2 font's CIDMap (5012 and PLRM 5.11.3): a string of GDBytes-wide glyph ids, a dictionary, or an offset.</summary>
    private Func<int, int>? CidMap(PsDictionary font)
    {
        int gdBytes = GdBytesOf(font);
        long copied = 0;
        switch (Lookup(font, "CIDMap"))
        {
            case { Type: PsType.Integer } offset:
                int add = offset.IntegerValue;
                return cid => cid + add;
            case { Type: PsType.String } map:
                {
                    Reserve(ref copied, map.Length);
                    byte[] bytes = map.StringSpan.ToArray();
                    Allocate(bytes.Length);
                    return cid => ReadGlyphId(bytes, cid, gdBytes);
                }

            case { Type: PsType.Array or PsType.PackedArray } parts:
                {
                    byte[] bytes = Join(parts);
                    Allocate(bytes.Length);
                    return cid => ReadGlyphId(bytes, cid, gdBytes);
                }

            case { Type: PsType.Dictionary } dict:
                {
                    Reserve(ref copied, dict.AsDictionary.Count * 16L);
                    Allocate(dict.AsDictionary.Count * 16L);
                    Dictionary<int, int> map = [];
                    foreach (KeyValuePair<PsObject, PsObject> entry in dict.AsDictionary.Entries)
                    {
                        if (entry.Key.Type == PsType.Integer && entry.Value.Type == PsType.Integer)
                        {
                            map[entry.Key.IntegerValue] = entry.Value.IntegerValue;
                        }
                    }

                    return cid => map.TryGetValue(cid, out int glyph) ? glyph : 0;
                }

            default:
                return null;
        }
    }

    private static int ReadGlyphId(byte[] bytes, int cid, int width)
    {
        long at = (long)cid * width;
        if (cid < 0 || at + width > bytes.Length)
        {
            return 0;
        }

        int value = 0;
        for (int i = 0; i < width; i++)
        {
            value = (value << 8) | bytes[at + i];
        }

        return value;
    }

    private int GlyphSourceCount(PsDictionary font)
    {
        return Lookup(font, "GlyphDirectory") is { } directory
            ? directory.Type == PsType.Dictionary ? directory.AsDictionary.Count : directory.Length
            : Lookup(font, "CIDCount") is { Type: PsType.Integer } count ? count.IntegerValue : 0;
    }

    /// <summary>
    /// A CIDFontType 0 font (5014 and PLRM 5.11.1) converted to CFF: each CID's charstring from GlyphDirectory or from
    /// GlyphData through the CIDMap, run with the Subrs of its FDArray entry; glyphs are named cid0, cid1, ….
    /// </summary>
    private PsOutlineFace ConvertCidType0(PsDictionary font, in PsObject fdArray, PsOutlineFace? older)
    {
        int fdBytes = Lookup(font, "FDBytes") is { Type: PsType.Integer } fb ? Math.Clamp(fb.IntegerValue, 0, 4) : 1;
        int gdBytes = Lookup(font, "GDBytes") is { Type: PsType.Integer } gb ? Math.Clamp(gb.IntegerValue, 1, 4) : 4;
        int cidCount = Lookup(font, "CIDCount") is { Type: PsType.Integer } cc ? Math.Clamp(cc.IntegerValue, 0, 65536) : 0;
        int mapOffset = Lookup(font, "CIDMapOffset") is { Type: PsType.Integer } mo ? mo.IntegerValue : 0;
        byte[] data = GlyphData(font);
        long copied = data.Length;

        // Each FDArray entry's lenIV and Subrs: from its Private's Subrs array, or from GlyphData by SubrMapOffset.
        List<(int LenIV, IReadOnlyList<byte[]?> Subrs)> fds = [];
        foreach (PsObject fd in fdArray.ArraySpan)
        {
            int lenIV = 4;
            Reserve(ref copied, 64);
            List<byte[]?> subrs = [];
            if (fd.Type == PsType.Dictionary && Lookup(fd.AsDictionary, "Private") is { Type: PsType.Dictionary } priv)
            {
                PsDictionary p = priv.AsDictionary;
                if (Lookup(p, "lenIV") is { Type: PsType.Integer } l)
                {
                    lenIV = l.IntegerValue;
                }

                if (Lookup(p, "Subrs") is { Type: PsType.Array or PsType.PackedArray } array)
                {
                    foreach (PsObject subr in array.ArraySpan)
                    {
                        subrs.Add(DecryptSubr(subr, lenIV, ref copied));
                    }
                }
                else if (Lookup(p, "SubrMapOffset") is { Type: PsType.Integer } smo && Lookup(p, "SubrCount") is { Type: PsType.Integer } sc)
                {
                    int sdBytes = Lookup(p, "SDBytes") is { Type: PsType.Integer } sd ? Math.Clamp(sd.IntegerValue, 1, 4) : 4;
                    int count = Math.Clamp(sc.IntegerValue, 0, 65535);
                    for (int i = 0; i < count; i++)
                    {
                        long start = ReadOffset(data, smo.IntegerValue + ((long)i * sdBytes), sdBytes);
                        long end = ReadOffset(data, smo.IntegerValue + ((long)(i + 1) * sdBytes), sdBytes);
                        bool inside = start >= 0 && end > start && end <= data.Length;
                        Reserve(ref copied, inside ? end - start + 32 : 8);
                        subrs.Add(inside ? Decrypt(data.AsSpan((int)start, (int)(end - start)), lenIV) : null);
                    }
                }
            }

            fds.Add((lenIV, subrs));
        }

        List<(string Name, byte[] CharString, IReadOnlyList<byte[]?> Subrs)> glyphs = [];
        void AddGlyph(int cid, ReadOnlySpan<byte> fdIndex, ReadOnlySpan<byte> charString)
        {
            int fd = 0;
            foreach (byte b in fdIndex)
            {
                fd = (fd << 8) | b;
            }

            if ((uint)fd >= (uint)fds.Count)
            {
                return;
            }

            // The map's entries may overlap, so each copy is counted before it is made.
            Reserve(ref copied, charString.Length + 64L);
            glyphs.Add(("cid" + cid.ToString(CultureInfo.InvariantCulture), Decrypt(charString, fds[fd].LenIV), fds[fd].Subrs));
        }

        void AddEntry(int cid, in PsObject entry)
        {
            if (entry.Type == PsType.String && entry.Length >= fdBytes)
            {
                AddGlyph(cid, entry.StringSpan[..fdBytes], entry.StringSpan[fdBytes..]);
            }
        }

        if (Lookup(font, "GlyphDirectory") is { } directory)
        {
            if (directory.Type == PsType.Dictionary)
            {
                foreach (KeyValuePair<PsObject, PsObject> entry in directory.AsDictionary.Entries)
                {
                    if (entry.Key.Type == PsType.Integer)
                    {
                        AddEntry(entry.Key.IntegerValue, entry.Value);
                    }
                }
            }
            else if (directory.Type is PsType.Array or PsType.PackedArray)
            {
                ReadOnlySpan<PsObject> items = directory.ArraySpan;
                for (int cid = 0; cid < items.Length; cid++)
                {
                    AddEntry(cid, items[cid]);
                }
            }
        }
        else
        {
            int width = fdBytes + gdBytes;
            for (int cid = 0; cid < cidCount; cid++)
            {
                long at = mapOffset + ((long)cid * width);
                long next = at + width;
                if (next + width > data.Length)
                {
                    break;
                }

                if (at < 0)
                {
                    continue;
                }

                long start = ReadOffset(data, at + fdBytes, gdBytes);
                long end = ReadOffset(data, next + fdBytes, gdBytes);
                if (start < 0 || end <= start || end > data.Length)
                {
                    continue;
                }

                AddGlyph(cid, data.AsSpan((int)at, fdBytes), data.AsSpan((int)start, (int)(end - start)));
            }
        }

        string name = Lookup(font, "CIDFontName") is { } cidName ? Describe(cidName).TrimStart('/') : "CIDFont";
        double[] box = Lookup(font, "FontBBox") is { Type: PsType.Array or PsType.PackedArray } fbb && fbb.Length == 4 && AllNumbers(fbb)
            ? [.. fbb.ArraySpan.ToArray().Select(o => o.NumberValue)]
            : [0, 0, 0, 0];
        long budget = CharStringBudget;
        Type1Font converted = Type1Font.FromParts(PdfSafeName(name), box, InOrderOf(older, glyphs), budget);
        Charge(converted.Operations / 8);
        Allocate(converted.Cff.Length * 2L);
        Typeface? face = null;
        try
        {
            face = Typeface.FromCff(converted.Cff);
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException)
        {
            Warn(PdfWarningCode.PostScriptError, "font:" + name, $"The CIDFont {name} could not be converted: {e.Message}");
        }

        PsOutlineFace outline = new(face, face is null ? 1 : face.UnitsPerEm / 1000.0)
        {
            CharStringMetrics = converted.Metrics,
            SourceCount = GlyphSourceCount(font),
            Directory = DirectoryOf(font),
            Converted = (converted.GlyphNames, converted.Type2CharStrings),
        };
        for (int g = 0; g < converted.GlyphNames.Count; g++)
        {
            outline.AddName(converted.GlyphNames[g], (ushort)g);
        }

        if (older is not null)
        {
            outline.Continue(older);
        }

        return outline;
    }

    /// <summary>A CIDFont's GlyphData: one string, or an array of strings read as one.</summary>
    private byte[] GlyphData(PsDictionary font)
    {
        switch (Lookup(font, "GlyphData"))
        {
            case { Type: PsType.String } s:
                long copied = 0;
                Reserve(ref copied, s.Length);
                return s.StringSpan.ToArray();
            case { Type: PsType.Array or PsType.PackedArray } parts:
                return Join(parts);
            default:
                return [];
        }
    }

    private static long ReadOffset(byte[] data, long at, int width)
    {
        if (at < 0 || at + width > data.Length)
        {
            return -1;
        }

        long value = 0;
        for (int i = 0; i < width; i++)
        {
            value = (value << 8) | data[at + i];
        }

        return value;
    }

    private PsObject MakeNumbers(params ReadOnlySpan<double> values)
    {
        PsObject[] items = new PsObject[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            items[i] = PsObject.Real(values[i]);
        }

        return MakeArray(items);
    }
}
