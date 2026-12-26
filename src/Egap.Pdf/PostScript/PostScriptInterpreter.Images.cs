namespace Egap.Pdf.PostScript;

/// <summary>
/// A sampled image as an image operator read it (PLRM 4.10): its size and sample format, what its samples mean, where it goes
/// and the sample data, rows padded to whole bytes and colour components interleaved.
/// </summary>
internal sealed class PsImage
{
    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Bits for each component: 1, 2, 4, 8, 12 or 16.</summary>
    public required int Bits { get; init; }

    /// <summary>The colour space of the samples; null for a stencil mask.</summary>
    public PsColorSpace? Space { get; init; }

    /// <summary>The Decode array, two numbers for each component; null for the space's usual one.</summary>
    public double[]? Decode { get; init; }

    /// <summary>User space to image space.</summary>
    public required PsMatrix Matrix { get; init; }

    public bool Interpolate { get; init; }

    /// <summary>The colour key of a type 4 image: the least and greatest sample masked out, for each component.</summary>
    public int[]? MaskColor { get; set; }

    /// <summary>Where the samples come from: one source, or one for each component.</summary>
    public PsObject[] Sources { get; init; } = [];

    /// <summary>The samples, <see cref="Rows"/> rows of them; the source can end before the image does.</summary>
    public byte[] Data { get; set; } = [];

    /// <summary>The rows the source gave.</summary>
    public int Rows { get; set; }

    /// <summary>The data as a JPEG, when the source is one that the PDF can hold as it is.</summary>
    public byte[]? Jpeg { get; set; }

    /// <summary>The mask of a type 3 image: a stencil over the same area.</summary>
    public PsImage? Mask { get; set; }

    /// <summary>Whether a stencil paints its 1 samples (else its 0 samples).</summary>
    public bool Polarity => Decode is { } d && d[0] > d[1];

    public int Components => Space?.Components ?? 1;

    /// <summary>The bytes of one row of samples with <paramref name="components"/> components.</summary>
    public long RowBytes(int components) => (((long)Width * Bits * components) + 7) / 8;
}

/// <summary>
/// The image operators (PLRM 4.10, 8.2): <c>image</c>, <c>imagemask</c> and <c>colorimage</c> with their operands or an image
/// dictionary of type 1, 3 (explicit mask) or 4 (colour key), and their data sources.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>Characters of text-encoded data an image leaves in its source before the end-of-data marker, which are dropped.</summary>
    private const int MaxLeftover = 64;

    private void InstallImageOperators()
    {
        Define("image", static ip => ip.ImageOperator(mask: false));
        Define("imagemask", static ip => ip.ImageOperator(mask: true));
        Define("colorimage", static ip => ip.ColorImage());
        Define("setcachelimit", static ip => ip.PopInteger(0, int.MaxValue));
    }

    /// <summary><c>image</c> and <c>imagemask</c>, in the five-operand form or with an image dictionary.</summary>
    private PsError ImageOperator(bool mask)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!mask && PaintsStencil)
        {
            // A glyph or pattern cell without a colour of its own (PLRM 4.8.1).
            return PsError.Undefined;
        }

        if (Peek().Type == PsType.Dictionary)
        {
            return ImageDictionary(mask);
        }

        if (operandCount < 5)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ImageOperands(1, mask, out int width, out int height, out int bits, out PsMatrix matrix);
        if (error == PsError.None)
        {
            error = CheckSource(Peek());
        }

        if (error != PsError.None)
        {
            return error;
        }

        return Paint(new PsImage
        {
            Width = width,
            Height = height,
            Bits = bits,
            Matrix = matrix,
            Space = mask ? null : PsColorSpace.Gray,
            Decode = mask && Peek(2).BooleanValue ? [1, 0] : null,
            Sources = [Peek()],
        }, 5);
    }

    /// <summary>The width, height, bits (or polarity) and matrix operands, the matrix <paramref name="at"/> operands down.</summary>
    private PsError ImageOperands(int at, bool mask, out int width, out int height, out int bits, out PsMatrix matrix)
    {
        width = height = bits = 0;
        PsError error = ReadMatrix(Peek(at), out matrix);
        if (error != PsError.None)
        {
            return error;
        }

        bits = 1;
        if ((mask ? Peek(at + 1).Type != PsType.Boolean : !IsWhole(Peek(at + 1), out bits)) || !IsWhole(Peek(at + 2), out height) || !IsWhole(Peek(at + 3), out width))
        {
            return PsError.TypeCheck;
        }

        // 16 bits are not in the PLRM's list, but Adobe's later interpreters take them, as PDF does.
        return width < 0 || height < 0 || bits is not (1 or 2 or 4 or 8 or 12 or 16) ? PsError.RangeCheck
            : matrix.Determinant == 0 ? PsError.UndefinedResult
            : PsError.None;
    }

    /// <summary>An integer, or a real without a fraction, as programs that work the size out leave it.</summary>
    private static bool IsWhole(in PsObject o, out int value)
    {
        value = 0;
        if (!o.IsNumber || o.NumberValue is not (>= int.MinValue and <= int.MaxValue) || o.NumberValue != Math.Floor(o.NumberValue))
        {
            return false;
        }

        value = (int)o.NumberValue;
        return true;
    }

    /// <summary><c>colorimage</c>: width height bits matrix source(s) multi ncomp.</summary>
    private PsError ColorImage()
    {
        if (operandCount < 7)
        {
            return PsError.StackUnderflow;
        }

        if (PaintsStencil)
        {
            return PsError.Undefined;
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

        int sources = Peek(1).BooleanValue ? components : 1;
        if (operandCount < 6 + sources)
        {
            return PsError.StackUnderflow;
        }

        PsObject[] data = new PsObject[sources];
        for (int i = 0; i < sources; i++)
        {
            data[i] = Peek(1 + sources - i);
        }

        PsError error = ImageOperands(2 + sources, mask: false, out int width, out int height, out int bits, out PsMatrix matrix);
        for (int i = 0; i < sources && error == PsError.None; i++)
        {
            error = CheckSource(data[i]);
        }

        if (error != PsError.None)
        {
            return error;
        }

        return Paint(new PsImage
        {
            Width = width,
            Height = height,
            Bits = bits,
            Matrix = matrix,
            Space = components == 1 ? PsColorSpace.Gray : components == 3 ? PsColorSpace.Rgb : PsColorSpace.Cmyk,
            Sources = data,
        }, 6 + sources);
    }

    /// <summary>The dictionary form (PLRM 4.10.5): ImageType 1, 3 (explicit mask) or 4 (colour key).</summary>
    private PsError ImageDictionary(bool mask)
    {
        PsDictionary d = Peek().AsDictionary;
        if (d.Access == PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        if (Lookup(d, "ImageType") is not { } type)
        {
            return PsError.Undefined;
        }

        if (type.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (!mask && graphics.ColorSpace.Family == PsColorFamily.Pattern)
        {
            return PsError.RangeCheck;
        }

        switch (type.IntegerValue)
        {
            case 1:
            case 4 when !mask:
                {
                    PsError error = ReadImage(d, mask, needSource: true, out PsImage? image);
                    if (error == PsError.None && type.IntegerValue == 4)
                    {
                        error = ReadMaskColor(d, image!);
                    }

                    return error != PsError.None ? error : Paint(image!, 1);
                }

            case 3 when !mask:
                return MaskedImage(d);
            default:
                return PsError.RangeCheck;
        }
    }

    /// <summary>A type 1 image dictionary, or the parts of a type 3 or 4 one that are the same.</summary>
    private PsError ReadImage(PsDictionary d, bool mask, bool needSource, out PsImage? image)
    {
        image = null;
        int width = 0, height = 0, bits = 1;
        bool multiple = false, interpolate = false;
        if (Lookup(d, "Width") is null || Lookup(d, "Height") is null || Lookup(d, "ImageMatrix") is not { } matrixObject
            || (Lookup(d, "BitsPerComponent") is null && !mask))
        {
            return PsError.Undefined;
        }

        // Decode is required, but a dictionary without it can only mean the usual one.
        PsError error = First(Optional(d, "Width", ref width, 0, int.MaxValue), Optional(d, "Height", ref height, 0, int.MaxValue),
            Optional(d, "BitsPerComponent", ref bits, 1, 16), Optional(d, "MultipleDataSources", ref multiple), Optional(d, "Interpolate", ref interpolate),
            ReadMatrix(matrixObject, out PsMatrix matrix));
        if (error != PsError.None)
        {
            return error;
        }

        if (bits is not (1 or 2 or 4 or 8 or 12 or 16) || (mask && needSource && bits != 1))
        {
            return PsError.RangeCheck;
        }

        if (matrix.Determinant == 0)
        {
            return PsError.UndefinedResult;
        }

        int components = mask ? 1 : graphics.ColorSpace.Components;
        double[]? decode = ReadNumbers(d, "Decode", components * 2, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject[] sources = [];
        if (needSource)
        {
            if (Lookup(d, "DataSource") is not { } source)
            {
                return PsError.Undefined;
            }

            if (multiple)
            {
                if (source.Type is not (PsType.Array or PsType.PackedArray))
                {
                    return PsError.TypeCheck;
                }

                if (source.Length != components)
                {
                    return PsError.RangeCheck;
                }

                sources = [.. source.ArraySpan];
            }
            else
            {
                sources = [source];
            }

            foreach (PsObject s in sources)
            {
                error = CheckSource(s);
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        image = new PsImage
        {
            Width = width,
            Height = height,
            Bits = bits,
            Matrix = matrix,
            Space = mask ? null : graphics.ColorSpace,
            Decode = decode,
            Interpolate = interpolate,
            Sources = sources,
        };
        return PsError.None;
    }

    /// <summary>The MaskColor entry of a type 4 image dictionary: a sample for each component, or a range of them.</summary>
    private PsError ReadMaskColor(PsDictionary d, PsImage image)
    {
        if (Lookup(d, "MaskColor") is not { } key)
        {
            return PsError.Undefined;
        }

        if (key.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        int n = image.Components;
        if (key.Length != n && key.Length != 2 * n)
        {
            return PsError.RangeCheck;
        }

        int[] ranges = new int[2 * n];
        bool empty = false;
        int most = (1 << image.Bits) - 1;
        for (int i = 0; i < ranges.Length; i++)
        {
            PsObject o = key.ArraySpan[key.Length == n ? i / 2 : i];
            if (o.Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            if (o.IntegerValue < 0 || o.IntegerValue > most)
            {
                return PsError.RangeCheck;
            }

            ranges[i] = o.IntegerValue;
            empty |= (i & 1) != 0 && ranges[i] < ranges[i - 1];
        }

        // A range that ends before it starts has no colour in it, so nothing is masked.
        image.MaskColor = empty ? null : ranges;
        return PsError.None;
    }

    /// <summary>A type 3 image dictionary (PLRM 4.10.6): an image and a mask, in one data source or two.</summary>
    private PsError MaskedImage(PsDictionary d)
    {
        int interleave = 0;
        if (Lookup(d, "DataDict") is not { } dataObject || Lookup(d, "MaskDict") is not { } maskObject || Lookup(d, "InterleaveType") is null)
        {
            return PsError.Undefined;
        }

        if (dataObject.Type != PsType.Dictionary || maskObject.Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary dataDictionary = dataObject.AsDictionary, maskDictionary = maskObject.AsDictionary;
        if (dataDictionary.Access == PsAccess.None || maskDictionary.Access == PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        int type = 1;
        PsError error = First(Optional(d, "InterleaveType", ref interleave, 1, 3), Optional(dataDictionary, "ImageType", ref type, 1, 1), Optional(maskDictionary, "ImageType", ref type, 1, 1));
        if (error == PsError.None)
        {
            // The three dictionaries must agree (PLRM 4.10.6): a mask within the image's data has none of its own.
            if (interleave != 3 && Lookup(maskDictionary, "DataSource") is not null)
            {
                return PsError.TypeCheck;
            }

            error = ReadImage(dataDictionary, mask: false, needSource: true, out PsImage? image);
            if (error == PsError.None)
            {
                error = ReadImage(maskDictionary, mask: true, needSource: interleave == 3, out PsImage? mask);
                if (error == PsError.None)
                {
                    return MaskedImage(image!, mask!, interleave);
                }
            }
        }

        return error;
    }

    private PsError MaskedImage(PsImage image, PsImage mask, int interleave)
    {
        // As in Paint, the data procedures see the stack without the dictionary.
        PsObject dictionary = Peek();
        Pop(1);
        int left = operandCount;
        bool outer = dataTakesOperands;
        dataTakesOperands = true;
        PsError error = ReadMasked(image, mask, interleave, out bool draw);
        dataTakesOperands = outer;
        if (error != PsError.None || quit)
        {
            if (operandCount == left)
            {
                Push(dictionary);
            }

            return error;
        }

        if (draw && image.Rows > 0)
        {
            image.Mask = mask;
            ((PostScriptPdfDevice)Device!).Image(this, graphics, image);
        }

        return PsError.None;
    }

    private PsError ReadMasked(PsImage image, PsImage mask, int interleave, out bool draw)
    {
        // A mask without pixels lets none of the image through, and PDF has no such mask.
        draw = Draws(image) && mask.Width > 0 && mask.Height > 0;
        PsError error;
        if (interleave == 3)
        {
            // The mask is as whole as the image is drawn: each is read to its own end, the mask first.
            error = ReadSamples(mask, draw);
            if (error == PsError.None && !quit)
            {
                error = ReadSamples(image, draw);
            }
        }
        else if (image.Sources.Length != 1)
        {
            return PsError.TypeCheck;
        }
        else if (interleave == 1)
        {
            if (mask.Width != image.Width || mask.Height != image.Height || mask.Bits != image.Bits)
            {
                return PsError.TypeCheck;
            }

            error = ReadSampleInterleaved(image, mask, draw);
        }
        else
        {
            int more = Math.Max(image.Height, mask.Height), less = Math.Min(image.Height, mask.Height);
            if (mask.Bits != 1 || (less == 0 ? more != 0 : more % less != 0))
            {
                return PsError.TypeCheck;
            }

            error = ReadRowInterleaved(image, mask, draw);
        }

        return error;
    }

    /// <summary>InterleaveType 1: a mask component before the colour components of each sample.</summary>
    private PsError ReadSampleInterleaved(PsImage image, PsImage mask, bool draw)
    {
        int n = image.Components, bits = image.Bits;
        long row = image.RowBytes(n + 1);
        if (row > 0 && image.Height > long.MaxValue / row)
        {
            return PsError.LimitCheck;
        }

        PsError error = ReadBytes(image.Sources, row * image.Height, draw, out byte[][] data);
        if (error != PsError.None || !draw || row == 0)
        {
            return error;
        }

        int rows = (int)Math.Min(image.Height, data[0].Length / row);
        long imageRow = image.RowBytes(n), maskRow = (image.Width + 7L) / 8;
        error = CheckRoom((imageRow + maskRow) * rows);
        if (error != PsError.None)
        {
            return error;
        }

        byte[] samples = new byte[imageRow * rows], stencil = new byte[maskRow * rows];
        for (int y = 0; y < rows; y++)
        {
            ReadOnlySpan<byte> from = data[0].AsSpan((int)(row * y), (int)row);
            Span<byte> to = samples.AsSpan((int)(imageRow * y), (int)imageRow), marks = stencil.AsSpan((int)(maskRow * y), (int)maskRow);
            long at = 0, put = 0;
            for (int x = 0; x < image.Width; x++)
            {
                // Any value but 0 counts as 1.
                if (PsSamples.Get(from, at++, bits) != 0)
                {
                    marks[x >> 3] |= (byte)(0x80 >> (x & 7));
                }

                for (int c = 0; c < n; c++)
                {
                    PsSamples.Put(to, put++, bits, PsSamples.Get(from, at++, bits));
                }
            }
        }

        Charge(samples.Length / 8);
        (image.Data, image.Rows, mask.Data, mask.Rows) = (samples, rows, stencil, rows);
        return PsError.None;
    }

    /// <summary>InterleaveType 2: rows of the mask before the rows of the image they cover.</summary>
    private PsError ReadRowInterleaved(PsImage image, PsImage mask, bool draw)
    {
        int blocks = Math.Min(image.Height, mask.Height);
        if (blocks == 0)
        {
            return PsError.None;
        }

        long imageRow = image.RowBytes(image.Components), maskRow = mask.RowBytes(1);
        int imageRows = image.Height / blocks, maskRows = mask.Height / blocks;
        Int128 size = (((Int128)imageRow * imageRows) + ((Int128)maskRow * maskRows)) * blocks;
        if (size > long.MaxValue)
        {
            return PsError.LimitCheck;
        }

        PsError error = ReadBytes(image.Sources, (long)size, draw, out byte[][] data);
        if (error != PsError.None || !draw)
        {
            return error;
        }

        long block = (imageRow * imageRows) + (maskRow * maskRows);
        int whole = block == 0 ? 0 : (int)(data[0].Length / block);
        error = CheckRoom(block * whole);
        if (error != PsError.None)
        {
            return error;
        }

        byte[] samples = new byte[imageRow * imageRows * whole], stencil = new byte[maskRow * maskRows * whole];
        for (int i = 0; i < whole; i++)
        {
            ReadOnlySpan<byte> from = data[0].AsSpan((int)(block * i), (int)block);
            int stencilBytes = (int)(maskRow * maskRows);
            from[..stencilBytes].CopyTo(stencil.AsSpan(stencilBytes * i));
            from[stencilBytes..].CopyTo(samples.AsSpan((from.Length - stencilBytes) * i));
        }

        (image.Data, image.Rows, mask.Data, mask.Rows) = (samples, imageRows * whole, stencil, maskRows * whole);
        return PsError.None;
    }

    /// <summary>Whether an image is drawn, or only its data read.</summary>
    private bool Draws(PsImage image)
    {
        // Colours have no place in a pattern's cell without its own.
        return Painting && charPathTarget is null && (image.Space is null || !paintsUncoloredCell) && Device is PostScriptPdfDevice && image.Width > 0 && image.Height > 0;
    }

    /// <summary>Reads a checked image's data, removes the operator's operands and draws it.</summary>
    private PsError Paint(PsImage image, int operands)
    {
        bool draw = Draws(image);
        PsError error = draw && image.Space is null ? PreparePattern(graphics) : PsError.None;
        if (error != PsError.None)
        {
            return error;
        }

        // The data procedures see the stack without the operands; an error gives them back when the procedures left it as it was.
        PsObject[] taken = this.operands[(operandCount - operands)..operandCount];
        Pop(operands);
        int left = operandCount;
        error = ReadSamplesUnheld(image, draw);
        if (error != PsError.None || quit)
        {
            for (int i = 0; i < taken.Length && operandCount == left + i; i++)
            {
                Push(taken[i]);
            }

            return error;
        }

        if (draw && image.Rows > 0)
        {
            ((PostScriptPdfDevice)Device!).Image(this, graphics, image);
        }

        return PsError.None;
    }

    // ----- data sources -----

    /// <summary>Reads an image's samples once the operator's operands are off the stack.</summary>
    private PsError ReadSamplesUnheld(PsImage image, bool keep)
    {
        bool outer = dataTakesOperands;
        dataTakesOperands = true;
        PsError error = ReadSamples(image, keep);
        dataTakesOperands = outer;
        return error;
    }

    private static PsError CheckSource(in PsObject source)
    {
        return source.Type switch
        {
            PsType.File => CheckReadFile(source, out _),
            PsType.String => source.Access >= PsAccess.ExecuteOnly ? PsError.InvalidAccess : PsError.None,
            _ => IsProcedure(source) ? PsError.None : PsError.TypeCheck,
        };
    }

    /// <summary>Fails when <paramref name="bytes"/> more could not be held for a while, in one array.</summary>
    public PsError CheckRoom(long bytes)
    {
        if ((ulong)bytes > (ulong)Math.Max(0, Math.Min(MemoryLeft, Array.MaxLength)))
        {
            return PsError.LimitCheck;
        }

        Charge(bytes / 256);
        return PsError.None;
    }

    /// <summary>Reads an image's samples (or only passes over them) into <see cref="PsImage.Data"/>.</summary>
    private PsError ReadSamples(PsImage image, bool keep)
    {
        int n = image.Components, perSource = image.Sources.Length > 1 ? 1 : n;
        // An Indexed space past 256 entries has no PDF form, so its samples are needed.
        if (keep && image is { Space.Cie: null, Bits: 8, Sources: [{ Type: PsType.File } only] } && image.Space is not { Family: PsColorFamily.Indexed, HighValue: > 255 } && TakeJpeg(image, only.AsFile))
        {
            return PsError.None;
        }

        long row = image.RowBytes(perSource);
        if (row > 0 && image.Height > long.MaxValue / row)
        {
            return PsError.LimitCheck;
        }

        PsError error = ReadBytes(image.Sources, row * image.Height, keep, out byte[][] data);
        if (error != PsError.None || !keep || row == 0)
        {
            return error;
        }

        int rows = image.Height;
        foreach (byte[] part in data)
        {
            rows = (int)Math.Min(rows, part.Length / row);
        }

        image.Rows = rows;
        if (data.Length == 1)
        {
            image.Data = data[0];
            return PsError.None;
        }

        // One source for each component: their samples are put side by side.
        long whole = image.RowBytes(n);
        long parts = 0;
        foreach (byte[] part in data)
        {
            parts += part.Length;
        }

        error = CheckRoom((whole * rows) + parts);
        if (error != PsError.None)
        {
            return error;
        }

        byte[] samples = new byte[whole * rows];
        for (int y = 0; y < rows; y++)
        {
            Span<byte> to = samples.AsSpan((int)(whole * y), (int)whole);
            for (int c = 0; c < n; c++)
            {
                ReadOnlySpan<byte> from = data[c].AsSpan((int)(row * y), (int)row);
                if (image.Bits == 8)
                {
                    for (int x = 0, at = c; x < from.Length; x++, at += n)
                    {
                        to[at] = from[x];
                    }
                }
                else
                {
                    for (int x = 0; x < image.Width; x++)
                    {
                        PsSamples.Put(to, ((long)x * n) + c, image.Bits, PsSamples.Get(from, x, image.Bits));
                    }
                }
            }
        }

        Charge(samples.Length / 16);
        image.Data = samples;
        return PsError.None;
    }

    /// <summary>Takes the JPEG of an unread DCTDecode filter as it is, when it is just the image the program describes.</summary>
    private static bool TakeJpeg(PsImage image, PsFile file)
    {
        if (file is not { Closed: false, Decoder: DctDecoder { Running: false } decoder, Position: 0, Offset: 0, Available: 0 })
        {
            return false;
        }

        if (decoder.Gather() is not { } jpeg
            || Images.ImageEncoder.JpegFrame(jpeg) is var (width, height, components) && (width != image.Width || height != image.Height || components != image.Components))
        {
            // Whatever was gathered is decoded by the ordinary read.
            return false;
        }

        image.Jpeg = jpeg;
        image.Rows = image.Height;
        decoder.Source.CheckEnd(MaxLeftover);
        file.Close();
        return true;
    }

    /// <summary>
    /// Reads up to <paramref name="need"/> bytes from each source (PLRM 4.10.2): a file is read on by just those bytes,
    /// procedures are called in turn until each has given them or one gives an empty string, a string is used again and again.
    /// </summary>
    private PsError ReadBytes(PsObject[] sources, long need, bool keep, out byte[][] data)
    {
        data = new byte[sources.Length][];
        Array.Fill(data, []);
        if (need == 0)
        {
            return PsError.None;
        }

        if (IsProcedure(sources[0]))
        {
            return CallSources(sources, need, keep, data);
        }

        // What the sources read so far hold, which counts against what the next may take.
        long held = 0;
        for (int i = 0; i < sources.Length; i++)
        {
            PsObject source = sources[i];
            ByteSink sink = new(this, need, keep) { Held = held };
            PsError error = PsError.None;
            if (source.Type == PsType.String)
            {
                // All the data is known before it is made, however short the string that is repeated.
                error = keep ? CheckRoom(Math.Min(need, long.MaxValue - held) + held) : PsError.None;
                if (error == PsError.None)
                {
                    Charge(need / 32);
                    if (keep && source.Length > 0)
                    {
                        error = sink.Repeat(source.StringSpan);
                    }
                }
            }
            else if (source.Type == PsType.File)
            {
                PsFile file = source.AsFile;
                while (error == PsError.None && sink.Length < need && (file.Available > 0 || file.Fill((int)Math.Min(need - sink.Length, 1 << 16))))
                {
                    int take = (int)Math.Min(need - sink.Length, file.Available);
                    error = sink.Add(file.Buffered[..take]);
                    file.Position += take;
                }

                if (error == PsError.None && file.Error != PsError.None)
                {
                    // Damaged data: what came before it is drawn, as the printed page would show.
                    if (sink.Length == 0)
                    {
                        error = file.Error;
                    }
                    else
                    {
                        Warn(PdfWarningCode.PostScriptFeatureIgnored, "image:damaged", "An image's data is damaged; only the part before the damage was drawn.");
                    }
                }

                file.CheckEnd(MaxLeftover);
            }
            else
            {
                error = PsError.TypeCheck;
            }

            if (error != PsError.None)
            {
                return error;
            }

            data[i] = sink.ToArray();
            held += data[i].Length;
        }

        return PsError.None;
    }

    private PsError CallSources(PsObject[] sources, long need, bool keep, byte[][] data)
    {
        ByteSink[] sinks = new ByteSink[sources.Length];
        for (int i = 0; i < sinks.Length; i++)
        {
            sinks[i] = new ByteSink(this, need, keep);
        }

        bool ended = false;
        while (!ended && sinks[^1].Length < need)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                if (!IsProcedure(sources[i]))
                {
                    return PsError.TypeCheck;
                }

                PsError error = CallForString(sources[i], out PsObject text);
                if (error != PsError.None || quit)
                {
                    return error;
                }

                ended |= text.Length == 0;
                if (sinks.Length > 1)
                {
                    sinks[i].Held = 0;
                    foreach (ByteSink sink in sinks)
                    {
                        sinks[i].Held += sink == sinks[i] ? 0 : sink.Capacity;
                    }
                }

                error = sinks[i].Add(text.StringSpan);
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        for (int i = 0; i < sinks.Length; i++)
        {
            data[i] = sinks[i].ToArray();
        }

        return PsError.None;
    }

    /// <summary>Gathers an image's bytes in an array that grows as they come, whatever size the image claims.</summary>
    private sealed class ByteSink(PostScriptInterpreter interpreter, long need, bool keep)
    {
        private byte[] bytes = [];

        public long Capacity => bytes.Length;

        /// <summary>What the image's other sources hold, which leaves less for this one.</summary>
        public long Held { get; set; }

        /// <summary>The bytes seen, up to those needed.</summary>
        public long Length { get; private set; }

        public PsError Add(ReadOnlySpan<byte> more)
        {
            int take = (int)Math.Min(need - Length, more.Length);
            interpreter.Charge(1 + (take / 64));
            if (keep)
            {
                long end = Length + take;
                if (end > bytes.Length)
                {
                    long capacity = Math.Min(need, Math.Max(end, Math.Max(4096, bytes.Length * 2L)));
                    if (capacity + bytes.Length + Held > interpreter.MemoryLeft || capacity > Array.MaxLength)
                    {
                        return PsError.LimitCheck;
                    }

                    Array.Resize(ref bytes, (int)capacity);
                }

                more[..take].CopyTo(bytes.AsSpan((int)Length));
            }

            Length += take;
            return PsError.None;
        }

        /// <summary>Fills everything needed with one string again and again; the caller has checked there is room.</summary>
        public PsError Repeat(ReadOnlySpan<byte> text)
        {
            bytes = new byte[need];
            int length = (int)Math.Min(need, text.Length);
            text[..length].CopyTo(bytes);
            while (length < bytes.Length)
            {
                // What is there is whole strings, so a copy of it goes on where it ends.
                int take = Math.Min(length, bytes.Length - length);
                bytes.AsSpan(0, take).CopyTo(bytes.AsSpan(length));
                length += take;
            }

            Length = need;
            return PsError.None;
        }

        public byte[] ToArray()
        {
            if (keep && bytes.Length != Length)
            {
                Array.Resize(ref bytes, (int)Length);
            }

            return bytes;
        }
    }

    // ----- CIE-based samples -----

    /// <summary>
    /// The colours of an image in a CIE-based space as 8-bit Lab samples relative to the space's white point: the decode
    /// procedures are run once for each value a sample can have, and the later stages from tables over their ranges.
    /// </summary>
    public byte[]? CieSamples(PsImage image)
    {
        PsColorSpace space = image.Space!;
        int n = space.Components, width = image.Width;
        long size = (long)width * image.Rows * 3;
        if (CheckRoom(size) != PsError.None)
        {
            return null;
        }

        byte[] lab = new byte[size];
        CieTables tables = new(this, space, image.Bits, image.Decode);
        Dictionary<uint, (byte L, byte A, byte B)>? seen = n <= 4 && image.Bits <= 8 ? [] : null;
        long row = image.RowBytes(n);
        Span<int> sample = stackalloc int[4];
        uint last = 0;
        (byte L, byte A, byte B) color = default;
        bool any = false;
        for (int y = 0; y < image.Rows; y++)
        {
            ReadOnlySpan<byte> from = image.Data.AsSpan((int)(row * y), (int)row);
            Span<byte> to = lab.AsSpan(y * width * 3, width * 3);
            long at = 0;
            for (int x = 0; x < width; x++)
            {
                uint key = 0;
                for (int c = 0; c < n; c++)
                {
                    sample[c] = PsSamples.Get(from, at++, image.Bits);
                    key = (key << 8) | (uint)(sample[c] & 0xFF);
                }

                if (seen is null || !any || key != last)
                {
                    if (seen is null || !seen.TryGetValue(key, out color))
                    {
                        color = tables.Lab(sample);
                        if (seen is { Count: < 1 << 16 })
                        {
                            seen[key] = color;
                        }
                    }

                    (last, any) = (key, true);
                }

                (to[x * 3], to[(x * 3) + 1], to[(x * 3) + 2]) = color;
            }

            Charge(width / 4);
        }

        return lab;
    }

    /// <summary>The stages of a CIE-based space (PLRM 4.8.3) as tables, for the samples of one image.</summary>
    private sealed class CieTables
    {
        private const int Steps = 1024;

        private readonly PsColorSpace space;
        private readonly PsCie cie;
        private readonly double[][] first;
        private readonly double[]?[] abc = new double[3][];
        private readonly double[]?[] lmn = new double[3][];

        public CieTables(PostScriptInterpreter ip, PsColorSpace space, int bits, double[]? decode)
        {
            this.space = space;
            cie = space.Cie!;
            int count = 1 << bits;
            bool table = space.Family is PsColorFamily.CIEBasedDEF or PsColorFamily.CIEBasedDEFG;

            // What each sample decodes to, through the first stage's procedure.
            PsObject[] procedures = space.Family == PsColorFamily.CIEBasedABC ? cie.DecodeAbc : cie.DecodeIn;
            first = new double[space.Components][];
            for (int c = 0; c < first.Length; c++)
            {
                double lo = decode?[2 * c] ?? 0, hi = decode?[(2 * c) + 1] ?? 1;
                double[] values = first[c] = new double[count];
                for (int i = 0; i < count; i++)
                {
                    double v = Math.Clamp(lo + (i * (hi - lo) / (count - 1)), cie.RangeIn[2 * c], cie.RangeIn[(2 * c) + 1]);
                    v = ip.Decode(procedures, c, v);
                    values[i] = table ? Math.Clamp(v, cie.RangeHijk[2 * c], cie.RangeHijk[(2 * c) + 1]) : v;
                }
            }

            for (int c = 0; c < 3; c++)
            {
                abc[c] = table ? Table(ip, cie.DecodeAbc, cie.RangeAbc, c) : null;
                lmn[c] = Table(ip, cie.DecodeLmn, cie.RangeLmn, c);
            }
        }

        private static double[]? Table(PostScriptInterpreter ip, PsObject[] procedures, double[] range, int c)
        {
            if (c >= procedures.Length || procedures[c].Length == 0)
            {
                return null;
            }

            double lo = range[2 * c], hi = range[(2 * c) + 1];
            double[] values = new double[Steps + 1];
            for (int i = 0; i <= Steps; i++)
            {
                values[i] = ip.Decode(procedures, c, lo + (i * (hi - lo) / Steps));
            }

            return values;
        }

        private static double Through(double[]? table, double[] range, int c, double value)
        {
            double lo = range[2 * c], hi = range[(2 * c) + 1];
            value = double.IsNaN(value) ? lo : Math.Clamp(value, lo, hi);
            if (table is null || hi <= lo)
            {
                return table is null ? value : table[0];
            }

            double at = (value - lo) / (hi - lo) * Steps;
            int i = Math.Min((int)at, Steps - 1);
            return table[i] + ((table[i + 1] - table[i]) * (at - i));
        }

        public (byte L, byte A, byte B) Lab(ReadOnlySpan<int> sample)
        {
            double l, m, n;
            double[] mx = cie.MatrixAbc;
            if (space.Family == PsColorFamily.CIEBasedA)
            {
                double v = first[0][sample[0]];
                (l, m, n) = (v * mx[0], v * mx[1], v * mx[2]);
            }
            else
            {
                double a, b, c;
                if (space.Family == PsColorFamily.CIEBasedABC)
                {
                    (a, b, c) = (first[0][sample[0]], first[1][sample[1]], first[2][sample[2]]);
                }
                else
                {
                    double[] hijk = new double[first.Length];
                    for (int i = 0; i < hijk.Length; i++)
                    {
                        hijk[i] = first[i][sample[i]];
                    }

                    double[] found = LookupTable(cie, hijk);
                    double[] range = cie.RangeAbc;
                    a = Through(abc[0], range, 0, range[0] + (found[0] * (range[1] - range[0])));
                    b = Through(abc[1], range, 1, range[2] + (found[1] * (range[3] - range[2])));
                    c = Through(abc[2], range, 2, range[4] + (found[2] * (range[5] - range[4])));
                }

                (l, m, n) = ((a * mx[0]) + (b * mx[3]) + (c * mx[6]), (a * mx[1]) + (b * mx[4]) + (c * mx[7]), (a * mx[2]) + (b * mx[5]) + (c * mx[8]));
            }

            l = Through(lmn[0], cie.RangeLmn, 0, l);
            m = Through(lmn[1], cie.RangeLmn, 1, m);
            n = Through(lmn[2], cie.RangeLmn, 2, n);
            double[] ml = cie.MatrixLmn;
            (double ls, double @as, double bs) = XyzToLab(
                (l * ml[0]) + (m * ml[3]) + (n * ml[6]), (l * ml[1]) + (m * ml[4]) + (n * ml[7]), (l * ml[2]) + (m * ml[5]) + (n * ml[8]), cie.WhitePoint);
            return (PsSamples.LabByte(ls, 0, 100), PsSamples.LabByte(@as, -128, 127), PsSamples.LabByte(bs, -128, 127));
        }
    }
}

/// <summary>Reads and writes samples of 1 to 16 bits, the high bit first.</summary>
internal static class PsSamples
{
    public static int Get(ReadOnlySpan<byte> row, long index, int bits)
    {
        if (bits == 8)
        {
            return row[(int)index];
        }

        long bit = index * bits;
        int at = (int)(bit >> 3), from = (int)(bit & 7);
        if (bits < 8)
        {
            return (row[at] >> (8 - from - bits)) & ((1 << bits) - 1);
        }

        if (bits == 16)
        {
            return (row[at] << 8) | row[at + 1];
        }

        return from == 0 ? (row[at] << 4) | (row[at + 1] >> 4) : ((row[at] & 0xF) << 8) | row[at + 1];
    }

    /// <summary>Writes a sample into a row that starts as zeros.</summary>
    public static void Put(Span<byte> row, long index, int bits, int value)
    {
        if (bits == 8)
        {
            row[(int)index] = (byte)value;
            return;
        }

        long bit = index * bits;
        int at = (int)(bit >> 3), from = (int)(bit & 7);
        if (bits < 8)
        {
            row[at] |= (byte)(value << (8 - from - bits));
        }
        else if (bits == 16)
        {
            row[at] = (byte)(value >> 8);
            row[at + 1] = (byte)value;
        }
        else if (from == 0)
        {
            row[at] = (byte)(value >> 4);
            row[at + 1] |= (byte)(value << 4);
        }
        else
        {
            row[at] |= (byte)(value >> 8);
            row[at + 1] = (byte)value;
        }
    }

    /// <summary>A Lab component as a byte over its range.</summary>
    public static byte LabByte(double value, double lo, double hi)
    {
        return double.IsFinite(value) ? (byte)Math.Round(Math.Clamp((value - lo) / (hi - lo), 0, 1) * 255) : (byte)0;
    }
}
