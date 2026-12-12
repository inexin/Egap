namespace Egap.Pdf.PostScript;

/// <summary>
/// Image, pattern and glyph-cache operators until images and fonts are drawn (PLRM 4.10, 4.9, 5.7): the operands are
/// checked and the sample data is read from its source to its end, as the operator would read it, so the program goes on
/// past the data; nothing is painted, with a warning. Patterns are kept as dictionaries; painting with one warns.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    private void InstallImageStubOperators()
    {
        Define("image", static ip => ip.ImageOperator(mask: false, colorComponents: 0));
        Define("imagemask", static ip => ip.ImageMaskOperator());
        Define("colorimage", static ip => ip.ColorImage());
        Define("makepattern", static ip => ip.MakePattern());
        Define("setpattern", static ip => ip.SetPattern());
        Define("shfill", static ip =>
        {
            if (ip.operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            if (ip.Peek().Type != PsType.Dictionary)
            {
                return PsError.TypeCheck;
            }

            ip.Pop(1);
            if (ip.Painting)
            {
                ip.Warn(PdfWarningCode.PostScriptFeatureIgnored, "shading", "The program paints shadings, which are not supported yet; they were left out.");
            }

            return PsError.None;
        });
        Define("execform", static ip => ip.ExecForm());
        Define("setcachelimit", static ip => ip.PopInteger(0, int.MaxValue));
    }

    private PsError PopNumbers(int count)
    {
        if (operandCount < count)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < count; i++)
        {
            if (!Peek(i).IsNumber)
            {
                return PsError.TypeCheck;
            }
        }

        Pop(count);
        return PsError.None;
    }

    /// <summary><c>image</c> and <c>imagemask</c>, in the five-operand form or with an image dictionary.</summary>
    private PsError ImageOperator(bool mask, int colorComponents)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type == PsType.Dictionary)
        {
            return ImageDictionary(mask);
        }

        if (operandCount < 5)
        {
            return PsError.StackUnderflow;
        }

        PsObject source = Peek();
        PsError error = ReadMatrix(Peek(1), out _);
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek(2).Type != (mask ? PsType.Boolean : PsType.Integer) || Peek(3).Type != PsType.Integer || Peek(4).Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int bits = mask ? 1 : Peek(2).IntegerValue;
        int width = Peek(4).IntegerValue, height = Peek(3).IntegerValue;
        if (width < 0 || height < 0 || bits is not (1 or 2 or 4 or 8 or 12))
        {
            return PsError.RangeCheck;
        }

        int components = mask ? 1 : Math.Max(colorComponents, 1);
        error = ConsumeImageData([source], width, height, bits, components);
        if (error == PsError.None)
        {
            Pop(5);
            WarnImage();
        }

        return error;
    }

    /// <summary><c>colorimage</c>: width height bits matrix source(s) multi ncomp.</summary>
    private PsError ColorImage()
    {
        if (operandCount < 7)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer || Peek(1).Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        int components = Peek().IntegerValue;
        if (components is not (1 or 3 or 4))
        {
            return PsError.RangeCheck;
        }

        bool multiple = Peek(1).BooleanValue;
        int sources = multiple ? components : 1;
        if (operandCount < 6 + sources)
        {
            return PsError.StackUnderflow;
        }

        PsObject[] data = new PsObject[sources];
        for (int i = 0; i < sources; i++)
        {
            data[i] = Peek(1 + sources - i);
        }

        int at = 2 + sources;
        PsError error = ReadMatrix(Peek(at), out _);
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek(at + 1).Type != PsType.Integer || Peek(at + 2).Type != PsType.Integer || Peek(at + 3).Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int bits = Peek(at + 1).IntegerValue, height = Peek(at + 2).IntegerValue, width = Peek(at + 3).IntegerValue;
        if (width < 0 || height < 0 || bits is not (1 or 2 or 4 or 8 or 12))
        {
            return PsError.RangeCheck;
        }

        error = ConsumeImageData(data, width, height, bits, multiple ? 1 : components);
        if (error == PsError.None)
        {
            Pop(at + 4);
            WarnImage();
        }

        return error;
    }

    /// <summary>The dictionary form (PLRM 4.10.5): ImageType 1 to 4 with Width, Height, BitsPerComponent and DataSource.</summary>
    private PsError ImageDictionary(bool mask)
    {
        PsDictionary d = Peek().AsDictionary;
        if (d.Access == PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        PsDictionary image = d;
        if (Lookup(d, "ImageType") is { Type: PsType.Integer } type && type.IntegerValue == 3 && Lookup(d, "DataDict") is { Type: PsType.Dictionary } dataDict)
        {
            // Type 3 (masked) images: the mask and the image each read their data.
            if (Lookup(d, "MaskDict") is { Type: PsType.Dictionary } maskDict && Lookup(d, "InterleaveType") is { Type: PsType.Integer } interleave && interleave.IntegerValue == 3)
            {
                PsError maskError = ConsumeDictionaryData(maskDict.AsDictionary, true);
                if (maskError != PsError.None)
                {
                    return maskError;
                }
            }

            image = dataDict.AsDictionary;
        }

        PsError error = ConsumeDictionaryData(image, mask);
        if (error == PsError.None)
        {
            Pop(1);
            WarnImage();
        }

        return error;
    }

    private PsError ConsumeDictionaryData(PsDictionary d, bool mask)
    {
        if (Lookup(d, "Width") is not { Type: PsType.Integer } w || Lookup(d, "Height") is not { Type: PsType.Integer } h
            || Lookup(d, "BitsPerComponent") is not { Type: PsType.Integer } b || Lookup(d, "DataSource") is not { } source
            || Lookup(d, "ImageMatrix") is not { } matrix)
        {
            return PsError.TypeCheck;
        }

        PsError error = ReadMatrix(matrix, out _);
        if (error != PsError.None)
        {
            return error;
        }

        int width = w.IntegerValue, height = h.IntegerValue, bits = b.IntegerValue;
        if (width < 0 || height < 0 || bits is not (1 or 2 or 4 or 8 or 12 or 16))
        {
            return PsError.RangeCheck;
        }

        int components = mask ? 1 : Math.Max(graphics.ColorSpace.Components, 1);
        bool multiple = Lookup(d, "MultipleDataSources") is { Type: PsType.Boolean } m && m.BooleanValue;
        if (multiple)
        {
            if (source.Type is not (PsType.Array or PsType.PackedArray) || source.Length != components)
            {
                return PsError.RangeCheck;
            }

            return ConsumeImageData([.. source.ArraySpan], width, height, bits, 1);
        }

        return ConsumeImageData([source], width, height, bits, components);
    }

    private PsObject? Lookup(PsDictionary d, string key)
    {
        return d.Entries.TryGetValue(NameObject(key), out PsObject value) ? value : null;
    }

    /// <summary>
    /// Reads an image's samples from each source: a file is read on by the bytes the image needs, a procedure is called until
    /// it has given them or returns an empty string, a string is read once. Each source gives
    /// <c>ceiling(width × bits × components / 8) × height</c> bytes.
    /// </summary>
    private PsError ConsumeImageData(PsObject[] sources, int width, int height, int bits, int components, List<byte>? collect = null)
    {
        long row = (((long)width * bits * components) + 7) / 8;
        long need = height > 0 && row > long.MaxValue / height ? long.MaxValue : row * height;
        Charge(need / 64);
        foreach (PsObject source in sources)
        {
            if (source.Type == PsType.File)
            {
                PsError error = CheckReadFile(source, out PsFile file);
                if (error != PsError.None)
                {
                    return error;
                }

                int take = (int)Math.Min(need, file.Available);
                collect?.AddRange(file.Data.Span.Slice(file.Position, take));
                file.Position += take;
            }
            else if (IsProcedure(source))
            {
                long have = 0;
                while (have < need)
                {
                    PsError error = Call(source);
                    if (error != PsError.None)
                    {
                        return error;
                    }

                    if (operandCount < 1 || Peek().Type != PsType.String)
                    {
                        return PsError.TypeCheck;
                    }

                    int length = Peek().Length;
                    if (collect is not null && collect.Count < need)
                    {
                        collect.AddRange(Peek().StringSpan[..(int)Math.Min(length, need - collect.Count)]);
                    }

                    Pop(1);
                    if (length == 0)
                    {
                        break;
                    }

                    have += length;
                }
            }
            else if (source.Type != PsType.String)
            {
                return PsError.TypeCheck;
            }
            else if (collect is not null)
            {
                ReadOnlySpan<byte> bytes = source.StringSpan;
                collect.AddRange(bytes[..(int)Math.Min(bytes.Length, need)]);
            }
        }

        return PsError.None;
    }

    private void WarnImage()
    {
        if (Painting)
        {
            Warn(PdfWarningCode.PostScriptFeatureIgnored, "image", "The program draws images, which are not supported yet; they were left out.");
        }
    }

    /// <summary><c>makepattern</c> (PLRM 8.2): a read-only copy of the pattern dictionary with an Implementation entry.</summary>
    private PsError MakePattern()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(), out _);
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek(1).Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary source = Peek(1).AsDictionary;
        if (Lookup(source, "PatternType") is not { Type: PsType.Integer } type)
        {
            return PsError.TypeCheck;
        }

        if (type.IntegerValue is not (1 or 2))
        {
            return PsError.RangeCheck;
        }

        PsObject copy = NewDictionary(source.Count + 1);
        foreach (KeyValuePair<PsObject, PsObject> entry in source.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        copy.AsDictionary.Entries[NameObject("Implementation")] = PsObject.Null;
        copy.AsDictionary.Access = PsAccess.ReadOnly;
        Pop(2);
        Push(copy);
        return PsError.None;
    }

    /// <summary>
    /// <c>setpattern</c> (PLRM 8.2): a coloured pattern sets the Pattern space and the pattern; an uncoloured one takes its
    /// colour components below it, in the current space as the underlying space.
    /// </summary>
    private PsError SetPattern()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        bool uncoloured = Lookup(Peek().AsDictionary, "PaintType") is { Type: PsType.Integer } paint && paint.IntegerValue == 2;
        PsObject pattern = Peek();
        PsObject space = uncoloured
            ? MakeArray([NameObject("Pattern"), graphics.ColorSpace.Source ?? NameObject(graphics.ColorSpace.Family.ToString())])
            : NameObject("Pattern");
        Pop(1);
        Push(space);
        PsError error = Call(SystemOperator("setcolorspace"));
        if (error != PsError.None)
        {
            return error;
        }

        Push(pattern);
        return Call(SystemOperator("setcolor"));
    }

    /// <summary>
    /// <c>execform</c> (PLRM 4.7, 8.2): the form's PaintProc is run each time, with the form dictionary on the stack, in a
    /// saved graphics state whose CTM is concatenated with the form's Matrix and whose clip is its BBox.
    /// </summary>
    private PsError ExecForm()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsObject form = Peek();
        PsDictionary d = form.AsDictionary;
        if (Lookup(d, "FormType") is not { Type: PsType.Integer } formType || Lookup(d, "BBox") is not { } box
            || Lookup(d, "Matrix") is not { } matrix || Lookup(d, "PaintProc") is not { } paint)
        {
            return PsError.TypeCheck;
        }

        if (formType.IntegerValue != 1)
        {
            return PsError.RangeCheck;
        }

        PsError error = ReadMatrix(matrix, out PsMatrix m);
        if (error != PsError.None)
        {
            return error;
        }

        if (box.Type is not (PsType.Array or PsType.PackedArray) || box.Length != 4 || !IsProcedure(paint))
        {
            return PsError.TypeCheck;
        }

        Span<double> b = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            if (!box.ArraySpan[i].IsNumber)
            {
                return PsError.TypeCheck;
            }

            b[i] = box.ArraySpan[i].NumberValue;
        }

        Pop(1);
        error = Call(SystemOperator("gsave"));
        if (error != PsError.None)
        {
            return error;
        }

        graphics.Matrix = m.Multiply(graphics.Matrix);
        Push(PsObject.Real(Math.Min(b[0], b[2])));
        Push(PsObject.Real(Math.Min(b[1], b[3])));
        Push(PsObject.Real(Math.Abs(b[2] - b[0])));
        Push(PsObject.Real(Math.Abs(b[3] - b[1])));
        error = Call(SystemOperator("rectclip"));
        if (error == PsError.None)
        {
            NewPath();
            Push(form);
            error = Call(paint);
        }

        PsError restore = Call(SystemOperator("grestore"));
        return error != PsError.None ? error : restore;
    }
}
