namespace Egap.Pdf.PostScript;

/// <summary>
/// Font and text operators until fonts are read (PLRM 5.1-5.3): fonts are dictionaries with the entries programs look at,
/// so prologs that find, scale, re-encode and define fonts run on; text is measured at half an em a character and not drawn,
/// with a warning. The current point still moves as <c>show</c> moves it, so the drawing after text lands where it should.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The width a character is taken to have, in font units of a 1000-unit em, until glyph widths are read.</summary>
    private const double StubAdvance = 500;

    private static readonly string[] DigitNames = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>The stand-in fonts <c>findfont</c> made, by name, so a name finds the same font each time.</summary>
    private readonly Dictionary<PsObject, PsObject> standInFonts = new(PsKeyComparer.Instance);

    private PsObject standardEncoding;

    private int nextFontId;

    private void InstallTextStubOperators()
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsObject[] names = new PsObject[256];
        Array.Fill(names, NameObject(".notdef"));
        for (int c = 32; c < 127; c++)
        {
            names[c] = NameObject(c switch
            {
                ' ' => "space",
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' => ((char)c).ToString(),
                >= '0' and <= '9' => DigitNames[c - '0'],
                _ => "c" + c.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        standardEncoding = MakeArray(names).WithAccess(PsAccess.ReadOnly);
        PsObject fontDirectory = NewDictionary(64);
        GlobalAllocation = global;
        DefineValue("StandardEncoding", standardEncoding);
        DefineValue("ISOLatin1Encoding", standardEncoding);
        DefineValue("FontDirectory", fontDirectory);
        DefineValue("GlobalFontDirectory", fontDirectory);
        DefineValue("SharedFontDirectory", fontDirectory);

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
        Define("rootfont", static ip => ip.PushChecked(ip.CurrentFontObject()));
        Define("selectfont", static ip => ip.SelectFont());
        Define("findencoding", static ip =>
        {
            if (ip.operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            ip.Peek() = ip.standardEncoding;
            return PsError.None;
        });
        Define("show", static ip => ip.Show(0, false));
        Define("ashow", static ip => ip.Show(2, false));
        Define("widthshow", static ip => ip.Show(3, false));
        Define("awidthshow", static ip => ip.Show(5, false));
        Define("kshow", static ip => ip.Show(1, true));
        Define("cshow", static ip => ip.Show(1, true));
        Define("xshow", static ip => ip.Show(-1, false));
        Define("yshow", static ip => ip.Show(-1, false));
        Define("xyshow", static ip => ip.Show(-1, false));
        Define("glyphshow", static ip => ip.GlyphShow());
        Define("stringwidth", static ip => ip.StringWidth());
    }

    /// <summary>A font dictionary for a name: one the program defined, else a stand-in with a 1000-unit em.</summary>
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

        if (DefinedInstance("Font", key, out PsObject font) || standInFonts.TryGetValue(Key(key), out font))
        {
            Peek() = font;
            return PsError.None;
        }

        Warn(PdfWarningCode.PostScriptFeatureIgnored, "text", "The program draws text, which is not supported yet; it was left out.");
        PsObject made = NewDictionary(12);
        PsDictionary d = made.AsDictionary;
        d.Entries[NameObject("FontName")] = key;
        d.Entries[NameObject("FontType")] = PsObject.Integer(1);
        d.Entries[NameObject("PaintType")] = PsObject.Integer(0);
        d.Entries[NameObject("FontMatrix")] = MakeNumbers(0.001, 0, 0, 0.001, 0, 0);
        d.Entries[NameObject("FontBBox")] = MakeNumbers(0, -250, 1000, 750);
        d.Entries[NameObject("Encoding")] = standardEncoding;
        PsObject charStrings = NewDictionary(1);
        charStrings.AsDictionary.Entries[NameObject(".notdef")] = PsObject.Integer(0);
        charStrings.AsDictionary.Access = PsAccess.ReadOnly;
        d.Entries[NameObject("CharStrings")] = charStrings;
        d.Entries[NameObject("FID")] = PsObject.Integer(++nextFontId);
        made.AsDictionary.Access = PsAccess.ReadOnly;
        standInFonts[Key(key)] = made;
        Peek() = made;
        return PsError.None;
    }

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

    /// <summary>Adds the FID entry a font gets when it is defined, unless it has one.</summary>
    private PsError AddFontId(PsDictionary font)
    {
        PsObject fid = NameObject("FID");
        if (font.Entries.ContainsKey(fid))
        {
            return PsError.None;
        }

        if (font.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        BeforeWrite(font);
        font.Entries[fid] = PsObject.Integer(++nextFontId);
        return PsError.None;
    }

    /// <summary><c>scalefont</c> and <c>makefont</c>: a copy of the font with its FontMatrix scaled or transformed.</summary>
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
        PsMatrix fontMatrix = new(0.001, 0, 0, 0.001, 0, 0);
        if (source.Entries.TryGetValue(NameObject("FontMatrix"), out PsObject m) && ReadMatrix(m, out PsMatrix read) == PsError.None)
        {
            fontMatrix = read;
        }

        PsMatrix result = fontMatrix.Multiply(by);
        PsObject copy = NewDictionary(source.Count + 2);
        foreach (KeyValuePair<PsObject, PsObject> entry in source.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        copy.AsDictionary.Entries[NameObject("FontMatrix")] = MakeNumbers(result.A, result.B, result.C, result.D, result.E, result.F);
        Pop(2);
        Push(copy);
        return PsError.None;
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

        graphics.Font = Peek();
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
        Pop(1);
        PsError error = FindFont();
        if (error == PsError.None)
        {
            Push(size);
            error = TransformFont(size.IsNumber);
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

    /// <summary>
    /// The <c>show</c> family: checks the operands as the operator would (<paramref name="extra"/> operands below the string, or
    /// -1 for a string and a number array or string above it; <paramref name="procedure"/> for kshow and cshow, whose
    /// procedure is below the string), moves the current point past the text and draws nothing.
    /// </summary>
    private PsError Show(int extra, bool procedure)
    {
        int needed = extra < 0 ? 2 : extra + 1;
        if (operandCount < needed)
        {
            return PsError.StackUnderflow;
        }

        PsObject text = extra < 0 ? Peek(1) : Peek();
        if (text.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (extra < 0 && Peek().Type is not (PsType.Array or PsType.PackedArray or PsType.String))
        {
            return PsError.TypeCheck;
        }

        if (procedure && Peek(1).Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        for (int i = 1; i <= extra && !procedure; i++)
        {
            bool isChar = extra is 3 or 5 && i == (extra == 3 ? 1 : 3);
            if (!(isChar ? Peek(i).Type == PsType.Integer : Peek(i).IsNumber))
            {
                return PsError.TypeCheck;
            }
        }

        if (!graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        if (graphics.Font.Type != PsType.Dictionary)
        {
            return PsError.InvalidFont;
        }

        Warn(PdfWarningCode.PostScriptFeatureIgnored, "text", "The program draws text, which is not supported yet; it was left out.");
        (double wx, double wy) = Advance(text.Length);
        if (extra == 2 || extra == 5)
        {
            // ashow and awidthshow: ax ay are added to every character.
            wx += Peek(2).NumberValue * text.Length;
            wy += Peek(1).NumberValue * text.Length;
        }

        (double dx, double dy) = graphics.Matrix.TransformDistance(wx, wy);
        double x = graphics.Path.CurrentX + dx, y = graphics.Path.CurrentY + dy;
        Pop(needed);
        if (FitsReal(x) && FitsReal(y))
        {
            graphics.WritablePath().MoveTo(x, y);
        }

        return PsError.None;
    }

    private PsError GlyphShow()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type is not (PsType.Name or PsType.String))
        {
            return PsError.TypeCheck;
        }

        if (!graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        Pop(1);
        Push(MakeString(" "));
        return Show(0, false);
    }

    private PsError StringWidth()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (graphics.Font.Type != PsType.Dictionary)
        {
            return PsError.InvalidFont;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        (double wx, double wy) = Advance(Peek().Length);
        Pop(1);
        Push(PsObject.Real(wx));
        Push(PsObject.Real(wy));
        return PsError.None;
    }

    /// <summary>The stand-in advance of <paramref name="count"/> characters in user space, through the font's matrix.</summary>
    private (double X, double Y) Advance(int count)
    {
        PsMatrix fontMatrix = new(0.001, 0, 0, 0.001, 0, 0);
        if (graphics.Font.Type == PsType.Dictionary
            && graphics.Font.AsDictionary.Entries.TryGetValue(NameObject("FontMatrix"), out PsObject m)
            && ReadMatrix(m, out PsMatrix read) == PsError.None)
        {
            fontMatrix = read;
        }

        return fontMatrix.TransformDistance(StubAdvance * count, 0);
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
