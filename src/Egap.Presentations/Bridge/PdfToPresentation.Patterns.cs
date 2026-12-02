using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>
    /// PowerPoint's preset patterns as 8 by 8 cells, a byte a row from the top, the high bit on the left, set where the
    /// foreground colour shows: read from the tiles PowerPoint writes when it saves its own pattern fills as PDF (each cell
    /// doubled to 16 by 16 pixels, six points wide). The plain diagonals (<c>dnDiag</c>, <c>upDiag</c>, <c>diagCross</c>)
    /// are missing: PowerPoint smooths their edges, so no two-colour tile matches them.
    /// </summary>
    private static readonly (string Name, ulong Cell)[] PresetPatterns =
    [
        ("pct5", Cell(0x80, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00)),
        ("pct10", Cell(0x80, 0x00, 0x08, 0x00, 0x80, 0x00, 0x08, 0x00)),
        ("pct20", Cell(0x88, 0x00, 0x22, 0x00, 0x88, 0x00, 0x22, 0x00)),
        ("pct25", Cell(0x88, 0x22, 0x88, 0x22, 0x88, 0x22, 0x88, 0x22)),
        ("pct30", Cell(0xAA, 0x44, 0xAA, 0x11, 0xAA, 0x44, 0xAA, 0x11)),
        ("pct40", Cell(0xAA, 0x55, 0xAA, 0x51, 0xAA, 0x55, 0xAA, 0x15)),
        ("pct50", Cell(0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55, 0xAA, 0x55)),
        ("pct60", Cell(0xEE, 0x55, 0xBB, 0x55, 0xEE, 0x55, 0xBB, 0x55)),
        ("pct70", Cell(0x77, 0xDD, 0x77, 0xDD, 0x77, 0xDD, 0x77, 0xDD)),
        ("pct75", Cell(0x77, 0xFF, 0xDD, 0xFF, 0x77, 0xFF, 0xDD, 0xFF)),
        ("pct80", Cell(0xEF, 0xFF, 0xFE, 0xFF, 0xEF, 0xFF, 0xFE, 0xFF)),
        ("pct90", Cell(0xFF, 0xFF, 0xFF, 0xF7, 0xFF, 0xFF, 0xFF, 0x7F)),
        ("horz", Cell(0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00)),
        ("vert", Cell(0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80)),
        ("ltHorz", Cell(0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00)),
        ("ltVert", Cell(0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88)),
        ("dkHorz", Cell(0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00)),
        ("dkVert", Cell(0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC)),
        ("narHorz", Cell(0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00)),
        ("narVert", Cell(0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55)),
        ("dashHorz", Cell(0xF0, 0x00, 0x00, 0x00, 0x0F, 0x00, 0x00, 0x00)),
        ("dashVert", Cell(0x80, 0x80, 0x80, 0x80, 0x08, 0x08, 0x08, 0x08)),
        ("cross", Cell(0xFF, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80)),
        ("ltDnDiag", Cell(0x88, 0x44, 0x22, 0x11, 0x88, 0x44, 0x22, 0x11)),
        ("ltUpDiag", Cell(0x11, 0x22, 0x44, 0x88, 0x11, 0x22, 0x44, 0x88)),
        ("dkDnDiag", Cell(0xCC, 0x66, 0x33, 0x99, 0xCC, 0x66, 0x33, 0x99)),
        ("dkUpDiag", Cell(0x33, 0x66, 0xCC, 0x99, 0x33, 0x66, 0xCC, 0x99)),
        ("wdDnDiag", Cell(0xC1, 0xE0, 0x70, 0x38, 0x1C, 0x0E, 0x07, 0x83)),
        ("wdUpDiag", Cell(0x83, 0x07, 0x0E, 0x1C, 0x38, 0x70, 0xE0, 0xC1)),
        ("dashDnDiag", Cell(0x00, 0x00, 0x88, 0x44, 0x22, 0x11, 0x00, 0x00)),
        ("dashUpDiag", Cell(0x00, 0x00, 0x11, 0x22, 0x44, 0x88, 0x00, 0x00)),
        ("smCheck", Cell(0x99, 0x66, 0x66, 0x99, 0x99, 0x66, 0x66, 0x99)),
        ("lgCheck", Cell(0xF0, 0xF0, 0xF0, 0xF0, 0x0F, 0x0F, 0x0F, 0x0F)),
        ("smGrid", Cell(0xFF, 0x88, 0x88, 0x88, 0xFF, 0x88, 0x88, 0x88)),
        ("lgGrid", Cell(0xFF, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80)),
        ("dotGrid", Cell(0xAA, 0x00, 0x80, 0x00, 0x80, 0x00, 0x80, 0x00)),
        ("smConfetti", Cell(0x80, 0x08, 0x40, 0x02, 0x10, 0x01, 0x20, 0x04)),
        ("lgConfetti", Cell(0xB1, 0x30, 0x03, 0x1B, 0xD8, 0xC0, 0x0C, 0x8D)),
        ("horzBrick", Cell(0xFF, 0x80, 0x80, 0x80, 0xFF, 0x08, 0x08, 0x08)),
        ("diagBrick", Cell(0x01, 0x02, 0x04, 0x08, 0x18, 0x24, 0x42, 0x81)),
        ("solidDmnd", Cell(0x10, 0x38, 0x7C, 0xFE, 0x7C, 0x38, 0x10, 0x00)),
        ("openDmnd", Cell(0x82, 0x44, 0x28, 0x10, 0x28, 0x44, 0x82, 0x01)),
        ("dotDmnd", Cell(0x80, 0x00, 0x22, 0x00, 0x08, 0x00, 0x22, 0x00)),
        ("plaid", Cell(0xAA, 0x55, 0xAA, 0x55, 0xF0, 0xF0, 0xF0, 0xF0)),
        ("sphere", Cell(0x77, 0x89, 0x8F, 0x8F, 0x77, 0x98, 0xF8, 0xF8)),
        ("weave", Cell(0x88, 0x54, 0x22, 0x45, 0x88, 0x14, 0x22, 0x51)),
        ("divot", Cell(0x00, 0x10, 0x08, 0x10, 0x00, 0x80, 0x01, 0x80)),
        ("shingle", Cell(0x03, 0x84, 0x48, 0x30, 0x0C, 0x02, 0x01, 0x01)),
        ("wave", Cell(0x00, 0x18, 0x25, 0xC0, 0x00, 0x18, 0x25, 0xC0)),
        ("trellis", Cell(0xFF, 0x66, 0xFF, 0x99, 0xFF, 0x66, 0xFF, 0x99)),
        ("zigZag", Cell(0x81, 0x42, 0x24, 0x18, 0x81, 0x42, 0x24, 0x18)),
    ];

    /// <summary>The width a preset pattern's cell shows at, in points: eight pixels at 96 dpi.</summary>
    private const double PresetCell = 6;

    private static ulong Cell(byte r0, byte r1, byte r2, byte r3, byte r4, byte r5, byte r6, byte r7)
    {
        return ((ulong)r0 << 56) | ((ulong)r1 << 48) | ((ulong)r2 << 40) | ((ulong)r3 << 32) | ((ulong)r4 << 24) | ((ulong)r5 << 16) | ((ulong)r6 << 8) | r7;
    }

    /// <summary>The preset a cell of 8 by 8 bits is, and whether its set bits are the background rather than the foreground.</summary>
    internal static (string Name, bool Inverted)? PresetOf(ulong cell)
    {
        foreach ((string name, ulong bits) in PresetPatterns)
        {
            if (bits == cell)
            {
                return (name, false);
            }

            if (bits == ~cell)
            {
                return (name, true);
            }
        }

        return null;
    }

    /// <summary>Paints of a tiling pattern's cell: the images it draws with their matrices, and whether it draws anything else.</summary>
    private sealed class TileReader : PdfContentWalker
    {
        public List<(PdfStream? Image, PdfMatrix Matrix)> Images { get; } = [];

        public bool Other { get; private set; }

        protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
        {
            Images.Add((image, State.Matrix));
        }

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint) => Other = true;

        protected override void OnGlyph(PdfGlyph glyph) => Other = true;

        protected override void OnShading(PdfObject? shading, PdfName name) => Other = true;

        protected override bool OnBeginForm(PdfStream form, PdfName name)
        {
            Other = true;
            return false;
        }
    }

    private sealed partial class SlideWriter
    {
        private readonly Dictionary<PdfStream, (string Name, Rgba8 Fore, Rgba8 Back)?> presets = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// A tiling pattern as one of PowerPoint's preset patterns that draws the same: a coloured pattern whose cell is one
        /// image of two colours, square, in blocks that make 8 by 8, at the size PowerPoint shows its presets (six points to the
        /// cell, give or take a tenth); null when it is not one.
        /// </summary>
        private XElement? Preset(PdfStream tile, PdfMatrix matrix, double alpha)
        {
            double width = Math.Sqrt((matrix.A * matrix.A) + (matrix.B * matrix.B)), height = Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D));
            PdfDictionary d = tile.Dictionary;
            if (d.GetNumber("PaintType") != 1 || d.GetNumber("XStep") is not double xStep || d.GetNumber("YStep") is not double yStep
                || Math.Abs(matrix.B) > 1e-6 * width || Math.Abs(matrix.C) > 1e-6 * height || matrix.A <= 0
                || Math.Abs((Math.Abs(xStep) * width) - PresetCell) > PresetCell / 10 || Math.Abs((Math.Abs(yStep) * height) - PresetCell) > PresetCell / 10)
            {
                return null;
            }

            if (!presets.TryGetValue(tile, out (string Name, Rgba8 Fore, Rgba8 Back)? found))
            {
                found = Match(tile, xStep, yStep, flip: matrix.D > 0);
                presets[tile] = found;
            }

            if (found is not (string name, Rgba8 fore, Rgba8 back))
            {
                return null;
            }

            return new XElement(A + "pattFill", new XAttribute("prst", name),
                new XElement(A + "fgClr", Solid(fore, alpha).Elements()),
                new XElement(A + "bgClr", Solid(back, alpha).Elements()));
        }

        /// <summary>The preset and its colours a tile's one image of two colours makes; null for any other tile.</summary>
        private static (string Name, Rgba8 Fore, Rgba8 Back)? Match(PdfStream tile, double xStep, double yStep, bool flip)
        {
            PdfDictionary d = tile.Dictionary;
            if (d.Get<PdfArray>("BBox") is not PdfArray box || box.Count != 4 || box.GetNumber(0) is not double x0 || box.GetNumber(1) is not double y0
                || box.GetNumber(2) is not double x1 || box.GetNumber(3) is not double y1
                || Math.Abs(Math.Abs(x1 - x0) - Math.Abs(xStep)) > 1e-6 * Math.Abs(xStep) || Math.Abs(Math.Abs(y1 - y0) - Math.Abs(yStep)) > 1e-6 * Math.Abs(yStep))
            {
                return null;
            }

            TileReader reader = new();
            PdfDictionary? resources = d.Get<PdfDictionary>("Resources");
            Raster<Rgba8> pixels;
            try
            {
                reader.Walk(PdfContent.Read(tile), resources, PdfMatrix.Identity);
                if (reader.Other || reader.Images is not [(PdfStream image, PdfMatrix m)]
                    || Math.Abs(m.B) > 1e-9 || Math.Abs(m.C) > 1e-9 || Math.Abs(m.A - (x1 - x0)) > 1e-6 * Math.Abs(x1 - x0) || Math.Abs(m.D - (y1 - y0)) > 1e-6 * Math.Abs(y1 - y0)
                    || Math.Abs(m.E - Math.Min(x0, x1)) > 1e-6 * Math.Abs(x1 - x0) || Math.Abs(m.F - Math.Min(y0, y1)) > 1e-6 * Math.Abs(y1 - y0))
                {
                    return null;
                }

                pixels = new PdfImage(image, resources).ToRaster<Rgba8>();
            }
            catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or EgamiException or InvalidOperationException)
            {
                return null;
            }

            using (pixels)
            {
                int size = pixels.Width, block = size / 8;
                if (pixels.Height != size || size < 8 || size % 8 != 0 || size > 256)
                {
                    return null;
                }

                Rgba8 first = pixels.Row(0)[0];
                Rgba8? second = null;
                ulong cell = 0;
                for (int y = 0; y < 8; y++)
                {
                    for (int x = 0; x < 8; x++)
                    {
                        Rgba8 colour = pixels.Row(y * block)[x * block];
                        for (int dy = 0; dy < block; dy++)
                        {
                            ReadOnlySpan<Rgba8> row = pixels.Row((y * block) + dy).Slice(x * block, block);
                            foreach (Rgba8 pixel in row)
                            {
                                if (pixel != colour)
                                {
                                    return null;
                                }
                            }
                        }

                        if (colour.A != 255)
                        {
                            return null;
                        }

                        if (colour != first)
                        {
                            if (second is Rgba8 other && other != colour)
                            {
                                return null;
                            }

                            second = colour;
                            int row = flip ? 7 - y : y;
                            cell |= 1UL << ((7 - row) * 8) + (7 - x);
                        }
                    }
                }

                if (second is not Rgba8 set || PresetOf(cell) is not (string name, bool inverted))
                {
                    return null;
                }

                return inverted ? (name, first, set) : (name, set, first);
            }
        }
    }
}
