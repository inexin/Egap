using System.Globalization;
using System.Text;

using Egami.Fonts;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.PostScript;

/// <summary>
/// What font programs run besides the core operators: <c>eexec</c> (Type 1 spec 2.3 and 7.2), the CIDInit procset that
/// CMaps and CIDFonts are written with (5014 and PLRM 5.11.4), the FontSetInit procset's <c>StartData</c> for CFF
/// (5176 appendix), and <c>imagemask</c>, which bitmap Type 3 fonts draw their glyphs with.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The run of ASCII zeros that ends an eexec section (Type 1 spec 2.3), found without decrypting past it.</summary>
    private const int TrailerZeros = 64;

    private PsObject cidInitProcSet, fontSetInitProcSet;
    private readonly Dictionary<string, PsObject> predefinedCMapDictionaries = new(StringComparer.Ordinal);
    private StringBuilder? cmapText;
    private CMap? cmapParent;

    private void InstallFontProcSets()
    {
        Define("eexec", static ip => ip.Eexec());
    }

    // ----- eexec -----

    /// <summary>
    /// <c>eexec</c>: decrypts the rest of a file (binary or hexadecimal, told apart by the first four bytes) or a string with
    /// key 55665, drops the first four plain bytes and runs the result with <c>systemdict</c> begun. The section ends at its
    /// end of file or when it closes itself (<c>currentfile closefile</c>); the source then reads on after the ciphertext.
    /// </summary>
    private PsError Eexec()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject operand = Peek();
        ReadOnlyMemory<byte> data;
        int start;
        PsFile? source = null;
        if (operand.Type == PsType.File)
        {
            PsError error = CheckReadFile(operand, out PsFile file);
            if (error != PsError.None)
            {
                return error;
            }

            source = file;
            file.FillAll();
            data = file.Data;
            start = Math.Min(file.Position, data.Length);
        }
        else if (operand.Type == PsType.String)
        {
            if (operand.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            data = operand.StringSpan.ToArray();
            start = 0;
        }
        else
        {
            return PsError.TypeCheck;
        }

        ReadOnlySpan<byte> span = data.Span;
        while (start < span.Length && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
        {
            start++;
        }

        int end = TrailerStart(span, start);
        bool hex = end - start >= 4 && IsHex(span[start]) && IsHex(span[start + 1]) && IsHex(span[start + 2]) && IsHex(span[start + 3]);
        int count = Math.Max(0, (end - start) / (hex ? 2 : 1));
        Charge(count / 16);

        // The plain bytes and, for each, where its ciphertext ends.
        Allocate((count * 5L) + 64);
        List<byte> cipher = new(count);
        List<int> ends = new(cipher.Capacity + 1);
        if (hex)
        {
            int high = -1;
            for (int i = start; i < end; i++)
            {
                int v = HexValue(span[i]);
                if (v < 0)
                {
                    continue;
                }

                if (high < 0)
                {
                    high = v;
                }
                else
                {
                    cipher.Add((byte)((high << 4) | v));
                    ends.Add(i + 1);
                    high = -1;
                }
            }
        }
        else
        {
            for (int i = start; i < end; i++)
            {
                cipher.Add(span[i]);
                ends.Add(i + 1);
            }
        }

        byte[] plain = new byte[Math.Max(0, cipher.Count - 4)];
        ushort r = 55665;
        for (int i = 0; i < cipher.Count; i++)
        {
            byte c = cipher[i];
            byte p = (byte)(c ^ (r >> 8));
            r = (ushort)(((c + r) * 52845) + 22719);
            if (i >= 4)
            {
                plain[i - 4] = p;
            }
        }

        // Where in the source each plain byte's ciphertext ends: the source reads on from there when the section closes.
        int[] map = new int[plain.Length + 1];
        map[0] = ends.Count >= 4 ? ends[3] : end;
        for (int i = 0; i < plain.Length; i++)
        {
            map[i + 1] = ends[i + 4];
        }

        PsError began = Begin(dictionaries[0]);
        if (began != PsError.None)
        {
            return began;
        }

        PsFile decrypted = new(plain, isProgram: false)
        {
            EexecSource = source,
            EexecMap = map,
            EexecDictionaries = dictionaryCount - 1,
        };
        if (source is not null)
        {
            source.Position = end;
        }

        Pop(1);
        return PushFrame(new ExecFrame { Kind = FrameKind.File, Target = PsObject.File(decrypted, executable: true, access: PsAccess.ReadOnly) });
    }

    /// <summary>
    /// The end of an eexec section: the source reads on after the ciphertext of what was read (all of it at the end of the
    /// section), and the <c>systemdict</c> eexec began is ended when it is still on top.
    /// </summary>
    private void FinishEexec(PsFile file)
    {
        if (file.EexecMap is not { } map || file.EexecFinished)
        {
            return;
        }

        file.EexecFinished = true;
        if (file.EexecSource is { } source)
        {
            int read = Math.Clamp(file.Position, 0, map.Length - 1);
            source.Position = file.Closed && read < map.Length - 1 ? map[read] : Math.Max(source.Position, map[^1]);
        }

        if (dictionaryCount == file.EexecDictionaries + 1 && ReferenceEquals(dictionaries[dictionaryCount - 1].Reference, SystemDict))
        {
            End();
        }
    }

    /// <summary>Where the trailer of zeros starts (whitespace allowed among them), or the end of the data when there is none.</summary>
    private static int TrailerStart(ReadOnlySpan<byte> data, int from)
    {
        int run = 0, runStart = -1;
        for (int i = from; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == (byte)'0')
            {
                if (run == 0)
                {
                    runStart = i;
                }

                if (++run >= TrailerZeros)
                {
                    return runStart;
                }
            }
            else if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') || run == 0)
            {
                run = 0;
            }
        }

        return data.Length;
    }

    private static bool IsHex(byte b) => HexValue(b) >= 0;

    private static int HexValue(byte b)
    {
        return b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1,
        };
    }

    // ----- the CIDInit and FontSetInit procsets -----

    /// <summary>The procsets fonts are written with, made the first time a program finds one.</summary>
    private bool FontProcSet(string name, out PsObject procSet)
    {
        procSet = PsObject.Null;
        if (name == "CIDInit")
        {
            if (cidInitProcSet.Type != PsType.Dictionary)
            {
                cidInitProcSet = MakeProcSet(
                [
                    ("begincmap", static ip => ip.BeginCMap()),
                    ("endcmap", static ip => ip.EndCMap()),
                    ("usecmap", static ip => ip.UseCMap()),
                    ("begincodespacerange", static ip => ip.BeginCMapSection()),
                    ("endcodespacerange", static ip => ip.EndCMapSection("codespacerange")),
                    ("begincidrange", static ip => ip.BeginCMapSection()),
                    ("endcidrange", static ip => ip.EndCMapSection("cidrange")),
                    ("begincidchar", static ip => ip.BeginCMapSection()),
                    ("endcidchar", static ip => ip.EndCMapSection("cidchar")),
                    ("beginbfrange", static ip => ip.BeginCMapSection()),
                    ("endbfrange", static ip => ip.EndCMapSection("bfrange")),
                    ("beginbfchar", static ip => ip.BeginCMapSection()),
                    ("endbfchar", static ip => ip.EndCMapSection("bfchar")),
                    ("beginnotdefrange", static ip => ip.BeginCMapSection()),
                    ("endnotdefrange", static ip => ip.EndCMapSection("notdefrange")),
                    ("beginnotdefchar", static ip => ip.BeginCMapSection()),
                    ("endnotdefchar", static ip => ip.EndCMapSection("notdefchar")),
                    ("beginusematrix", static ip => ip.BeginUseMatrix()),
                    ("endusematrix", static ip => ip.EndUseMatrix()),
                    ("usefont", static ip => ip.UseFont()),
                    ("beginrearrangedfont", static ip => ip.BeginRearrangedFont()),
                    ("endrearrangedfont", static ip => ip.EndRearrangedFont()),
                    ("StartData", static ip => ip.StartData()),
                ]);
            }

            procSet = cidInitProcSet;
            return true;
        }

        if (name == "FontSetInit")
        {
            if (fontSetInitProcSet.Type != PsType.Dictionary)
            {
                fontSetInitProcSet = MakeProcSet([("StartData", static ip => ip.StartData())]);
            }

            procSet = fontSetInitProcSet;
            return true;
        }

        return false;
    }

    private PsObject MakeProcSet(ReadOnlySpan<(string Name, Func<PostScriptInterpreter, PsError> Run)> operators)
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsObject procSet = NewDictionary(operators.Length + 2);
        GlobalAllocation = global;
        foreach ((string name, Func<PostScriptInterpreter, PsError> run) in operators)
        {
            PsName n = Names.Get(name);
            procSet.AsDictionary.Entries[PsObject.Name(n)] = PsObject.Operator(new PsOperator(n, run));
        }

        procSet.AsDictionary.Access = PsAccess.ReadOnly;
        return procSet;
    }

    /// <summary>A predefined CMap as a CMap dictionary (CMapName, WMode, CIDSystemInfo), made once per name.</summary>
    private PsObject PredefinedCMapDictionary(string name, CMap cmap)
    {
        if (predefinedCMapDictionaries.TryGetValue(name, out PsObject known))
        {
            return known;
        }

        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsObject dict = NewDictionary(6);
        PsObject info = NewDictionary(3);
        GlobalAllocation = global;
        string ordering = name.Contains("GB", StringComparison.Ordinal) ? "GB1"
            : name.Contains("CNS", StringComparison.Ordinal) || name.Contains("B5", StringComparison.Ordinal) || name.Contains("ETen", StringComparison.Ordinal) ? "CNS1"
            : name.Contains("KSC", StringComparison.Ordinal) || name.Contains("KSCms", StringComparison.Ordinal) || name.Contains("UHC", StringComparison.Ordinal) ? "Korea1"
            : name.StartsWith("Identity", StringComparison.Ordinal) ? "Identity" : "Japan1";
        info.AsDictionary.Entries[NameObject("Registry")] = MakeString("Adobe");
        info.AsDictionary.Entries[NameObject("Ordering")] = MakeString(ordering);
        info.AsDictionary.Entries[NameObject("Supplement")] = PsObject.Integer(0);
        dict.AsDictionary.Entries[NameObject("CMapName")] = NameObject(name);
        dict.AsDictionary.Entries[NameObject("CMapType")] = PsObject.Integer(1);
        dict.AsDictionary.Entries[NameObject("WMode")] = PsObject.Integer(cmap.IsVertical ? 1 : 0);
        dict.AsDictionary.Entries[NameObject("CIDSystemInfo")] = info;
        dict.AsDictionary.Access = PsAccess.ReadOnly;
        cmaps[dict.AsDictionary] = cmap;
        predefinedCMapDictionaries[name] = dict;
        return dict;
    }

    private PsError BeginCMap()
    {
        cmapText = new StringBuilder();
        cmapParent = null;
        selectors = new CMapSelectors();
        selectedFont = 0;
        return PsError.None;
    }

    /// <summary><c>usecmap</c>: the CMap named is put under the one being written.</summary>
    private PsError UseCMap()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        Push(NameObject("CMap"));
        PsError error = FindResource();
        if (error != PsError.None)
        {
            Pop(1);
            return error;
        }

        if (Peek().Type == PsType.Dictionary && cmaps.TryGetValue(Peek().AsDictionary, out CMap? parent))
        {
            if (selectors is null)
            {
                // Outside begincmap there is no CMap to put it under.
                return PsError.Undefined;
            }

            if (!selectors.TryUse(cmapSelectors.GetValueOrDefault(Peek().AsDictionary)))
            {
                return PsError.LimitCheck;
            }

            cmapParent = parent;
        }

        Pop(1);
        return PsError.None;
    }

    /// <summary>The <c>begin</c> half of a CMap section: the count gives way to a mark the <c>end</c> half reads to.</summary>
    private PsError BeginCMapSection()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        Peek() = PsObject.Mark;
        return PsError.None;
    }

    /// <summary>The <c>end</c> half: the section's operands written as CMap text, read by Egap's CMap parser at <c>endcmap</c>.</summary>
    private PsError EndCMapSection(string? section)
    {
        int count = 0;
        while (count < operandCount && Peek(count).Type != PsType.Mark)
        {
            count++;
        }

        if (count == operandCount)
        {
            return PsError.UnmatchedMark;
        }

        if (section is not null && cmapText is not null)
        {
            RecordSelectors(section, count);
            cmapText.Append("begin").Append(section).Append('\n');
            for (int i = count - 1; i >= 0; i--)
            {
                AppendCMapToken(cmapText, Peek(i));
                cmapText.Append(' ');
            }

            cmapText.Append("\nend").Append(section).Append('\n');
            Charge(count);
        }

        Pop(count + 1);
        return PsError.None;
    }

    private void AppendCMapToken(StringBuilder text, in PsObject o, bool inArray = false)
    {
        Charge(1);
        switch (o.Type)
        {
            case PsType.String:
                // A code is at most 4 bytes and its Unicode text at most 512 (5014, bfchar).
                ReadOnlySpan<byte> bytes = o.StringSpan[..Math.Min(o.Length, 512)];
                Allocate((bytes.Length * 4) + 8);
                text.Append('<');
                foreach (byte b in bytes)
                {
                    text.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }

                text.Append('>');
                break;
            case PsType.Integer:
                text.Append(o.IntegerValue.ToString(CultureInfo.InvariantCulture));
                break;
            case PsType.Real:
                text.Append(((int)o.RealValue).ToString(CultureInfo.InvariantCulture));
                break;
            case PsType.Name:
                text.Append('/').Append(o.AsName.ToString());
                break;
            case PsType.Array or PsType.PackedArray when !inArray:
                text.Append('[');
                foreach (PsObject item in o.ArraySpan)
                {
                    AppendCMapToken(text, item, inArray: true);
                    text.Append(' ');
                }

                text.Append(']');
                break;
        }
    }

    /// <summary><c>endcmap</c>: the CMap written so far is read and kept with the current dictionary (the CMap's).</summary>
    private PsError EndCMap()
    {
        PsDictionary current = CurrentDictionary;
        StringBuilder header = new();
        if (Lookup(current, "CMapName") is { Type: PsType.Name } name)
        {
            header.Append("/CMapName /").Append(name.AsName.ToString()).Append(" def\n");
        }

        if (Lookup(current, "WMode") is { Type: PsType.Integer } wmode)
        {
            header.Append("/WMode ").Append(wmode.IntegerValue.ToString(CultureInfo.InvariantCulture)).Append(" def\n");
        }

        header.Append(cmapText);
        CMap cmap = CMap.Parse(Encoding.Latin1.GetBytes(header.ToString()));
        if (cmapParent is not null)
        {
            cmap.Include(cmapParent);
        }

        cmaps[current] = cmap;
        if (selectors is not null)
        {
            cmapSelectors[current] = selectors;
        }

        selectors = null;
        cmapText = null;
        cmapParent = null;
        return PsError.None;
    }

    /// <summary>
    /// <c>StartData</c>: with a name (FontSetInit), the next bytes are a CFF FontSet whose fonts become Font (or CIDFont)
    /// resources; with (Binary) or (Hex) (CIDInit), they are the current CIDFont's GlyphData, and the CIDFont is defined.
    /// </summary>
    private PsError StartData()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int length = Peek().IntegerValue;
        PsObject kind = Peek(1);
        if (length < 0)
        {
            return PsError.RangeCheck;
        }

        PsObject currentFile = CurrentFile();
        PsError error = CheckReadFile(currentFile, out PsFile file);
        if (error != PsError.None)
        {
            return error;
        }

        bool hex = kind.Type == PsType.String && Encoding.Latin1.GetString(kind.StringSpan) == "Hex";
        byte[] data = ReadData(file, length, hex);
        Charge(data.Length / 16);
        Allocate(data.Length + 64L);
        Pop(2);
        return kind.Type == PsType.String ? DefineCidFontData(data) : DefineFontSet(kind, data);
    }

    private static byte[] ReadData(PsFile file, int length, bool hex)
    {
        if (hex)
        {
            file.FillAll();
        }
        else
        {
            file.Ensure(length);
        }

        ReadOnlySpan<byte> span = file.Data.Span;
        int at = Math.Min(file.Position, span.Length);
        if (!hex)
        {
            int take = Math.Min(length, span.Length - at);
            byte[] bytes = span.Slice(at, take).ToArray();
            file.Position = at + take;
            return bytes;
        }

        List<byte> decoded = new(Math.Min(length, 1 << 20));
        int high = -1;
        while (at < span.Length && decoded.Count < length)
        {
            byte b = span[at++];
            if (b == '>')
            {
                break;
            }

            int v = HexValue(b);
            if (v < 0)
            {
                continue;
            }

            if (high < 0)
            {
                high = v;
            }
            else
            {
                decoded.Add((byte)((high << 4) | v));
                high = -1;
            }
        }

        // The data ends with '>' (5014, StartData), after the bytes it counts.
        int end = at;
        while (end < span.Length && span[end] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            end++;
        }

        file.Position = end < span.Length && span[end] == '>' && (at == 0 || span[at - 1] != '>') ? end + 1 : at;
        return [.. decoded];
    }

    /// <summary>The CIDFont being written gets its GlyphData (as strings of at most 65,535 bytes) and is defined as a resource.</summary>
    private PsError DefineCidFontData(byte[] data)
    {
        PsDictionary font = CurrentDictionary;
        if (font.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        const int Chunk = 65535;
        PsObject glyphData;
        if (data.Length <= Chunk)
        {
            glyphData = MakeString(data);
        }
        else
        {
            PsObject[] parts = new PsObject[(data.Length + Chunk - 1) / Chunk];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = MakeString(data.AsSpan(i * Chunk, Math.Min(Chunk, data.Length - (i * Chunk))));
            }

            glyphData = MakeArray(parts);
        }

        PsError error = Store(font, NameObject("GlyphData"), glyphData);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject fontObject = dictionaries[dictionaryCount - 1];
        PsObject name = Lookup(font, "CIDFontName") ?? NameObject("CIDFont");
        End();
        if (dictionaryCount > 3 && ReferenceEquals(dictionaries[dictionaryCount - 1].Reference, cidInitProcSet.Reference))
        {
            End();
        }

        Push(name);
        Push(fontObject);
        Push(NameObject("CIDFont"));
        error = DefineResource();
        if (error != PsError.None)
        {
            Pop(3);
            return error;
        }

        Pop(1);
        return PsError.None;
    }

    /// <summary>A CFF FontSet's first font as a FontType 2 font (or, CID-keyed, a CIDFontType 0 CIDFont), its glyphs by name.</summary>
    private PsError DefineFontSet(in PsObject setName, byte[] data)
    {
        FontProgram program;
        try
        {
            program = FontProgram.FromFile(data);
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            Warn(PdfWarningCode.PostScriptError, "cff", $"A CFF font set could not be read: {e.Message}");
            return PsError.None;
        }

        Typeface face = program.Typeface;
        string fontName = face.PostScriptName is { Length: > 0 } n ? n : "CFF";
        double em = face.UnitsPerEm;
        PsOutlineFace outline = new(face, 1);
        bool cid = face.CidSystemInfo is not null;
        PsObject font = NewDictionary(12);
        PsDictionary d = font.AsDictionary;
        d.Entries[NameObject("FontMatrix")] = MakeNumbers(1 / em, 0, 0, 1 / em, 0, 0);
        FontExtents extents = face.Extents;
        d.Entries[NameObject("FontBBox")] = MakeNumbers(0, -Math.Abs(extents.Descent), em, extents.Ascent);
        d.Entries[NameObject("PaintType")] = PsObject.Integer(0);
        if (cid)
        {
            d.Entries[NameObject("CIDFontName")] = NameObject(fontName);
            d.Entries[NameObject("CIDFontType")] = PsObject.Integer(0);
            d.Entries[NameObject("FontType")] = PsObject.Integer(9);
            PsObject info = NewDictionary(3);
            CidSystemInfo system = face.CidSystemInfo!;
            info.AsDictionary.Entries[NameObject("Registry")] = MakeString(system.Registry);
            info.AsDictionary.Entries[NameObject("Ordering")] = MakeString(system.Ordering);
            info.AsDictionary.Entries[NameObject("Supplement")] = PsObject.Integer(system.Supplement);
            d.Entries[NameObject("CIDSystemInfo")] = info;
            d.Entries[NameObject("CIDCount")] = PsObject.Integer(face.GlyphCount);
            outlineFaces[d] = outline;
        }
        else
        {
            d.Entries[NameObject("FontName")] = NameObject(fontName);
            d.Entries[NameObject("FontType")] = PsObject.Integer(2);
            string?[] encoding = program.BuiltInEncoding ?? FontEncodings.Standard;
            d.Entries[NameObject("Encoding")] = ReferenceEquals(encoding, FontEncodings.Standard) ? standardEncoding : EncodingArray(encoding);
            PsObject charStrings = NewDictionary(Math.Min(face.GlyphCount, 4096));
            for (int g = 0; g < Math.Min(face.GlyphCount, 65535); g++)
            {
                if (face.GetGlyphName((ushort)g) is { Length: > 0 } glyphName)
                {
                    charStrings.AsDictionary.Entries.TryAdd(NameObject(glyphName), PsObject.Integer(g));
                    outline.AddName(glyphName, (ushort)g);
                }
            }

            Allocate(charStrings.AsDictionary.Count * 48L);
            charStrings.AsDictionary.Access = PsAccess.ReadOnly;
            d.Entries[NameObject("CharStrings")] = charStrings;
            d.Entries[NameObject("Private")] = NewDictionary(1);
            outlineFaces[charStrings.AsDictionary] = outline;
        }

        Push(NameObject(fontName));
        Push(font);
        Push(NameObject(cid ? "CIDFont" : "Font"));
        PsError error = DefineResource();
        if (error != PsError.None)
        {
            Pop(3);
            return error;
        }

        Pop(1);
        _ = setName;
        return PsError.None;
    }

    // ----- imagemask -----

    /// <summary>
    /// <c>imagemask</c> (PLRM 8.2), in the five-operand form or with an image dictionary: the stencil is painted in the fill
    /// colour, inside a Type 3 glyph as part of the glyph.
    /// </summary>
    private PsError ImageMaskOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        int width, height;
        bool polarity;
        PsMatrix imageMatrix;
        PsObject[] sources;
        int used;
        if (Peek().Type == PsType.Dictionary)
        {
            PsDictionary d = Peek().AsDictionary;
            if (d.Access == PsAccess.None)
            {
                return PsError.InvalidAccess;
            }

            if (Lookup(d, "Width") is not { Type: PsType.Integer } w || Lookup(d, "Height") is not { Type: PsType.Integer } h
                || Lookup(d, "DataSource") is not { } source || Lookup(d, "ImageMatrix") is not { } matrix)
            {
                return PsError.TypeCheck;
            }

            if (Lookup(d, "BitsPerComponent") is { Type: PsType.Integer } bits && bits.IntegerValue != 1)
            {
                return PsError.RangeCheck;
            }

            PsError error = ReadMatrix(matrix, out imageMatrix);
            if (error != PsError.None)
            {
                return error;
            }

            width = w.IntegerValue;
            height = h.IntegerValue;
            polarity = Lookup(d, "Decode") is { Type: PsType.Array or PsType.PackedArray } decode && decode.Length == 2 && decode.ArraySpan[0].IsNumber && decode.ArraySpan[0].NumberValue == 1;
            sources = [source];
            used = 1;
        }
        else
        {
            if (operandCount < 5)
            {
                return PsError.StackUnderflow;
            }

            PsError error = ReadMatrix(Peek(1), out imageMatrix);
            if (error != PsError.None)
            {
                return error;
            }

            if (Peek(2).Type != PsType.Boolean || Peek(3).Type != PsType.Integer || Peek(4).Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            width = Peek(4).IntegerValue;
            height = Peek(3).IntegerValue;
            polarity = Peek(2).BooleanValue;
            sources = [Peek()];
            used = 5;
        }

        if (width < 0 || height < 0)
        {
            return PsError.RangeCheck;
        }

        bool draw = Painting && charPathTarget is null && Device is PostScriptPdfDevice && width > 0 && height > 0;
        long need = ((width + 7L) / 8) * height;
        if (draw && need * 2 > MemoryLeft)
        {
            return PsError.LimitCheck;
        }

        List<byte>? data = draw ? new List<byte>((int)Math.Min(need, 1 << 16)) : null;
        PsError read = ConsumeImageData(sources, width, height, 1, 1, data);
        if (read != PsError.None)
        {
            return read;
        }

        Pop(used);
        if (draw && imageMatrix.TryInvert(out PsMatrix imageToUser))
        {
            byte[] bytes = new byte[need];
            data!.CopyTo(0, bytes, 0, (int)Math.Min(need, data.Count));
            PsMatrix unit = new PsMatrix(width, 0, 0, -height, 0, height).Multiply(imageToUser).Multiply(graphics.Matrix);
            ((PostScriptPdfDevice)Device!).ImageMask(this, graphics, width, height, unit, bytes, polarity);
        }

        return PsError.None;
    }
}
