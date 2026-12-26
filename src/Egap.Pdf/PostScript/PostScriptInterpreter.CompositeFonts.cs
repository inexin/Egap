using System.Runtime.CompilerServices;
using System.Text;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Composite fonts (PLRM 5.10 and 5.11.4): how the bytes of a show string select a descendant and a glyph in it, by the
/// font's FMapType, through nested composite fonts and through CMaps that name several descendants.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>How deep composite fonts may nest (PLRM 5.10.3).</summary>
    private const int MaxCompositeDepth = 5;

    /// <summary>What each program CMap says beyond CIDs in descendant 0: other descendants, character codes and names, notdef.</summary>
    private readonly ConditionalWeakTable<object, CMapSelectors> cmapSelectors = [];
    private CMapSelectors? selectors;

    /// <summary>How many CMaps may build on one another with <c>usecmap</c>: looking a code up goes through all of them.</summary>
    private const int MaxCMapDepth = 32;

    private int selectedFont;
    private int matrixFont;

    /// <summary>The name and component fonts of the rearranged font being written.</summary>
    private (PsObject Key, PsObject Fonts)? rearranged;

    /// <summary>What a CMap maps a code to: a CID, else a character code for a base or composite font, else a glyph name.</summary>
    private readonly record struct CMapSelector(int Font, int Cid, byte[]? Code = null, string? Name = null);

    /// <summary>The mappings a CMap makes with <c>usefont</c> other than 0, and its bf and notdef mappings.</summary>
    private sealed class CMapSelectors
    {
        private readonly Dictionary<(int Length, int Code), CMapSelector> chars = [];
        private readonly List<(int Length, int Low, int High, CMapSelector First)> ranges = [];
        private readonly List<(int Length, int Low, int High, int Font, int Cid)> notdef = [];

        public CMapSelectors? Parent { get; private set; }

        /// <summary>How many CMaps this one builds on.</summary>
        public int Depth { get; private set; }

        /// <summary>Puts a CMap under this one; false when too many build on one another.</summary>
        public bool TryUse(CMapSelectors? parent)
        {
            if (parent is not null && parent.Depth + 1 > MaxCMapDepth)
            {
                return false;
            }

            Parent = parent;
            Depth = parent is null ? 0 : parent.Depth + 1;
            return true;
        }

        /// <summary>Where a rearranged font keeps the parent's descendants after the first; 0 when the numbers are the same.</summary>
        public int ParentFonts { get; set; }

        /// <summary>The matrices of <c>beginusematrix</c>, applied to a descendant as makefont would.</summary>
        public Dictionary<int, PsMatrix> Matrices { get; } = [];

        public bool HasNotdef => notdef.Count > 0 || Parent?.HasNotdef == true;

        public PsMatrix? MatrixOf(int font)
        {
            if (Matrices.TryGetValue(font, out PsMatrix m))
            {
                return m;
            }

            return ParentFonts == 0 || font == 0 ? Parent?.MatrixOf(font) : font >= ParentFonts ? Parent?.MatrixOf(font - ParentFonts + 1) : null;
        }

        /// <summary>How much a lookup searches, which the program pays for.</summary>
        public int Cost => ranges.Count + notdef.Count + (Parent?.Cost ?? 0);

        public void Add(int length, int low, int high, CMapSelector first)
        {
            if (low == high)
            {
                chars[(length, low)] = first;
            }
            else
            {
                ranges.Add((length, low, high, first));
            }
        }

        public void AddNotdef(int length, int low, int high, int font, int cid)
        {
            notdef.Add((length, low, high, font, cid));
        }

        public bool TryGet(int code, int length, out CMapSelector selector)
        {
            if (chars.TryGetValue((length, code), out selector))
            {
                return true;
            }

            for (int i = ranges.Count - 1; i >= 0; i--)
            {
                (int l, int low, int high, CMapSelector first) = ranges[i];
                if (l == length && code >= low && code <= high)
                {
                    selector = first.Code is { Length: > 0 } start ? first with { Code = [.. start[..^1], (byte)(start[^1] + (code - low))] } : first with { Cid = first.Cid + (code - low) };
                    return true;
                }
            }

            if (Parent is null || !Parent.TryGet(code, length, out selector))
            {
                return false;
            }

            selector = FromParent(selector);
            return true;
        }

        /// <summary>The CID shown for a code without a mapping: every code of a notdef range has the same one.</summary>
        public bool TryNotdef(int code, int length, out CMapSelector selector)
        {
            for (int i = notdef.Count - 1; i >= 0; i--)
            {
                (int l, int low, int high, int font, int cid) = notdef[i];
                if (l == length && code >= low && code <= high)
                {
                    selector = new CMapSelector(font, cid);
                    return true;
                }
            }

            selector = default;
            if (Parent is null || !Parent.TryNotdef(code, length, out selector))
            {
                return false;
            }

            selector = FromParent(selector);
            return true;
        }

        private CMapSelector FromParent(CMapSelector selector)
        {
            return ParentFonts == 0 || selector.Font == 0 ? selector : selector with { Font = ParentFonts + selector.Font - 1 };
        }
    }

    /// <summary><c>usefont</c>: the descendant the mappings that follow select.</summary>
    private PsError UseFont()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (Peek().IntegerValue < 0 || (rearranged is { } r && Peek().IntegerValue >= r.Fonts.Length))
        {
            return PsError.RangeCheck;
        }

        selectedFont = Peek().IntegerValue;
        Pop(1);
        return PsError.None;
    }

    /// <summary><c>beginusematrix</c> takes the descendant the matrix before <c>endusematrix</c> transforms.</summary>
    private PsError BeginUseMatrix()
    {
        int font = operandCount > 0 && Peek().Type == PsType.Integer ? Peek().IntegerValue : 0;
        PsError error = BeginCMapSection();
        matrixFont = error == PsError.None ? font : matrixFont;
        return error;
    }

    private PsError EndUseMatrix()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(), out PsMatrix matrix);
        if (error != PsError.None)
        {
            return error;
        }

        if (selectors is not null)
        {
            selectors.Matrices[matrixFont] = matrix;
        }

        return EndCMapSection(null);
    }

    /// <summary><c>beginrearrangedfont</c> (5014, section 6): the mappings that follow go over those of the first font named.</summary>
    private PsError BeginRearrangedFont()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (Peek().Length == 0)
        {
            return PsError.RangeCheck;
        }

        rearranged = (Peek(1), Peek());
        selectors = new CMapSelectors();
        selectedFont = 0;
        cmapText = new StringBuilder();
        cmapParent = null;
        Pop(2);
        return PsError.None;
    }

    /// <summary><c>endrearrangedfont</c>: defines the font, with the template's CMap under the new mappings.</summary>
    private PsError EndRearrangedFont()
    {
        if (rearranged is not { } made || selectors is not { } mappings)
        {
            return PsError.SyntaxError;
        }

        rearranged = null;
        selectors = null;
        cmapText = null;
        Push(made.Fonts.ArraySpan[0]);
        if (Peek().Type != PsType.Dictionary)
        {
            PsError found = FindFont();
            if (found != PsError.None)
            {
                Pop(1);
                return found;
            }
        }

        PsObject template = Peek();
        Pop(1);
        if (template.Type != PsType.Dictionary || FontTypeOf(template.AsDictionary) != 0 || FMapTypeOf(template.AsDictionary) != 9
            || Lookup(template.AsDictionary, "CMap") is not { Type: PsType.Dictionary } cmap || CMapOf(template.AsDictionary) is not { } map)
        {
            return PsError.InvalidFont;
        }

        PsError error = Descendant(template.AsDictionary, 0, out PsDictionary first);
        if (error != PsError.None)
        {
            return error;
        }

        // The copy takes what its entries take, however many there are.
        int entries = cmap.AsDictionary.Count;
        Allocate(64L * entries);
        Charge(entries / 4);
        PsObject copy = NewDictionary(entries);
        foreach (KeyValuePair<PsObject, PsObject> entry in cmap.AsDictionary.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        // The template's descendants after the first come after the components, out of the way of their numbers.
        PsObject[] templateFonts = Lookup(template.AsDictionary, "FDepVector")!.Value.ArraySpan.ToArray();
        PsObject[] fonts = [PsObject.Dictionary(first), .. made.Fonts.ArraySpan[1..], .. templateFonts.AsSpan(1)];
        if (!mappings.TryUse(cmapSelectors.TryGetValue(cmap.AsDictionary, out CMapSelectors? from) ? from : null))
        {
            return PsError.LimitCheck;
        }

        mappings.ParentFonts = made.Fonts.Length;
        cmaps.AddOrUpdate(copy.AsDictionary, map);
        cmapSelectors.AddOrUpdate(copy.AsDictionary, mappings);
        int below = operandCount;
        Push(made.Key);
        Push(copy);
        Push(MakeArray(fonts));
        error = ComposeFont();
        Pop(Math.Max(0, operandCount - below));
        return error;
    }

    /// <summary>Keeps what one section of a CMap maps when <see cref="CMap"/> has no place for it.</summary>
    private void RecordSelectors(string section, int count)
    {
        if (selectors is null || section == "codespacerange" || (section is "cidrange" or "cidchar" && selectedFont == 0 && rearranged is null && selectors.Parent is null))
        {
            return;
        }

        bool range = section.EndsWith("range", StringComparison.Ordinal);
        int step = range ? 3 : 2;
        for (int at = count - 1; at - step + 1 >= 0; at -= step)
        {
            PsObject first = Peek(at), last = range ? Peek(at - 1) : first, to = Peek(at - step + 1);
            if (first.Type != PsType.String || last.Type != PsType.String || first.Length is 0 or > 4 || last.Length != first.Length)
            {
                continue;
            }

            int length = first.Length, low = CodeOf(first.StringSpan), high = CodeOf(last.StringSpan);
            if (high < low)
            {
                continue;
            }

            if (to.Type == PsType.Integer)
            {
                if (section.StartsWith("notdef", StringComparison.Ordinal))
                {
                    selectors.AddNotdef(length, low, high, selectedFont, to.IntegerValue);
                }
                else
                {
                    selectors.Add(length, low, high, new CMapSelector(selectedFont, to.IntegerValue));
                }
            }
            else if (to.Type is PsType.Array or PsType.PackedArray)
            {
                ReadOnlySpan<PsObject> items = to.ArraySpan;
                Charge(items.Length);
                Allocate(Math.Min(items.Length, (long)high - low + 1) * 64, global: true);
                for (int i = 0; i < items.Length && low + i <= high; i++)
                {
                    if (SelectorOf(items[i]) is { } item)
                    {
                        selectors.Add(length, low + i, low + i, item);
                    }
                }
            }
            else if (SelectorOf(to) is { } selector)
            {
                selectors.Add(length, low, high, selector);
            }
        }
    }

    // One string for each name, however often a CMap maps to it.
    private readonly ConditionalWeakTable<PsName, string> selectorNames = [];

    private string SelectorName(PsName name)
    {
        if (!selectorNames.TryGetValue(name, out string? text))
        {
            text = name.ToString();
            Allocate((text.Length * 2L) + 32, global: true);
            selectorNames.Add(name, text);
        }

        return text;
    }

    private CMapSelector? SelectorOf(in PsObject to)
    {
        return to.Type switch
        {
            PsType.String when to.Length <= 8 => new CMapSelector(selectedFont, 0, to.StringSpan.ToArray()),
            PsType.Name => new CMapSelector(selectedFont, 0, null, SelectorName(to.AsName)),
            _ => null,
        };
    }

    private static int CodeOf(ReadOnlySpan<byte> bytes)
    {
        int code = 0;
        foreach (byte b in bytes)
        {
            code = (code << 8) | b;
        }

        return code;
    }

    // ----- decoding -----

    private int FontTypeOf(PsDictionary font)
    {
        return Lookup(font, "FontType") is { Type: PsType.Integer } t ? t.IntegerValue : 1;
    }

    private int FMapTypeOf(PsDictionary font)
    {
        return Lookup(font, "FMapType") is { Type: PsType.Integer } t ? t.IntegerValue : 0;
    }

    private int CodeEntry(PsDictionary font, string key, int otherwise)
    {
        return Lookup(font, key) is { Type: PsType.Integer } v ? v.IntegerValue : otherwise;
    }

    /// <summary>The glyphs a string selects in a composite font. A code past an Encoding or FDepVector, or cut short, is rangecheck (5.10.1).</summary>
    private PsError DecodeComposite(PsDictionary font, PsMatrix matrix, ReadOnlySpan<byte> text, List<Glyph> glyphs)
    {
        int wmode = Wmode(font);
        int at = 0;
        if (FMapTypeOf(font) is not (3 or 7 or 8))
        {
            while (at < text.Length)
            {
                PsError error = DecodeNonmodal(font, matrix, text, ref at, -1, 1, wmode, 0, glyphs);
                if (error != PsError.None)
                {
                    return error;
                }
            }

            return PsError.None;
        }

        return DecodeModal(font, matrix, text, wmode, glyphs);
    }

    /// <summary>FMapType 3, 7 and 8: a font stays selected until an escape or shift code (5.10.1 and 5.10.3).</summary>
    private PsError DecodeModal(PsDictionary root, PsMatrix rootMatrix, ReadOnlySpan<byte> text, int wmode, List<Glyph> glyphs)
    {
        bool shift = FMapTypeOf(root) == 8;
        int escape = CodeEntry(root, "EscChar", 255);
        int shiftIn = CodeEntry(root, "ShiftIn", 15), shiftOut = CodeEntry(root, "ShiftOut", 14);

        // The escape-mapped fonts above the selected one, the nearest last; no selected font means descendant 0 comes next.
        List<(PsDictionary Font, PsMatrix Matrix)> parents = [(root, rootMatrix)];
        PsDictionary? selected = null;
        PsMatrix selectedMatrix = default;
        int number = 0;
        int at = 0;
        while (at < text.Length)
        {
            int b = text[at];
            PsError error;
            if (shift && (b == shiftIn || b == shiftOut))
            {
                at++;
                number = b == shiftIn ? 0 : 1;
                error = Select(number, out selected);
                if (error != PsError.None)
                {
                    return error;
                }

                continue;
            }

            if (!shift && b == escape)
            {
                at++;
                bool passDown = false;
                while (true)
                {
                    if (at >= text.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    int next = text[at++];
                    if (next != escape)
                    {
                        number = next;
                        break;
                    }

                    if (FMapTypeOf(parents[^1].Font) == 7)
                    {
                        if (at >= text.Length)
                        {
                            return PsError.RangeCheck;
                        }

                        number = text[at++] + 256;
                        break;
                    }

                    if (parents.Count == 1)
                    {
                        // Nothing above: font 0 gets the escape code as a character.
                        number = 0;
                        passDown = true;
                        at--;
                        break;
                    }

                    parents.RemoveAt(parents.Count - 1);
                }

                error = Select(number, out selected);
                if (error != PsError.None)
                {
                    return error;
                }

                if (!passDown)
                {
                    continue;
                }
            }

            for (int depth = 0; selected is null; depth++)
            {
                if (depth > MaxCompositeDepth)
                {
                    return PsError.InvalidFont;
                }

                number = 0;
                error = Select(0, out selected);
                if (error != PsError.None)
                {
                    return error;
                }
            }

            if (FontTypeOf(selected) == 0)
            {
                error = DecodeNonmodal(selected, selectedMatrix, text, ref at, -1, parents.Count + 1, wmode, number << 8, glyphs);
                if (error != PsError.None)
                {
                    return error;
                }
            }
            else
            {
                AddGlyph(selected, selectedMatrix, shift ? text[at] : (number << 8) | text[at], text[at], wmode, glyphs);
                at++;
            }
        }

        return PsError.None;

        // Selects a descendant of the nearest parent; an escape-mapped one becomes the nearest parent, with nothing selected.
        PsError Select(int fontNumber, out PsDictionary? font)
        {
            font = null;
            // A nested composite font's FontMatrix already holds those above it (see DeriveFont).
            (PsDictionary parent, PsMatrix parentMatrix) = parents[^1];
            PsError failed = Descendant(parent, fontNumber, out PsDictionary chosen);
            if (failed != PsError.None)
            {
                return failed;
            }

            if (FontTypeOf(chosen) != 0)
            {
                font = chosen;
                selectedMatrix = parentMatrix;
                return PsError.None;
            }

            PsMatrix matrix = FontMatrixOf(chosen);
            switch (FMapTypeOf(chosen))
            {
                case 7 or 8:
                    return PsError.InvalidFont;
                case 3 when shift || parents.Count >= MaxCompositeDepth:
                    return PsError.InvalidFont;
                case 3:
                    parents.Add((chosen, matrix));
                    return PsError.None;
                default:
                    font = chosen;
                    selectedMatrix = matrix;
                    return PsError.None;
            }
        }
    }

    /// <summary>The descendant a font number selects through Encoding and FDepVector; rangecheck past either's end.</summary>
    private PsError Descendant(PsDictionary font, int number, out PsDictionary descendant)
    {
        descendant = null!;
        if (Lookup(font, "FDepVector") is not { Type: PsType.Array or PsType.PackedArray } vector)
        {
            return PsError.InvalidFont;
        }

        PsObject entry;
        if (Lookup(font, "Encoding") is { Type: PsType.Array or PsType.PackedArray } encoding)
        {
            if ((uint)number >= (uint)encoding.Length)
            {
                return PsError.RangeCheck;
            }

            entry = encoding.ArraySpan[number];
        }
        else if (FMapTypeOf(font) == 9)
        {
            entry = PsObject.Integer(number);
        }
        else
        {
            return PsError.InvalidFont;
        }

        if (entry.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if ((uint)entry.IntegerValue >= (uint)vector.Length)
        {
            return PsError.RangeCheck;
        }

        PsObject chosen = vector.ArraySpan[entry.IntegerValue];
        if (chosen.Type != PsType.Dictionary)
        {
            return PsError.InvalidFont;
        }

        descendant = chosen.AsDictionary;
        return PsError.None;
    }

    /// <summary>
    /// One character through FMapType 2, 4, 5, 6 or 9. <paramref name="first"/> is the code a parent took from the string,
    /// which stands for the first byte this font would read; -1 when there is none.
    /// </summary>
    private PsError DecodeNonmodal(PsDictionary font, PsMatrix matrix, ReadOnlySpan<byte> text, ref int at, int first, int depth, int wmode, int above, List<Glyph> glyphs)
    {
        if (depth > MaxCompositeDepth)
        {
            return PsError.InvalidFont;
        }

        int number, rest, code;
        switch (FMapTypeOf(font))
        {
            case 2:
                if (!Byte(text, ref at, ref first, out number) || !Byte(text, ref at, ref first, out rest))
                {
                    return PsError.RangeCheck;
                }

                code = (number << 8) | rest;
                break;
            case 4:
                if (!Byte(text, ref at, ref first, out code))
                {
                    return PsError.RangeCheck;
                }

                (number, rest) = (code >> 7, code & 0x7F);
                break;
            case 5:
                if (!Byte(text, ref at, ref first, out int high) || !Byte(text, ref at, ref first, out int low))
                {
                    return PsError.RangeCheck;
                }

                code = (high << 8) | low;
                (number, rest) = (code >> 7, code & 0x7F);
                break;
            case 6:
                {
                    ReadOnlySpan<byte> subs = Lookup(font, "SubsVector") is { Type: PsType.String } sv ? sv.StringSpan : [];
                    int width = subs.Length > 0 ? subs[0] + 1 : 1;
                    if (width > 4)
                    {
                        return PsError.RangeCheck;
                    }

                    long value = 0;
                    for (int k = 0; k < width; k++)
                    {
                        if (!Byte(text, ref at, ref first, out int b))
                        {
                            return PsError.RangeCheck;
                        }

                        value = (value << 8) | (uint)b;
                    }

                    long left = value;
                    number = 0;
                    for (int k = 1; k + width <= subs.Length; k += width, number++)
                    {
                        long size = 0;
                        foreach (byte b in subs.Slice(k, width))
                        {
                            size = (size << 8) | b;
                        }

                        if (left < size)
                        {
                            break;
                        }

                        left -= size;
                    }

                    Charge(number / 8);
                    // A code or remainder past the integer range selects nothing.
                    if (value > int.MaxValue)
                    {
                        return PsError.RangeCheck;
                    }

                    (code, rest) = ((int)value, (int)left);
                    break;
                }

            case 9:
                return DecodeCMap(font, matrix, text, ref at, first, depth, wmode, glyphs);
            default:
                return PsError.InvalidFont;
        }

        PsError error = Descendant(font, number, out PsDictionary descendant);
        if (error != PsError.None)
        {
            return error;
        }

        code |= above;
        if (FontTypeOf(descendant) != 0)
        {
            AddGlyph(descendant, matrix, code, rest, wmode, glyphs);
            return PsError.None;
        }

        return DecodeNonmodal(descendant, FontMatrixOf(descendant), text, ref at, rest, depth + 1, wmode, number << 8, glyphs);
    }

    /// <summary>The next byte of a code: the parent's contribution once, then the string's.</summary>
    private static bool Byte(ReadOnlySpan<byte> text, ref int at, ref int first, out int value)
    {
        if (first >= 0)
        {
            value = first;
            first = -1;
            return true;
        }

        value = at < text.Length ? text[at] : 0;
        return at++ < text.Length;
    }

    /// <summary>One character through a CMap (PLRM 5.11.4, CMap Mapping): a CID, or a code or name for a base font.</summary>
    private PsError DecodeCMap(PsDictionary font, PsMatrix matrix, ReadOnlySpan<byte> text, ref int at, int first, int depth, int wmode, List<Glyph> glyphs)
    {
        if (CMapOf(font) is not { } cmap)
        {
            return PsError.InvalidFont;
        }

        int code, length;
        if (first >= 0)
        {
            Span<byte> joined = stackalloc byte[4];
            joined[0] = (byte)first;
            int more = Math.Min(3, text.Length - at);
            text.Slice(at, more).CopyTo(joined[1..]);
            (code, length) = cmap.Next(joined[..(more + 1)], 0);
            length = Math.Clamp(length, 1, more + 1);
            at += length - 1;
        }
        else
        {
            if (at >= text.Length)
            {
                return PsError.RangeCheck;
            }

            (code, length) = cmap.Next(text, at);
            length = Math.Clamp(length, 1, text.Length - at);
            at += length;
        }

        CMapSelectors? extra = Lookup(font, "CMap") is { Type: PsType.Dictionary } dict && cmapSelectors.TryGetValue(dict.AsDictionary, out CMapSelectors? found) ? found : null;
        CMapSelector selector = default;
        if (extra is not null)
        {
            Charge(extra.Cost / 8);
        }

        if (extra is null || !extra.TryGet(code, length, out selector))
        {
            if (cmap.ToCid(code, length) is { } cid)
            {
                selector = new CMapSelector(0, cid);
            }
            else if (extra is null || !extra.TryNotdef(code, length, out selector))
            {
                selector = default;
            }
        }

        PsError error = Descendant(font, selector.Font, out PsDictionary descendant);
        if (error == PsError.None && extra is { HasNotdef: true } && FontTypeOf(descendant) is 9 or 11
            && OutlineFace(descendant)?.TryGlyph(selector.Cid, out _) == false && extra.TryNotdef(code, length, out CMapSelector missing))
        {
            // The CIDFont has no such glyph, so the notdef mapping says which to show (PLRM 5.11.4, Handling Undefined Characters).
            selector = missing;
            error = Descendant(font, selector.Font, out descendant);
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (extra?.MatrixOf(selector.Font) is { } use)
        {
            matrix = use.Multiply(matrix);
        }

        if (FontTypeOf(descendant) == 0)
        {
            // The code is read by the descendant's mapping alone, with no more bytes of the string.
            if (selector.Code is not { Length: > 0 } codes || FMapTypeOf(descendant) is 3 or 7 or 8)
            {
                return PsError.InvalidFont;
            }

            int inner = 0;
            PsMatrix below = FontMatrixOf(descendant);
            return DecodeNonmodal(descendant, extra?.MatrixOf(selector.Font) is { } nested ? below.Multiply(nested) : below, codes, ref inner, -1, depth + 1, wmode, 0, glyphs);
        }

        if (selector.Name is { } name)
        {
            PsMatrix m = CidMatrix(descendant, FontMatrixOf(descendant)).Multiply(matrix);
            glyphs.Add(new Glyph(descendant, m, code, 0, wmode, true, null, name));
            return PsError.None;
        }

        bool unicode = cmap.Name is { } cmapName && (cmapName.Contains("UCS2", StringComparison.Ordinal) || cmapName.Contains("UTF16", StringComparison.Ordinal) || cmapName.Contains("UTF32", StringComparison.Ordinal));
        int select = selector.Code is { Length: > 0 } charCode ? charCode[^1] : selector.Cid;
        AddGlyph(descendant, matrix, code, select, wmode, glyphs, unicode ? CodeUnicode(code, cmap.Name!) : null);
        return PsError.None;
    }

    /// <summary>A glyph of a base font or CIDFont under composite fonts whose FontMatrix entries multiply to <paramref name="matrix"/>.</summary>
    private void AddGlyph(PsDictionary leaf, PsMatrix matrix, int code, int selector, int wmode, List<Glyph> glyphs, string? codeText = null)
    {
        // The root font's writing mode overrides its descendants' (5.10.2).
        PsMatrix m = CidMatrix(leaf, FontMatrixOf(leaf)).Multiply(matrix);
        glyphs.Add(new Glyph(leaf, m, code, selector, wmode, true, codeText));
    }
}
