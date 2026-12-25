using System.Buffers.Binary;

using Egap.Pdf.Images;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// A shading dictionary (PLRM 4.9.3), read and checked: what its types share, the geometry of types 1 to 3, and the data of
/// the meshes (types 4 to 7) in whole bytes, as a PDF shading holds it.
/// </summary>
internal sealed class PsShading
{
    /// <summary>The ShadingType, 1 to 7.</summary>
    public required int Type { get; init; }

    /// <summary>The space of its colours: the base space when the program gave an Indexed one.</summary>
    public required PsColorSpace Space { get; init; }

    /// <summary>The background in the components PDF takes, or null.</summary>
    public double[]? Background { get; init; }

    public double[]? Box { get; init; }

    public bool AntiAlias { get; init; }

    public double[]? Domain { get; init; }

    public double[]? Matrix { get; init; }

    public double[]? Coordinates { get; init; }

    public bool[]? Extend { get; init; }

    /// <summary>The colour function or functions, not yet in a document.</summary>
    public PsFunction? Function { get; init; }

    public PsMesh? Mesh { get; init; }

    /// <summary>The dictionary it was read from.</summary>
    public required PsDictionary Source { get; init; }

    /// <summary>For a CIE-based space: the transfer functions its colours, then read as Lab, are put through.</summary>
    public PsTransfer? Transfer { get; init; }
}

/// <summary>
/// A function of a shading: its PDF dictionary or stream, with the functions it stitches together; or, without a value, one
/// function for each colour component.
/// </summary>
internal sealed record PsFunction(PdfObject? Value, PsFunction[]? Parts = null)
{
    /// <summary>The bytes its streams hold.</summary>
    public long Size => (Value as PdfStream)?.EncodedLength ?? Parts?.Sum(p => p.Size + 128) ?? 0;

    /// <summary>The PDF object, its streams added to <paramref name="document"/>, as streams are always indirect objects.</summary>
    public PdfObject ToPdf(PdfDocument document)
    {
        PdfArray? parts = Parts is null ? null : new PdfArray(Parts.Select(p => p.ToPdf(document)));
        switch (Value)
        {
            case null:
                return parts!;
            case PdfStream stream:
                return document.Objects.Add(stream);
            default:
                PdfDictionary copy = ((PdfDictionary)Value).Clone();
                if (parts is not null)
                {
                    copy["Functions"] = parts;
                }

                return copy;
        }
    }
}

/// <summary>The data of a mesh: flags of 8 bits, coordinates and colour components of whole bytes.</summary>
internal sealed record PsMesh(byte[] Data, int CoordinateBits, int ComponentBits, double[] Decode, int VerticesPerRow);

/// <summary>Reads shading and function dictionaries (PLRM 4.9.3, 3.10.1) for <c>shfill</c> and shading patterns.</summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>Samples over a function's domain when its colours must be turned into Lab.</summary>
    private const int ColorSamples = 512;

    /// <summary>The same for each axis of a two-input function.</summary>
    private const int ColorGrid = 64;

    private PsError ReadShading(PsDictionary d, out PsShading? shading)
    {
        shadingTransfer = PostScriptPdfDevice.TransferOf(this, graphics);
        shading = null;
        if (d.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        int type = 0;
        PsError error = Required(d, "ShadingType", ref type, 1, 7);
        if (error != PsError.None)
        {
            return error;
        }

        if (Lookup(d, "ColorSpace") is not { } spaceObject)
        {
            return PsError.Undefined;
        }

        error = ParseColorSpace(spaceObject, 0, out PsColorSpace? space);
        if (error != PsError.None)
        {
            return error;
        }

        if (space!.Family == PsColorFamily.Pattern)
        {
            return PsError.RangeCheck;
        }

        bool antiAlias = false;
        double[]? background = ReadNumbers(d, "Background", space.Components, null, ref error);
        double[]? box = ReadNumbers(d, "BBox", 4, null, ref error);
        error = First(error, Optional(d, "AntiAlias", ref antiAlias));
        if (error != PsError.None)
        {
            return error;
        }

        double[]? domain = null, matrix = null, coordinates = null;
        bool[]? extend = null;
        PsFunction? function = null;
        PsMesh? mesh = null;
        switch (type)
        {
            case 1:
                domain = ReadNumbers(d, "Domain", 4, [0, 1, 0, 1], ref error);
                if (error == PsError.None && Lookup(d, "Matrix") is { } m)
                {
                    error = ReadMatrix(m, out PsMatrix read);
                    matrix = [read.A, read.B, read.C, read.D, read.E, read.F];
                    if (error == PsError.None && read.Determinant == 0)
                    {
                        error = PsError.UndefinedResult;
                    }
                }

                error = error != PsError.None ? error
                    : domain![0] > domain[1] || domain[2] > domain[3] ? PsError.RangeCheck
                    : ReadColorFunction(d, space, domain, required: true, out function);
                break;
            case 2:
            case 3:
                if (Lookup(d, "Coords") is null)
                {
                    return PsError.Undefined;
                }

                coordinates = ReadNumbers(d, "Coords", type == 2 ? 4 : 6, null, ref error);
                domain = ReadNumbers(d, "Domain", 2, [0, 1], ref error);
                if (error == PsError.None)
                {
                    error = type == 3 && (coordinates![2] < 0 || coordinates[5] < 0) ? PsError.RangeCheck : ReadExtend(d, out extend);
                }

                if (error == PsError.None)
                {
                    error = ReadColorFunction(d, space, domain!, required: true, out function);
                }

                break;
            default:
                error = ReadMesh(d, type, space, out mesh, out function);
                break;
        }

        if (error != PsError.None || quit)
        {
            return error;
        }

        shading = new PsShading
        {
            Type = type,
            Space = space.Family == PsColorFamily.Indexed ? space.Base! : space,
            Background = background is null ? null : ShadingColor(space, background),
            Box = box is null ? null : [Math.Min(box[0], box[2]), Math.Min(box[1], box[3]), Math.Max(box[0], box[2]), Math.Max(box[1], box[3])],
            AntiAlias = antiAlias,
            Domain = domain,
            Matrix = matrix,
            Coordinates = coordinates,
            Extend = extend,
            Function = function,
            Mesh = mesh,
            Source = d,
            Transfer = (space.Base ?? space).Cie is null ? null : shadingTransfer,
        };
        return PsError.None;
    }

    /// <summary>
    /// A shading pattern in a CIE-based space read again for the transfer functions in force where it is painted, when they are
    /// not those it was made under; null when that fails, as it does for a mesh whose data came from a file.
    /// </summary>
    public PsShading? WithCurrentTransfer(PsShading shading)
    {
        return ReadShading(shading.Source, out PsShading? again) == PsError.None ? again : null;
    }

    private PsTransfer? shadingTransfer;

    private PsError ReadExtend(PsDictionary d, out bool[]? extend)
    {
        extend = null;
        if (Lookup(d, "Extend") is not { } o)
        {
            return PsError.None;
        }

        if (o.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (o.Length != 2)
        {
            return PsError.RangeCheck;
        }

        ReadOnlySpan<PsObject> items = o.ArraySpan;
        if (items[0].Type != PsType.Boolean || items[1].Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        extend = [items[0].BooleanValue, items[1].BooleanValue];
        return PsError.None;
    }

    /// <summary>A colour of a shading as PDF takes it: in the base space of an Indexed one, as Lab in a CIE-based one.</summary>
    private double[] ShadingColor(PsColorSpace space, ReadOnlySpan<double> values)
    {
        double[] color = ClampColor(space, values);
        if (space.Family == PsColorFamily.Indexed)
        {
            color = IndexedColor(space, color[0]);
            space = space.Base!;
        }

        if (space.Cie is null)
        {
            return color;
        }

        (double x, double y, double z) = CieToXyz(space, color);
        if (shadingTransfer is not null)
        {
            (x, y, z) = PostScriptPdfDevice.Transferred(x, y, z, space.Cie.WhitePoint, shadingTransfer);
        }

        (double l, double a, double b) = XyzToLab(x, y, z, space.Cie.WhitePoint);
        return [Within(l, 0, 100), Within(a, -128, 127), Within(b, -128, 127)];
    }

    private static double Within(double value, double lo, double hi) => double.IsFinite(value) ? Math.Clamp(value, lo, hi) : lo;

    // ----- functions -----

    /// <summary>A shading's Function entry: one function giving every component, or an array of one for each.</summary>
    private PsError ReadColorFunction(PsDictionary d, PsColorSpace space, double[] domain, bool required, out PsFunction? function)
    {
        function = null;
        if (Lookup(d, "Function") is not { } o)
        {
            return required ? PsError.Undefined : PsError.None;
        }

        if (space.Family == PsColorFamily.Indexed)
        {
            return PsError.RangeCheck;
        }

        int inputs = domain.Length / 2;
        long held = 0;
        if (o.Type is PsType.Array or PsType.PackedArray)
        {
            if (o.Length != space.Components)
            {
                return PsError.RangeCheck;
            }

            List<PsFunction> parts = [];
            foreach (PsObject part in o.ArraySpan.ToArray())
            {
                PsError error = ReadFunction(part, inputs, 1, 0, ref held, out PsFunction? one);
                if (error != PsError.None)
                {
                    return error;
                }

                parts.Add(one!);
            }

            function = new PsFunction(null, [.. parts]);
        }
        else
        {
            PsError error = ReadFunction(o, inputs, space.Components, 0, ref held, out function);
            if (error != PsError.None)
            {
                return error;
            }
        }

        if (space.Cie is not null)
        {
            function = LabFunction(function!, space, domain);
            if (function is null)
            {
                return PsError.LimitCheck;
            }
        }

        return PsError.None;
    }

    /// <summary>A function dictionary (PLRM 3.10.1) as the PDF function of the same type.</summary>
    private const long FunctionBytes = 768;

    private PsError ReadFunction(in PsObject o, int inputs, int outputs, int depth, ref long held, out PsFunction? function)
    {
        function = null;
        if (o.Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        if (depth > 16)
        {
            return PsError.LimitCheck;
        }

        Charge(16);
        PsDictionary d = o.AsDictionary;
        int type = 0;
        PsError error = Required(d, "FunctionType", ref type, 0, 3);
        if (error != PsError.None)
        {
            return error;
        }

        if (type == 1)
        {
            return PsError.RangeCheck;
        }

        if (Lookup(d, "Domain") is null || (type == 0 && Lookup(d, "Range") is null))
        {
            return PsError.Undefined;
        }

        double[]? domain = ReadNumbers(d, "Domain", 2 * inputs, null, ref error);
        double[]? range = ReadNumbers(d, "Range", 2 * outputs, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (!Ordered(domain!) || (range is not null && !Ordered(range)) || (type != 0 && inputs != 1))
        {
            return PsError.RangeCheck;
        }

        // What the PDF objects made for it take: a function shared by many is made again for each.
        int parts = type == 3 && Lookup(d, "Functions") is { Type: PsType.Array or PsType.PackedArray } list ? list.Length : 0;
        Reserve(ref held, FunctionBytes + (40L * ((2L * inputs) + (4L * outputs) + (3L * parts))));
        PdfDictionary result = new() { ["FunctionType"] = type, ["Domain"] = Reals(domain!) };
        if (range is not null)
        {
            result["Range"] = Reals(range);
        }

        return type switch
        {
            0 => ReadSampledFunction(d, inputs, outputs, result, ref held, out function),
            2 => ReadExponentialFunction(d, outputs, domain!, result, out function),
            _ => ReadStitchingFunction(d, outputs, depth, domain!, result, ref held, out function),
        };
    }

    private static bool Ordered(double[] pairs)
    {
        for (int i = 0; i < pairs.Length; i += 2)
        {
            if (!(pairs[i] <= pairs[i + 1]))
            {
                return false;
            }
        }

        return true;
    }

    private static PdfArray Reals(ReadOnlySpan<double> values)
    {
        PdfArray array = [];
        foreach (double v in values)
        {
            array.Add(v == Math.Floor(v) && Math.Abs(v) < int.MaxValue ? new PdfInteger((int)v) : new PdfReal(v));
        }

        return array;
    }

    private PsError ReadSampledFunction(PsDictionary d, int inputs, int outputs, PdfDictionary result, ref long held, out PsFunction? function)
    {
        function = null;
        int bits = 0, order = 1;
        if (Lookup(d, "Size") is null || Lookup(d, "DataSource") is not { } source)
        {
            return PsError.Undefined;
        }

        PsError error = First(Required(d, "BitsPerSample", ref bits, 1, 32), Optional(d, "Order", ref order, 1, 3));
        double[]? size = ReadNumbers(d, "Size", inputs, null, ref error);
        double[]? encode = ReadNumbers(d, "Encode", 2 * inputs, null, ref error);
        double[]? decode = ReadNumbers(d, "Decode", 2 * outputs, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (bits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32) || order == 2)
        {
            return PsError.RangeCheck;
        }

        Int128 total = outputs;
        PdfArray sizes = [];
        foreach (double s in size!)
        {
            if (s is not (>= 1 and <= int.MaxValue) || s != Math.Floor(s))
            {
                return PsError.RangeCheck;
            }

            total *= (int)s;
            sizes.Add(new PdfInteger((int)s));
        }

        total = ((total * bits) + 7) / 8;
        if (total > MemoryLeft)
        {
            return PsError.LimitCheck;
        }

        int length = (int)total;
        ReadOnlyMemory<byte> data;
        if (source.Type == PsType.String)
        {
            if (source.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            data = source.AsString.Bytes.AsMemory(source.Start, source.Length);
        }
        else
        {
            error = SourceBytes(source, length, out data);
            if (error != PsError.None)
            {
                return error;
            }
        }

        if (data.Length < length)
        {
            return PsError.RangeCheck;
        }

        Reserve(ref held, length);
        result["Size"] = sizes;
        result["BitsPerSample"] = bits;
        if (order == 3)
        {
            result["Order"] = 3;
        }

        if (encode is not null)
        {
            result["Encode"] = Reals(encode);
        }

        if (decode is not null)
        {
            result["Decode"] = Reals(decode);
        }

        PdfStream stream = new(result);
        stream.SetDecodedBytes(data.Span[..length], compress: length > 64);
        function = new PsFunction(stream);
        return PsError.None;
    }

    private PsError ReadExponentialFunction(PsDictionary d, int outputs, double[] domain, PdfDictionary result, out PsFunction? function)
    {
        function = null;
        double n = 0;
        PsError error = Required(d, "N", ref n);

        // The defaults are for one output; a function with more gives both.
        double[]? c0 = ReadNumbers(d, "C0", outputs, outputs == 1 ? [0] : null, ref error);
        double[]? c1 = ReadNumbers(d, "C1", outputs, outputs == 1 ? [1] : null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (c0 is null || c1 is null || (n != Math.Floor(n) && domain[0] < 0) || (n < 0 && domain[0] <= 0 && domain[1] >= 0))
        {
            return PsError.RangeCheck;
        }

        result["C0"] = Reals(c0);
        result["C1"] = Reals(c1);
        result["N"] = Reals([n])[0];
        function = new PsFunction(result);
        return PsError.None;
    }

    private PsError ReadStitchingFunction(PsDictionary d, int outputs, int depth, double[] domain, PdfDictionary result, ref long held, out PsFunction? function)
    {
        function = null;
        if (Lookup(d, "Functions") is not { } functions || Lookup(d, "Bounds") is null || Lookup(d, "Encode") is null)
        {
            return PsError.Undefined;
        }

        if (functions.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        int k = functions.Length;
        if (k == 0)
        {
            return PsError.RangeCheck;
        }

        PsError error = PsError.None;
        double[]? bounds = ReadNumbers(d, "Bounds", k - 1, null, ref error);
        double[]? encode = ReadNumbers(d, "Encode", 2 * k, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        double last = domain[0];
        foreach (double b in bounds!)
        {
            if (!(b >= last && b <= domain[1]))
            {
                return PsError.RangeCheck;
            }

            last = b;
        }

        List<PsFunction> parts = [];
        foreach (PsObject part in functions.ArraySpan.ToArray())
        {
            error = ReadFunction(part, 1, outputs, depth + 1, ref held, out PsFunction? one);
            if (error != PsError.None)
            {
                return error;
            }

            parts.Add(one!);
        }

        result["Bounds"] = Reals(bounds);
        result["Encode"] = Reals(encode!);
        function = new PsFunction(result, [.. parts]);
        return PsError.None;
    }

    /// <summary>A function of CIE-based colours, sampled over the shading's domain as one of Lab colours.</summary>
    private PsFunction? LabFunction(PsFunction function, PsColorSpace space, double[] domain)
    {
        using PdfDocument scratch = PdfDocument.Create();
        PdfFunction evaluator;
        try
        {
            evaluator = PdfFunction.Read(function.ToPdf(scratch));
        }
        catch (InvalidDataException)
        {
            // Nested or sampled beyond what can be evaluated (PLRM Appendix B leaves such limits to the implementation).
            return null;
        }

        bool plane = domain.Length == 4;
        int across = plane ? ColorGrid : ColorSamples, down = plane ? ColorGrid : 1;
        byte[] samples = new byte[across * down * 6];
        double[] input = new double[domain.Length / 2], output = new double[space.Components];
        for (int j = 0; j < down; j++)
        {
            for (int i = 0; i < across; i++)
            {
                input[0] = domain[0] + ((domain[1] - domain[0]) * i / (across - 1));
                if (plane)
                {
                    input[1] = domain[2] + ((domain[3] - domain[2]) * j / (down - 1));
                }

                evaluator.Evaluate(input, output);
                Charge(8);
                double[] lab = ShadingColor(space, output);
                Span<byte> to = samples.AsSpan(((j * across) + i) * 6);
                BinaryPrimitives.WriteUInt16BigEndian(to, (ushort)Math.Round(lab[0] / 100 * 65535));
                BinaryPrimitives.WriteUInt16BigEndian(to[2..], (ushort)Math.Round((lab[1] + 128) / 255 * 65535));
                BinaryPrimitives.WriteUInt16BigEndian(to[4..], (ushort)Math.Round((lab[2] + 128) / 255 * 65535));
            }
        }

        PdfStream sampled = new(new PdfDictionary
        {
            ["FunctionType"] = 0,
            ["Domain"] = Reals(domain),
            ["Range"] = new PdfArray { 0, 100, -128, 127, -128, 127 },
            ["Size"] = plane ? new PdfArray { across, down } : new PdfArray { across },
            ["BitsPerSample"] = 16,
        });
        sampled.SetDecodedBytes(samples);
        return new PsFunction(sampled);
    }

    /// <summary>The bytes of a data source that is a file: a reusable stream's from its start, another's from where it is.</summary>
    private PsError SourceBytes(in PsObject source, long wanted, out ReadOnlyMemory<byte> data)
    {
        data = default;
        PsError error = CheckReadFile(source, out PsFile file);
        if (error != PsError.None)
        {
            return error;
        }

        if (file.IsReusable && !file.Closed)
        {
            data = file.Data;
            return PsError.None;
        }

        file.Ensure(wanted);
        int length = (int)Math.Min(wanted, file.Available);
        Charge(length / 16);
        data = file.Data.Slice(file.Position, length);
        file.Position += length;
        return file.Error;
    }

    // ----- meshes -----

    /// <summary>The entries and data of a mesh (types 4 to 7), its vertices and patches checked and written out again in whole bytes.</summary>
    private PsError ReadMesh(PsDictionary d, int type, PsColorSpace space, out PsMesh? mesh, out PsFunction? function)
    {
        mesh = null;
        function = null;
        if (Lookup(d, "DataSource") is not { } source)
        {
            return PsError.Undefined;
        }

        if (source.Type is not (PsType.Array or PsType.PackedArray or PsType.String or PsType.File))
        {
            return PsError.TypeCheck;
        }

        int perRow = 0;
        PsError error = type == 5 ? Required(d, "VerticesPerRow", ref perRow, 2, int.MaxValue) : PsError.None;
        if (error != PsError.None)
        {
            return error;
        }

        bool parametric = Lookup(d, "Function") is not null;
        int components = parametric ? 1 : space.Components;
        bool numbers = source.Type is PsType.Array or PsType.PackedArray;
        int coordinateBits = 32, componentBits = 16, flagBits = 8;
        double[]? decode = null;
        MeshReader reader;
        if (numbers)
        {
            if (source.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            foreach (PsObject o in source.ArraySpan)
            {
                if (!o.IsNumber)
                {
                    return PsError.TypeCheck;
                }
            }

            Charge(source.Length / 4);
            reader = new MeshReader(source, type, components, parametric);
            decode = reader.Decode;
        }
        else
        {
            error = First(Required(d, "BitsPerCoordinate", ref coordinateBits, 1, 32), Required(d, "BitsPerComponent", ref componentBits, 1, 16),
                type == 5 ? PsError.None : Required(d, "BitsPerFlag", ref flagBits, 2, 8));
            if (error != PsError.None)
            {
                return error;
            }

            if (coordinateBits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32) || componentBits is not (1 or 2 or 4 or 8 or 12 or 16) || flagBits is not (2 or 4 or 8))
            {
                return PsError.RangeCheck;
            }

            if (Lookup(d, "Decode") is null)
            {
                return PsError.Undefined;
            }

            decode = ReadNumbers(d, "Decode", 4 + (2 * components), null, ref error);
            if (error != PsError.None)
            {
                return error;
            }

            ReadOnlyMemory<byte> data;
            if (source.Type == PsType.String)
            {
                if (source.Access >= PsAccess.ExecuteOnly)
                {
                    return PsError.InvalidAccess;
                }

                data = source.AsString.Bytes.AsMemory(source.Start, source.Length);
            }
            else
            {
                error = SourceBytes(source, int.MaxValue, out data);
                if (error != PsError.None)
                {
                    return error;
                }
            }

            reader = new MeshReader(data, flagBits, coordinateBits, componentBits, decode!);
        }

        if (parametric)
        {
            error = ReadColorFunction(d, space, [Math.Min(decode![4], decode[5]), Math.Max(decode[4], decode[5])], required: true, out function);
            if (error != PsError.None)
            {
                return error;
            }
        }

        // Colours PDF has no space for are worked out here; the rest keep their numbers.
        bool convert = !parametric && (space.Cie is not null || space.Family == PsColorFamily.Indexed);
        MeshWriter writer = new(this, reader, components, convert ? space : null);
        error = type switch
        {
            4 => ReadTriangles(reader, writer),
            5 => ReadLattice(reader, writer, perRow),
            _ => ReadPatches(reader, writer, type == 6 ? 12 : 16),
        };
        if (error == PsError.RangeCheck && !numbers && writer.Whole > 0)
        {
            // Data from a file often has a few bytes after the last piece; the whole pieces before them are the mesh.
            error = PsError.None;
        }

        if (error == PsError.None)
        {
            Allocate(writer.Whole, global: true);
            mesh = writer.ToMesh(decode!, perRow);
        }

        return error;
    }

    private static PsError ReadTriangles(MeshReader reader, MeshWriter writer)
    {
        bool any = false;
        while (reader.More)
        {
            // A flag of 0 starts a triangle of three vertices; the flags of the other two are ignored.
            if (!reader.Flag(out int flag))
            {
                return PsError.RangeCheck;
            }

            if (flag == 3 || (flag != 0 && !any))
            {
                return PsError.RangeCheck;
            }

            any = true;
            for (int v = 0; v < (flag == 0 ? 3 : 1); v++)
            {
                PsError error = v > 0 && !reader.Flag(out _) ? PsError.RangeCheck : writer.Record(v == 0 ? flag : 0, 1, 1);
                if (error != PsError.None)
                {
                    return error;
                }
            }

            writer.EndPiece();
        }

        return PsError.None;
    }

    private static PsError ReadLattice(MeshReader reader, MeshWriter writer, int perRow)
    {
        long count = 0;
        while (reader.More)
        {
            PsError error = writer.Record(-1, 1, 1);
            if (error != PsError.None)
            {
                return error;
            }

            count++;
            if (count % perRow == 0 && count >= 2L * perRow)
            {
                writer.EndPiece();
            }
        }

        return count < 2L * perRow || count % perRow != 0 ? PsError.RangeCheck : PsError.None;
    }

    private static PsError ReadPatches(MeshReader reader, MeshWriter writer, int points)
    {
        bool any = false;
        while (reader.More)
        {
            if (!reader.Flag(out int flag) || (flag != 0 && !any))
            {
                return PsError.RangeCheck;
            }

            any = true;
            PsError error = writer.Record(flag, flag == 0 ? points : points - 4, flag == 0 ? 4 : 2);
            if (error != PsError.None)
            {
                return error;
            }

            writer.EndPiece();
        }

        return PsError.None;
    }

    /// <summary>The numbers of a mesh's data source: those of an array, or values packed in bits with a Decode array.</summary>
    private sealed class MeshReader
    {
        private readonly PsObject numbers;
        private readonly ReadOnlyMemory<byte> data;
        private readonly int flagBits;
        private long at;

        /// <summary>An array of numbers; the Decode array is the range its coordinates and colours have.</summary>
        public MeshReader(in PsObject array, int type, int components, bool parametric)
        {
            numbers = array;
            IsArray = true;
            CoordinateBits = 32;
            ComponentBits = 16;
            Decode = new double[4 + (2 * components)];
            for (int i = 0; i < Decode.Length; i += 2)
            {
                (Decode[i], Decode[i + 1]) = (double.PositiveInfinity, double.NegativeInfinity);
            }

            // A pass over the same layout the reading follows.
            ReadOnlySpan<PsObject> items = array.ArraySpan;
            int k = 0;
            while (k < items.Length)
            {
                int points = 1, colors = 1;
                if (type != 5)
                {
                    int flag = (int)Math.Clamp(items[k++].NumberValue, 0, 255) & 3;
                    if (type >= 6)
                    {
                        points = (type == 6 ? 12 : 16) - (flag == 0 ? 0 : 4);
                        colors = flag == 0 ? 4 : 2;
                    }
                }

                for (int i = 0; i < points * 2 && k < items.Length; i++)
                {
                    Widen(i & 1, items[k++].NumberValue);
                }

                for (int i = 0; i < colors * components && k < items.Length; i++)
                {
                    Widen(2 + (i % components), items[k++].NumberValue);
                }
            }

            for (int i = 0; i < Decode.Length; i += 2)
            {
                if (parametric && i == 4)
                {
                    (Decode[i], Decode[i + 1]) = (0, 1);
                }
                else if (!(Decode[i] < Decode[i + 1]))
                {
                    double v = double.IsFinite(Decode[i]) ? Decode[i] : 0;
                    (Decode[i], Decode[i + 1]) = (v, v + 1);
                }
            }
        }

        public MeshReader(ReadOnlyMemory<byte> data, int flagBits, int coordinateBits, int componentBits, double[] decode)
        {
            this.data = data;
            this.flagBits = flagBits;
            CoordinateBits = coordinateBits;
            ComponentBits = componentBits;
            Decode = decode;
        }

        public bool IsArray { get; }

        public int CoordinateBits { get; }

        public int ComponentBits { get; }

        public double[] Decode { get; }

        /// <summary>Whether there is data for another vertex or patch; each starts on a byte.</summary>
        public bool More
        {
            get
            {
                if (IsArray)
                {
                    return at < numbers.Length;
                }

                at = (at + 7) & ~7L;
                return at < data.Length * 8L;
            }
        }

        private void Widen(int pair, double v)
        {
            Decode[2 * pair] = Math.Min(Decode[2 * pair], v);
            Decode[(2 * pair) + 1] = Math.Max(Decode[(2 * pair) + 1], v);
        }

        public bool Flag(out int flag)
        {
            flag = 0;
            if (!More)
            {
                return false;
            }

            if (IsArray)
            {
                double v = numbers.ArraySpan[(int)at++].NumberValue;
                flag = (int)Math.Clamp(v, 0, 255) & 3;
                return v is >= 0 and <= 255;
            }

            bool read = Bits(flagBits, out uint raw);
            flag = (int)(raw & 3);
            return read;
        }

        /// <summary>The next value, as a fraction of the range of Decode pair <paramref name="pair"/> in <paramref name="bits"/> bits.</summary>
        public bool Value(int pair, int bits, out uint raw)
        {
            if (!IsArray)
            {
                return Bits(bits, out raw);
            }

            raw = 0;
            if (at >= numbers.Length)
            {
                return false;
            }

            double lo = Decode[2 * pair], hi = Decode[(2 * pair) + 1];
            double v = Math.Clamp((numbers.ArraySpan[(int)at++].NumberValue - lo) / (hi - lo), 0, 1);
            raw = (uint)Math.Round(v * (bits == 32 ? uint.MaxValue : (1u << bits) - 1));
            return true;
        }

        private bool Bits(int count, out uint value)
        {
            value = 0;
            if (at + count > data.Length * 8L)
            {
                return false;
            }

            ReadOnlySpan<byte> bytes = data.Span;
            while (count > 0)
            {
                int from = (int)(at & 7), take = Math.Min(8 - from, count);
                uint part = (uint)(bytes[(int)(at >> 3)] >> (8 - from - take)) & ((1u << take) - 1);
                value = (value << take) | part;
                at += take;
                count -= take;
            }

            return true;
        }
    }

    /// <summary>Writes a mesh's records in whole bytes, with colours worked out when <paramref name="space"/> is given.</summary>
    private sealed class MeshWriter(PostScriptInterpreter interpreter, MeshReader reader, int components, PsColorSpace? space)
    {
        private readonly double[] values = new double[components];
        private byte[] bytes = new byte[256];

        // The least whole bytes that hold a value as it was.
        private readonly int coordinateBytes = (reader.CoordinateBits + 7) / 8;
        private readonly int componentBytes = space is not null ? 2 : (reader.ComponentBits + 7) / 8;

        public int Length { get; private set; }

        /// <summary>The bytes of the whole triangles, rows or patches so far.</summary>
        public int Whole { get; private set; }

        public void EndPiece() => Whole = Length;

        /// <summary>One vertex or patch; a flag of −1 for none.</summary>
        public PsError Record(int flag, int points, int colors)
        {
            interpreter.Charge(1);
            int outputs = space is null ? components : space.Family == PsColorFamily.Indexed && space.Base!.Cie is null ? space.Base.Components : 3;
            long end = Length + 1L + (points * 2L * coordinateBytes) + ((long)colors * outputs * componentBytes);
            if (end > bytes.Length)
            {
                long capacity = Math.Max(end, bytes.Length * 2L);
                if (capacity + bytes.Length > interpreter.MemoryLeft)
                {
                    return PsError.LimitCheck;
                }

                Array.Resize(ref bytes, (int)capacity);
            }

            if (flag >= 0)
            {
                bytes[Length++] = (byte)flag;
            }

            for (int i = 0; i < points * 2; i++)
            {
                if (!reader.Value(i & 1, reader.CoordinateBits, out uint raw))
                {
                    return PsError.RangeCheck;
                }

                Put(raw, coordinateBytes);
            }

            double top = (1u << reader.ComponentBits) - 1;
            for (int c = 0; c < colors; c++)
            {
                for (int i = 0; i < components; i++)
                {
                    if (!reader.Value(2 + i, reader.ComponentBits, out uint raw))
                    {
                        return PsError.RangeCheck;
                    }

                    if (space is null)
                    {
                        Put(raw, componentBytes);
                    }

                    double lo = reader.Decode[4 + (2 * i)], hi = reader.Decode[5 + (2 * i)];
                    values[i] = lo + (raw * (hi - lo) / top);
                }

                if (space is not null)
                {
                    double[] color = interpreter.ShadingColor(space, values);
                    double[] range = Ranges(color.Length);
                    for (int i = 0; i < color.Length; i++)
                    {
                        Put((uint)Math.Round(Math.Clamp((color[i] - range[2 * i]) / (range[(2 * i) + 1] - range[2 * i]), 0, 1) * 65535), 2);
                    }
                }
            }

            return PsError.None;
        }

        private double[] Ranges(int count)
        {
            bool lab = (space!.Family == PsColorFamily.Indexed ? space.Base! : space).Cie is not null;
            return lab ? [0, 100, -128, 127, -128, 127] : [.. Enumerable.Range(0, count * 2).Select(i => (double)(i & 1))];
        }

        private void Put(uint raw, int count)
        {
            for (int shift = (count - 1) * 8; shift >= 0; shift -= 8)
            {
                bytes[Length++] = (byte)(raw >> shift);
            }
        }

        /// <summary>The data and the Decode array that gives each value what it had, in the larger whole bytes.</summary>
        public PsMesh ToMesh(double[] decode, int perRow)
        {
            int outputs = space is null ? components : space.Family == PsColorFamily.Indexed && space.Base!.Cie is null ? space.Base.Components : 3;
            double[] written = new double[4 + (2 * outputs)];
            for (int i = 0; i < 4; i += 2)
            {
                Widen(decode, i, reader.CoordinateBits, coordinateBytes, written);
            }

            if (space is not null)
            {
                Ranges(outputs).CopyTo(written, 4);
            }
            else
            {
                for (int i = 4; i < written.Length; i += 2)
                {
                    Widen(decode, i, reader.ComponentBits, componentBytes, written);
                }
            }

            Array.Resize(ref bytes, Whole);
            return new PsMesh(bytes, coordinateBytes * 8, componentBytes * 8, written, perRow);
        }

        private static void Widen(double[] decode, int i, int bits, int count, double[] written)
        {
            double had = Math.Pow(2, bits) - 1, has = Math.Pow(2, count * 8) - 1;
            written[i] = decode[i];
            written[i + 1] = had == has ? decode[i + 1] : decode[i] + ((decode[i + 1] - decode[i]) * has / had);
        }
    }
}
