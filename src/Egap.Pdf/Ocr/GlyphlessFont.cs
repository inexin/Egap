using System.Globalization;
using System.Text;

using Egami.Fonts;

namespace Egap.Pdf.Ocr;

/// <summary>
/// The glyphless font of the OCR layer (Phase 5 design Q16), built by Egap: a Type 0 font with Identity-H encoding whose
/// codes are Basic Multilingual Plane code points, every code mapped (<c>/CIDToGIDMap</c>) to a single glyph half an em wide,
/// and a ToUnicode map giving each code back as itself. A character past U+FFFF takes one of the codes of the surrogate range,
/// which the plane leaves free, and the ToUnicode map names it. The program is Liberation Sans cut down to its .notdef and its capital I, the I's
/// advance set to the half em the widths say; the layer shows it in render mode 3, so nothing is drawn. It is embedded
/// whole and satisfies PDF/A's font rules. One font per document.
/// </summary>
internal sealed class GlyphlessFont
{
    /// <summary>The first code a character past U+FFFF takes, and how many such characters one font can hold.</summary>
    private const int FirstSpare = 0xD800, Spares = 0x800;

    private static readonly object Key = new();

    private readonly PdfStream toUnicode;
    private readonly Dictionary<int, int> spares = [];
    private bool changed;

    private GlyphlessFont(PdfReference reference, PdfStream toUnicode)
    {
        Reference = reference;
        this.toUnicode = toUnicode;
    }

    public PdfReference Reference { get; }

    public static GlyphlessFont For(PdfDocument document)
    {
        return document.WrittenResources.ForInstance(Key, () => Build(document));
    }

    /// <summary>
    /// Appends a text's codes as hexadecimal, one code for each character. Call <see cref="Save"/> when the text written is
    /// complete.
    /// </summary>
    public void AppendCodes(StringBuilder hex, string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int code = rune.Value;
            if (!rune.IsBmp)
            {
                lock (spares)
                {
                    if (!spares.TryGetValue(rune.Value, out code))
                    {
                        if (spares.Count < Spares)
                        {
                            code = FirstSpare + spares.Count;
                            spares.Add(rune.Value, code);
                            changed = true;
                        }
                        else
                        {
                            code = Rune.ReplacementChar.Value;
                        }
                    }
                }
            }

            hex.Append(code.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>How many codes <see cref="AppendCodes"/> writes for a text.</summary>
    public static int CountCodes(string text)
    {
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    /// <summary>Writes the ToUnicode map again when characters have taken spare codes since it was last written.</summary>
    public void Save()
    {
        lock (spares)
        {
            if (changed)
            {
                toUnicode.SetDecodedBytes(ToUnicode(spares));
                changed = false;
            }
        }
    }

    private static byte[] ToUnicode(Dictionary<int, int> spares)
    {
        StringBuilder map = new(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n"
            + "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n"
            + "2 beginbfrange\n<0000> <D7FF> <0000>\n<E000> <FFFF> <E000>\nendbfrange\n");

        // At most 100 mappings a block (9.10.3).
        foreach (KeyValuePair<int, int>[] block in spares.Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfchar\n");
            foreach ((int character, int code) in block)
            {
                string units = char.ConvertFromUtf32(character);
                map.Append(CultureInfo.InvariantCulture, $"<{code:X4}> <{(int)units[0]:X4}{(int)units[1]:X4}>\n");
            }

            map.Append("endbfchar\n");
        }

        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(map.ToString());
    }

    private static GlyphlessFont Build(PdfDocument document)
    {
        Typeface face = global::Egami.Fonts.Substitutes.SubstituteFonts.Find("Helvetica", FontStyle.Normal) ?? throw new PdfException("The bundled fonts are missing.");
        // Glyph 1 has an outline, never drawn in render mode 3, so readers that size text by its outline (PDFium) still see
        // rotated words, which they drop when the glyph has no width or height at all.
        ushort mark = face.GetGlyph('I');
        FontSubset subset = FontSubsetter.Subset(face, [0, mark], new SubsetOptions { Format = SubsetFormat.TrueType, KeepCmap = false });
        byte[] program = PdfA.SfntMetrics.SetAdvances(subset.Data.ToArray(), new Dictionary<ushort, double> { [0] = 500, [1] = 500 }, face.UnitsPerEm);
        PdfStream file = new(new PdfDictionary { ["Length1"] = new PdfInteger(program.Length) });
        file.SetDecodedBytes(program);

        // Every CID to glyph 1: 65536 two-byte entries.
        byte[] map = new byte[65536 * 2];
        for (int i = 1; i < map.Length; i += 2)
        {
            map[i] = 1;
        }

        PdfStream cidToGid = new();
        cidToGid.SetDecodedBytes(map);
        PdfDictionary descriptor = new()
        {
            ["Type"] = PdfName.Get("FontDescriptor"),
            ["FontName"] = PdfName.Get("GlyphLessFont"),
            ["Flags"] = new PdfInteger(4),
            ["FontBBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(500), new PdfInteger(1000) },
            ["ItalicAngle"] = new PdfInteger(0),
            ["Ascent"] = new PdfInteger(1000),
            // Not 0, which text extractors take as "not given" and replace with a guess below the baseline.
            ["Descent"] = new PdfInteger(-1),
            ["CapHeight"] = new PdfInteger(1000),
            ["StemV"] = new PdfInteger(80),
            ["FontFile2"] = document.Objects.Add(file),
        };
        PdfDictionary cidFont = new()
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("CIDFontType2"),
            ["BaseFont"] = PdfName.Get("GlyphLessFont"),
            ["CIDSystemInfo"] = new PdfDictionary
            {
                ["Registry"] = PdfString.FromText("Adobe"),
                ["Ordering"] = PdfString.FromText("Identity"),
                ["Supplement"] = new PdfInteger(0),
            },
            ["FontDescriptor"] = document.Objects.Add(descriptor),
            ["DW"] = new PdfInteger(500),
            ["CIDToGIDMap"] = document.Objects.Add(cidToGid),
        };
        PdfStream toUnicode = new();
        toUnicode.SetDecodedBytes(ToUnicode([]));
        PdfReference reference = document.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type0"),
            ["BaseFont"] = PdfName.Get("GlyphLessFont"),
            ["Encoding"] = PdfName.Get("Identity-H"),
            ["DescendantFonts"] = new PdfArray { document.Objects.Add(cidFont) },
            ["ToUnicode"] = document.Objects.Add(toUnicode),
        });
        return new GlyphlessFont(reference, toUnicode);
    }
}
