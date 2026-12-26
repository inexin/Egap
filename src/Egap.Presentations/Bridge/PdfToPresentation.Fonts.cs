using System.Text;
using System.Xml.Linq;

using Egami.Fonts;

using Egap.Documents;

using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>The relationship from the presentation part to an embedded font's part (ECMA-376 Part 1, 19.2.1.9).</summary>
    private const string FontRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/font";

    /// <summary>The content type PowerPoint gives its embedded fonts' parts.</summary>
    private const string FontDataContentType = "application/x-fontdata";

    /// <summary>
    /// Embeds the TrueType and OpenType programs of the fonts the slides' text is set in, as PowerPoint embeds fonts: each
    /// face as Embedded OpenType in a <c>.fntdata</c> part, listed in <c>p:embeddedFontLst</c> under the family name the
    /// runs use, one per family, bold and italic. Most PDF fonts are subsets, so a face may lack glyphs an editor types later;
    /// of several subsets under one name the one that has the most of the slides' characters goes in, with a warning when it
    /// does not have all. Fonts PDFs carry as Type 1 or bare CFF, and those that do not load, stay out. Returns how many faces
    /// went in.
    /// </summary>
    private static int EmbedFonts(Presentation deck, IReadOnlyList<PageDraft> drafts, TextMeasurer measurer, WarningCollector warnings)
    {
        Dictionary<(string Family, bool Bold, bool Italic), FaceUse> uses = [];
        foreach (PageGlyph glyph in drafts.SelectMany(d => d.Content.Glyphs))
        {
            if (glyph.IsArtifact || glyph.IsInvisible || glyph.Font is not { IsEmbedded: true } font)
            {
                continue;
            }

            (string Family, bool Bold, bool Italic) key = (measurer.Family(font), FontTraits.IsBold(glyph), FontTraits.IsItalic(font));
            if (key.Family.Length == 0)
            {
                continue;
            }

            if (!uses.TryGetValue(key, out FaceUse? use))
            {
                uses[key] = use = new FaceUse();
            }

            if (use.Seen.Count < MaxSubsets && use.Seen.Add(font))
            {
                use.Fonts.Add(font);
            }

            foreach (Rune character in glyph.Text.EnumerateRunes())
            {
                if (!Rune.IsWhiteSpace(character) && !Rune.IsControl(character))
                {
                    use.Characters.Add(character.Value);
                }
            }
        }

        Dictionary<string, XElement> families = new(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (((string Family, bool Bold, bool Italic) key, FaceUse use) in uses)
        {
            if (Face(use, out bool whole) is not (PdfFont font, byte[] eot))
            {
                continue;
            }

            if (!whole)
            {
                warnings.Add(ConversionWarningKind.FormattingDropped, "No one subset of an embedded font has all the slides' characters in it: some may show in another font.");
            }

            string name = "/ppt/fonts/font" + PptxNames.Text(++count) + ".fntdata";
            while (deck.Package.GetPart(name) is not null)
            {
                name = "/ppt/fonts/font" + PptxNames.Text(++count) + ".fntdata";
            }

            deck.Package.AddPart(name, FontDataContentType, eot);
            string rid = deck.Package.AddRelationship(deck.Main.Part.Name, FontRelationship, name);
            if (!families.TryGetValue(key.Family, out XElement? entry))
            {
                int pitch = measurer.Pitch(font);
                entry = new XElement(PptxNames.P + "embeddedFont", new XElement(PptxNames.P + "font", new XAttribute("typeface", key.Family),
                    pitch == 0 ? null : new XAttribute("pitchFamily", PptxNames.Text(pitch)), new XAttribute("charset", pitch == 0 ? "2" : "0")));
                families[key.Family] = entry;
            }

            entry.Add(new XElement(PptxNames.P + (key.Bold ? key.Italic ? "boldItalic" : "bold" : key.Italic ? "italic" : "regular"), new XAttribute(PptxNames.R + "id", rid)));
        }

        if (families.Count == 0)
        {
            return 0;
        }

        // CT_EmbeddedFontListEntry wants its faces in order: regular, bold, italic, bold italic.
        string[] faces = ["regular", "bold", "italic", "boldItalic"];
        XElement list = new(PptxNames.P + "embeddedFontLst");
        foreach (XElement entry in families.Values)
        {
            List<XElement> ordered = [.. entry.Elements().Skip(1).OrderBy(e => Array.IndexOf(faces, e.Name.LocalName))];
            entry.Elements().Skip(1).Remove();
            entry.Add(ordered);
            list.Add(entry);
        }

        deck.InsertInOrder(list);
        deck.Main.Root.SetAttributeValue("embedTrueTypeFonts", "1");
        deck.Main.Root.SetAttributeValue("saveSubsetFonts", "1");
        deck.Main.MarkChanged();
        return count;
    }

    /// <summary>The most subsets of one face that are compared.</summary>
    private const int MaxSubsets = 64;

    /// <summary>The PDF fonts the text of one face is set in, and its characters.</summary>
    private sealed class FaceUse
    {
        public HashSet<PdfFont> Seen { get; } = new(ReferenceEqualityComparer.Instance);

        public List<PdfFont> Fonts { get; } = [];

        public HashSet<int> Characters { get; } = [];
    }

    /// <summary>
    /// The font to embed for a face and its program as Embedded OpenType: its only one, or of several subsets the first that
    /// has the most of the characters; null when none has a program that loads. <paramref name="whole"/> is false when the
    /// one picked of several lacks a character.
    /// </summary>
    private static (PdfFont Font, byte[] Eot)? Face(FaceUse use, out bool whole)
    {
        whole = true;
        if (use.Fonts.Count == 1)
        {
            return Program(use.Fonts[0]) is byte[] only && Eot(only) is byte[] made ? (use.Fonts[0], made) : null;
        }

        (PdfFont Font, byte[] Eot)? best = null;
        int most = -1;
        foreach (PdfFont font in use.Fonts)
        {
            if (Program(font) is not byte[] program || Covered(program, use.Characters) is not int covered || covered <= most || Eot(program) is not byte[] eot)
            {
                continue;
            }

            (best, most) = ((font, eot), covered);
            if (covered == use.Characters.Count)
            {
                break;
            }
        }

        whole = most == use.Characters.Count;
        return best;
    }

    /// <summary>How many of the characters a font program has a glyph for; null when it does not load.</summary>
    private static int? Covered(byte[] program, HashSet<int> characters)
    {
        try
        {
            IReadOnlyList<Typeface> faces = FontLoader.LoadAll(program);
            return faces.Count == 0 ? null : characters.Count(c => faces[0].TryGetGlyph(c, out ushort glyph) && glyph != 0);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or Egami.LimitExceededException)
        {
            return null;
        }
    }

    /// <summary>A PDF font's TrueType or OpenType program, decoded; null when it has none or it cannot be read.</summary>
    private static byte[]? Program(PdfFont font)
    {
        try
        {
            PdfDictionary? descriptor = font.Dictionary.Get<PdfDictionary>("FontDescriptor")
                ?? (font.Dictionary.Get<PdfArray>("DescendantFonts") is { Count: > 0 } descendants && descendants[0].Resolve() is PdfDictionary descendant
                    ? descendant.Get<PdfDictionary>("FontDescriptor") : null);
            PdfStream? program = descriptor?.Get<PdfStream>("FontFile2")
                ?? (descriptor?.Get<PdfStream>("FontFile3") is { } file3 && file3.Dictionary.Get<PdfName>("Subtype")?.Value == "OpenType" ? file3 : null);
            return program?.GetDecodedBytes();
        }
        catch (PdfException)
        {
            return null;
        }
    }

    /// <summary>A font program as Embedded OpenType, uncompressed; null when Egami cannot load it as a font.</summary>
    private static byte[]? Eot(byte[] program)
    {
        try
        {
            if (FontLoader.LoadAll(program).Count == 0)
            {
                return null;
            }

            return WebFontWriter.Write(program, new WebFontOptions { Format = WebFontFormat.Eot });
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or Egami.LimitExceededException)
        {
            return null;
        }
    }
}
