namespace Egap.Pdf.PostScript;

/// <summary>
/// CIDFonts of type 4 (PLRM 5.11.3), whose glyphs are bitmaps the program loads with the operators of the BitmapFontInit
/// procset, as Windows drivers do for TrueType fonts at small sizes. A glyph is drawn like one of a Type 3 font: a stencil.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The greatest CID (PLRM Appendix B).</summary>
    private const int MaxCid = 65_535;

    private readonly Dictionary<int, BitmapFontGlyphs> bitmapFonts = [];
    private PsObject bitmapFontInitProcSet, bitmapGlyphProcedure;

    private sealed record BitmapGlyph(double[] Metrics, int Width, int Height, PsObject Bits, long Bytes);

    // The glyphs loaded into one font, and the save level of its dictionary: restoring past it drops them.
    private sealed class BitmapFontGlyphs(int saveLevel)
    {
        public int SaveLevel { get; } = saveLevel;

        public Dictionary<int, BitmapGlyph> Glyphs { get; } = [];
    }

    private PsObject BitmapFontInitProcSet()
    {
        if (bitmapFontInitProcSet.Type != PsType.Dictionary)
        {
            bitmapFontInitProcSet = MakeProcSet(
            [
                ("addglyph", static ip => ip.AddGlyph()),
                ("removeglyphs", static ip => ip.RemoveGlyphs()),
                ("removeall", static ip => ip.RemoveAllGlyphs()),
            ]);
        }

        return bitmapFontInitProcSet;
    }

    /// <summary>The font on top of the stack by its FID, which must be a CIDFont of type 4.</summary>
    private PsError BitmapFont(out int fid)
    {
        fid = 0;
        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary font = Peek().AsDictionary;
        if (Lookup(font, "CIDFontType") is not { Type: PsType.Integer, IntegerValue: 4 } || Lookup(font, "FID") is not { Type: PsType.FontId } id)
        {
            return PsError.InvalidFont;
        }

        fid = id.IntegerValue;
        return PsError.None;
    }

    /// <summary><c>addglyph</c> (PLRM 8.2): metrics bitmap cid cidfont.</summary>
    private PsError AddGlyph()
    {
        if (operandCount < 4)
        {
            return PsError.StackUnderflow;
        }

        PsError error = BitmapFont(out int fid);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject metrics = Peek(3), bits = Peek(2), cid = Peek(1);
        if (cid.Type != PsType.Integer || bits.Type != PsType.String || metrics.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (metrics.Access >= PsAccess.ExecuteOnly || bits.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (metrics.Length is not (6 or 10) || cid.IntegerValue is < 0 or > MaxCid)
        {
            return PsError.RangeCheck;
        }

        double[] numbers = new double[metrics.Length];
        for (int i = 0; i < numbers.Length; i++)
        {
            if (!metrics.ArraySpan[i].IsNumber)
            {
                return PsError.TypeCheck;
            }

            numbers[i] = metrics.ArraySpan[i].NumberValue;
        }

        // The box is in pixels, and the string holds its rows in whole bytes.
        double width = Math.Round(numbers[4] - numbers[2]), height = Math.Round(numbers[5] - numbers[3]);
        if (!(width >= 0 && height >= 0) || Math.Ceiling(width / 8) * height != bits.Length)
        {
            return PsError.RangeCheck;
        }

        if (!bitmapFonts.TryGetValue(fid, out BitmapFontGlyphs? font))
        {
            PsDictionary dictionary = Peek().AsDictionary;
            bitmapFonts[fid] = font = new BitmapFontGlyphs(dictionary.Global ? 0 : dictionary.SaveLevel);
        }

        // The copy is kept until it is replaced or removed, whatever restore does, so it counts as global VM.
        Charge(bits.Length / 64);
        long bytes = bits.Length + 32L + 256;
        bool replaced = font.Glyphs.Remove(cid.IntegerValue, out BitmapGlyph? old);
        Release(replaced ? old!.Bytes : 0);
        Allocate(bytes, global: true);
        PsObject copy = PsObject.String(new PsString(bits.StringSpan.ToArray(), global: true, 0), 0, bits.Length);
        font.Glyphs.Add(cid.IntegerValue, new BitmapGlyph(numbers, (int)width, (int)height, copy, bytes));
        if (replaced)
        {

            // Glyphs already shown keep the bitmap they had: the next ones go in a PDF font of their own.
            type3Faces.Remove(fid);
        }

        Pop(4);
        return PsError.None;
    }

    private PsError RemoveAllGlyphs()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = BitmapFont(out int fid);
        if (error != PsError.None)
        {
            return error;
        }

        DropBitmapFont(fid);
        Pop(1);
        return PsError.None;
    }

    private void DropBitmapFont(int fid)
    {
        if (bitmapFonts.Remove(fid, out BitmapFontGlyphs? font))
        {
            foreach (BitmapGlyph glyph in font.Glyphs.Values)
            {
                Release(glyph.Bytes);
            }

            type3Faces.Remove(fid);
        }
    }

    // The fonts whose dictionaries a restore drops, their glyphs with them.
    private void DropBitmapFonts(int saveLevel)
    {
        foreach ((int fid, BitmapFontGlyphs font) in bitmapFonts)
        {
            if (font.SaveLevel >= saveLevel)
            {
                DropBitmapFont(fid);
            }
        }
    }

    private PsError RemoveGlyphs()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsError error = BitmapFont(out int fid);
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek(1).Type != PsType.Integer || Peek(2).Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int first = Peek(2).IntegerValue, last = Peek(1).IntegerValue;
        if (first < 0 || last < first || last > MaxCid)
        {
            return PsError.RangeCheck;
        }

        if (bitmapFonts.TryGetValue(fid, out BitmapFontGlyphs? font))
        {
            Charge(last - first + 1);
            bool removed = false;
            for (int cid = first; cid <= last; cid++)
            {
                if (font.Glyphs.Remove(cid, out BitmapGlyph? old))
                {
                    Release(old.Bytes);
                    removed = true;
                }
            }

            if (removed)
            {
                type3Faces.Remove(fid);
            }
        }

        Pop(3);
        return PsError.None;
    }

    /// <summary>The procedure that draws a type 4 CIDFont's glyph, in place of a BuildGlyph entry.</summary>
    private PsObject BitmapGlyphProcedure()
    {
        if (bitmapGlyphProcedure.Type != PsType.Operator)
        {
            bitmapGlyphProcedure = PsObject.Operator(new PsOperator(Names.Get("addglyph"), static ip => ip.DrawBitmapGlyph()));
        }

        return bitmapGlyphProcedure;
    }

    private PsError DrawBitmapGlyph()
    {
        int cid = Peek().IntegerValue;
        int fid = Lookup(Peek(1).AsDictionary, "FID") is { Type: PsType.FontId } id ? id.IntegerValue : 0;
        Pop(2);

        // A glyph that was never loaded is CID 0's, and nothing without that either (PLRM 5.11.5).
        BitmapGlyph? glyph = null;
        if (bitmapFonts.TryGetValue(fid, out BitmapFontGlyphs? font) && !font.Glyphs.TryGetValue(cid, out glyph))
        {
            font.Glyphs.TryGetValue(0, out glyph);
        }

        double[] metrics = glyph?.Metrics ?? new double[6];
        if (!HasRoom(metrics.Length))
        {
            return PsError.StackOverflow;
        }

        foreach (double value in metrics)
        {
            Push(PsObject.Real(value));
        }

        PsError error = SetCacheDevice(metrics.Length);
        if (error != PsError.None || glyph is null || glyph.Width == 0 || glyph.Height == 0)
        {
            return error;
        }

        return Paint(
            new PsImage
            {
                Width = glyph.Width,
                Height = glyph.Height,
                Bits = 1,
                Matrix = new PsMatrix(1, 0, 0, 1, -metrics[2], -metrics[3]),
                Decode = [1, 0],
                Sources = [glyph.Bits],
            },
            0);
    }
}
