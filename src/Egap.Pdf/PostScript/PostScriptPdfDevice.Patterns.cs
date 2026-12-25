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
    private readonly Dictionary<(PsShading Shading, PsTransfer? Transfer), PdfReference> shadingObjects = [];
    private readonly Dictionary<(PsPattern Pattern, PsMatrix Matrix, bool Overprint, PsTransfer? Transfer), PdfReference> patternObjects = [];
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
        Account(interpreter);
        ApplyClip(state.Clip);
        SetGraphicsState(state);
        PdfReference made = ShadingObject(interpreter, shading, TransferOf(interpreter, state));
        content.Save().Transform(m.A, m.B, m.C, m.D, m.E, m.F);
        content.Shading(Named(shadings, made, "Sh"));
        content.Restore();
        marks = visible = true;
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

        // A PDF cell does not take the overprint of the object painted with it (ISO 32000-2 8.7.3.1), so there is a cell for each.
        bool overprint = state.Overprint && pattern.Shading is null;
        PsTransfer? transfer = TransferOf(interpreter, state);
        if (!patternObjects.TryGetValue((pattern, matrix, overprint, pattern.Shading is null ? null : transfer), out PdfReference? made))
        {
            made = ParentDocument.Objects.Add(pattern.Shading is { } shading ? ShadingPattern(interpreter, shading, matrix, transfer) : TilingPattern(interpreter, pattern, matrix, overprint));
            patternObjects[(pattern, matrix, overprint, pattern.Shading is null ? null : transfer)] = made;
        }

        PdfName name = Named(patterns, made, "P");
        if (pattern.Uncolored && state.ColorSpace.Base is { } under)
        {
            // The cell's colour goes before the pattern, in a Pattern space over its own.
            if (under.Family == PsColorFamily.Indexed)
            {
                SetUnder(interpreter, under.Base!, PostScriptInterpreter.IndexedColor(under, state.Color[0]), name, stroke, transfer);
            }
            else
            {
                SetUnder(interpreter, under, state.Color, name, stroke, transfer);
            }
        }
        else
        {
            content.ColorSpace(PdfName.Get("Pattern"), stroke);
            content.Color([], name, stroke);
        }

        return true;
    }

    private void SetUnder(PostScriptInterpreter interpreter, PsColorSpace under, double[] color, PdfName pattern, bool stroke, PsTransfer? transfer)
    {
        PdfObject space = SpaceObject(interpreter, under);
        string name = "Pa" + (space is PdfName device ? device.Value : SpaceResourceName(under));
        colorSpaces[name] ??= new PdfArray { PdfName.Get("Pattern"), space };
        content.ColorSpace(PdfName.Get(name), stroke);
        if (under.Cie is not null)
        {
            (double l, double a, double b) = LabOf(interpreter, under, color, transfer);
            color = [l, a, b];
        }
        else if (transfer is not null)
        {
            color = transfer.Apply(under, color);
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

    private static PdfStream TilingPattern(PostScriptInterpreter interpreter, PsPattern pattern, PsMatrix matrix, bool overprint)
    {
        (byte[] cell, PdfDictionary shared) = pattern.Cell!.Value;
        PdfDictionary resources = (PdfDictionary)shared.Clone();
        if (overprint || pattern.State.StrokeAdjust)
        {
            PdfDictionary states = resources.Get<PdfDictionary>(PdfName.Get("ExtGState")) ?? [];
            resources["ExtGState"] = states;
            states["GSC"] = new PdfDictionary { ["OP"] = overprint, ["op"] = overprint, ["SA"] = pattern.State.StrokeAdjust };
            cell = [.. "/GSC gs\n"u8, .. cell];
        }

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
            ["Resources"] = resources,
        });
        interpreter.Allocate(cell.Length + 512, global: true);
        interpreter.Charge(cell.Length / 16);
        stream.SetDecodedBytes(cell, compress: cell.Length > 64);
        return stream;
    }

    private PdfDictionary ShadingPattern(PostScriptInterpreter interpreter, PsShading shading, PsMatrix matrix, PsTransfer? transfer) => new()
    {
        ["Type"] = PdfName.Get("Pattern"),
        ["PatternType"] = 2,
        ["Shading"] = ShadingObject(interpreter, shading, transfer),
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
    private PdfReference ShadingObject(PostScriptInterpreter interpreter, PsShading shading, PsTransfer? transfer)
    {
        (PsShading, PsTransfer?) key = (shading, transfer);
        if (shadingObjects.TryGetValue(key, out PdfReference? made))
        {
            return made;
        }

        if (shading.Space.Cie is not null)
        {
            if (!ReferenceEquals(transfer, shading.Transfer))
            {
                shading = interpreter.WithCurrentTransfer(shading) ?? Unchanged(shading);
            }

            transfer = null;
        }

        PdfDictionary d = new()
        {
            ["ShadingType"] = shading.Type,
            ["ColorSpace"] = transfer is null ? SpaceObject(interpreter, shading.Space) : TransferSpace(interpreter, shading.Space, transfer),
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
            interpreter.Allocate(function.Size + 256, global: true);
            d["Function"] = function.ToPdf(ParentDocument);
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
        shadingObjects[key] = made;
        return made;

        PsShading Unchanged(PsShading kept)
        {
            interpreter.Warn(PdfWarningCode.PostScriptFeatureIgnored, "transfer:shading", "A shading pattern whose data came from a file is drawn with the transfer functions it was made under.");
            return kept;
        }
    }
}
