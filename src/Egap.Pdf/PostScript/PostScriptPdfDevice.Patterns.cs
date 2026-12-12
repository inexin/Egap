using System.Globalization;

using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Patterns and shadings on the PDF device: a tiling pattern's cell becomes a PDF tiling pattern, a shading the PDF shading of
/// the same type, painted by <c>sh</c> or as a shading pattern. Pattern space is fixed to the page, or to the glyph or cell
/// being captured.
/// </summary>
internal sealed partial class PostScriptPdfDevice
{
    private readonly Dictionary<PsShading, PdfReference> shadingObjects = [];
    private readonly Dictionary<(PsPattern Pattern, PsMatrix Matrix), PdfReference> patternObjects = [];
    private readonly Dictionary<PdfReference, string> patternNames = [];
    private PdfDictionary patterns = [];
    private PdfDictionary shadings = [];

    /// <summary>Paints a shading over the clip, in the state's user space.</summary>
    public void ShadingFill(PostScriptInterpreter interpreter, PsGraphicsState state, PsShading shading)
    {
        PsMatrix m = capture is { } toGlyph ? Snap(state.Matrix.Multiply(toGlyph)) : state.Matrix;
        if (!m.IsFinite || m.Determinant == 0)
        {
            return;
        }

        EndText();
        ApplyClip(state.Clip);
        SetGraphicsState(state);
        PdfReference made = ShadingObject(interpreter, shading);
        content.Save().Transform(m.A, m.B, m.C, m.D, m.E, m.F);
        content.Shading(Named(shadings, made, "Sh"));
        content.Restore();
        marks = true;
    }

    /// <summary>Sets a pattern as the fill or stroke colour; false when the state's pattern paints nothing.</summary>
    private bool SetPattern(PostScriptInterpreter interpreter, PsGraphicsState state, bool stroke)
    {
        if (state.Pattern.Type != PsType.Dictionary || interpreter.PatternOf(state) is not { } pattern || (pattern.Shading is null && pattern.Cell is null))
        {
            return false;
        }

        // From pattern space to the default space of the page, glyph or cell its content is in.
        double unit = 1 / PostScriptInterpreter.DeviceScale;
        PsMatrix matrix = capture is { } toGlyph
            ? Snap(pattern.State.Matrix.Multiply(toGlyph))
            : pattern.State.Matrix.Multiply(new PsMatrix(unit, 0, 0, unit, 0, 0));
        if (!matrix.IsFinite || matrix.Determinant == 0 || (pattern.Shading is null && (pattern.Box[0] == pattern.Box[2] || pattern.Box[1] == pattern.Box[3])))
        {
            return false;
        }

        if (!patternObjects.TryGetValue((pattern, matrix), out PdfReference? made))
        {
            made = ParentDocument.Objects.Add(pattern.Shading is { } shading ? ShadingPattern(interpreter, shading, matrix) : TilingPattern(interpreter, pattern, matrix));
            patternObjects[(pattern, matrix)] = made;
        }

        PdfName name = Named(patterns, made, "P");
        if (pattern.Uncolored && state.ColorSpace.Base is { } under)
        {
            // The cell's colour goes before the pattern, in a Pattern space over its own.
            if (under.Family == PsColorFamily.Indexed)
            {
                SetUnder(interpreter, under.Base!, PostScriptInterpreter.IndexedColor(under, state.Color[0]), name, stroke);
            }
            else
            {
                SetUnder(interpreter, under, state.Color, name, stroke);
            }
        }
        else
        {
            content.ColorSpace(PdfName.Get("Pattern"), stroke);
            content.Color([], name, stroke);
        }

        return true;
    }

    private void SetUnder(PostScriptInterpreter interpreter, PsColorSpace under, double[] color, PdfName pattern, bool stroke)
    {
        PdfObject space = SpaceObject(interpreter, under);
        string name = "Pa" + (space is PdfName device ? device.Value : SpaceResourceName(under));
        colorSpaces[name] ??= new PdfArray { PdfName.Get("Pattern"), space };
        content.ColorSpace(PdfName.Get(name), stroke);
        if (under.Cie is not null)
        {
            (double l, double a, double b) = LabOf(interpreter, under, color);
            color = [l, a, b];
        }

        content.Color(color, pattern, stroke);
    }

    private PdfName Named(PdfDictionary resources, PdfReference made, string prefix)
    {
        if (!patternNames.TryGetValue(made, out string? name))
        {
            name = prefix + patternNames.Count.ToString(CultureInfo.InvariantCulture);
            patternNames[made] = name;
        }

        resources[name] ??= made;
        return PdfName.Get(name);
    }

    private static PdfStream TilingPattern(PostScriptInterpreter interpreter, PsPattern pattern, PsMatrix matrix)
    {
        (byte[] cell, PdfDictionary resources) = pattern.Cell!.Value;
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Pattern"),
            ["PatternType"] = 1,
            ["PaintType"] = pattern.Uncolored ? 2 : 1,
            ["TilingType"] = pattern.TilingType,
            ["BBox"] = Numbers(pattern.Box),
            ["XStep"] = new PdfReal(pattern.XStep),
            ["YStep"] = new PdfReal(pattern.YStep),
            ["Matrix"] = Numbers(matrix),
            ["Resources"] = resources.Clone(),
        });
        interpreter.Allocate(cell.Length + 512, global: true);
        interpreter.Charge(cell.Length / 16);
        stream.SetDecodedBytes(cell, compress: cell.Length > 64);
        return stream;
    }

    private PdfDictionary ShadingPattern(PostScriptInterpreter interpreter, PsShading shading, PsMatrix matrix) => new()
    {
        ["Type"] = PdfName.Get("Pattern"),
        ["PatternType"] = 2,
        ["Shading"] = ShadingObject(interpreter, shading),
        ["Matrix"] = Numbers(matrix),
    };

    private static PdfArray Numbers(params ReadOnlySpan<double> values)
    {
        PdfArray array = [];
        foreach (double v in values)
        {
            array.Add(new PdfReal(v));
        }

        return array;
    }

    private static PdfArray Numbers(PsMatrix m) => Numbers(m.A, m.B, m.C, m.D, m.E, m.F);

    /// <summary>The PDF shading of a shading dictionary, made the first time it is painted.</summary>
    private PdfReference ShadingObject(PostScriptInterpreter interpreter, PsShading shading)
    {
        if (shadingObjects.TryGetValue(shading, out PdfReference? made))
        {
            return made;
        }

        PdfDictionary d = new()
        {
            ["ShadingType"] = shading.Type,
            ["ColorSpace"] = SpaceObject(interpreter, shading.Space),
        };
        if (shading.Background is { } background)
        {
            d["Background"] = Numbers(background);
        }

        if (shading.Box is { } box)
        {
            d["BBox"] = Numbers(box);
        }

        if (shading.AntiAlias)
        {
            d["AntiAlias"] = true;
        }

        if (shading.Domain is { } domain)
        {
            d["Domain"] = Numbers(domain);
        }

        if (shading.Matrix is { } matrix)
        {
            d["Matrix"] = Numbers(matrix);
        }

        if (shading.Coordinates is { } coordinates)
        {
            d["Coords"] = Numbers(coordinates);
        }

        if (shading.Extend is { } extend)
        {
            d["Extend"] = new PdfArray { extend[0], extend[1] };
        }

        if (shading.Function is { } function)
        {
            d["Function"] = Held(interpreter, function);
        }

        PdfObject value = d;
        if (shading.Mesh is { } mesh)
        {
            d["BitsPerCoordinate"] = mesh.CoordinateBits;
            d["BitsPerComponent"] = mesh.ComponentBits;
            if (shading.Type == 5)
            {
                d["VerticesPerRow"] = mesh.VerticesPerRow;
            }
            else
            {
                d["BitsPerFlag"] = 8;
            }

            d["Decode"] = Numbers(mesh.Decode);
            PdfStream stream = new(d);
            stream.SetDecodedBytes(mesh.Data, compress: mesh.Data.Length > 64);
            value = stream;
        }

        interpreter.Allocate(1024, global: true);
        made = ParentDocument.Objects.Add(value);
        shadingObjects[shading] = made;
        return made;
    }

    /// <summary>A function with its streams put in the document, as streams are always indirect objects.</summary>
    private PdfObject Held(PostScriptInterpreter interpreter, PdfObject function)
    {
        switch (function)
        {
            case PdfStream stream:
                interpreter.Allocate(stream.EncodedLength + 256, global: true);
                return ParentDocument.Objects.Add(stream);
            case PdfArray array:
                return new PdfArray(array.Select(part => Held(interpreter, part)));
            case PdfDictionary d when d["Functions"] is PdfArray parts:
                PdfDictionary copy = d.Clone();
                copy["Functions"] = Held(interpreter, parts);
                return copy;
            case PdfDictionary d:
                return d.Clone();
            default:
                return function;
        }
    }
}
