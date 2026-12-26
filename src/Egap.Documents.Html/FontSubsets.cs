using System.Text;

using Egami.Fonts;

namespace Egap.Documents.Html;

/// <summary>
/// The subsets EPUB and MHTML embed of a document's fonts: the glyphs the shaper draws the document's characters with,
/// renumbered densely, with GSUB, GPOS, GDEF, kern and MATH cut down to them, so a reader shapes the text as the full font
/// would (ligatures, contextual forms, mark positions, kerning).
/// </summary>
internal static class FontSubsets
{
    /// <summary>
    /// The characters of the document's paragraphs, and the space; also the capitals that all-caps and small-caps text is
    /// shown with, and what list markers are written with.
    /// </summary>
    public static HashSet<int> Characters(Document document)
    {
        HashSet<int> characters = [' '];
        HashSet<NumberStyle> markers = [];
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            foreach (Rune rune in paragraph.GetText().EnumerateRunes())
            {
                characters.Add(rune.Value);
            }

            foreach (Run run in paragraph.Descendants<Run>())
            {
                ResolvedRunFormat format = run.GetEffectiveFormat();
                if (format.AllCaps || format.SmallCaps)
                {
                    foreach (Rune rune in run.Text.EnumerateRunes())
                    {
                        characters.Add(Rune.ToUpperInvariant(rune).Value);
                    }
                }
            }

            ResolvedParagraphFormat paragraphFormat = paragraph.GetEffectiveFormat();
            if (paragraphFormat.List is { } list)
            {
                NumberStyle numbers = list.Definition.Levels[Math.Clamp(paragraphFormat.ListLevel, 0, 8)].NumberStyle;
                if (markers.Add(numbers))
                {
                    foreach (char c in Markers(numbers))
                    {
                        characters.Add(c);
                    }
                }
            }
        }

        return characters;
    }

    // What a browser draws the markers of the list styles the HTML writer names with.
    private static string Markers(NumberStyle style) => style switch
    {
        NumberStyle.Bullet => "•◦▪",
        NumberStyle.LowerLetter => "abcdefghijklmnopqrstuvwxyz.",
        NumberStyle.UpperLetter => "ABCDEFGHIJKLMNOPQRSTUVWXYZ.",
        NumberStyle.LowerRoman => "ivxlcdm.",
        NumberStyle.UpperRoman => "IVXLCDM.",
        NumberStyle.None => "",
        _ => "0123456789.",
    };

    /// <summary>
    /// The font cut down to <paramref name="characters"/>; the whole font when its embedding rights forbid subsetting, or
    /// <see langword="null"/> when it cannot be read or subset.
    /// </summary>
    public static byte[]? Subset(ReadOnlyMemory<byte> data, IReadOnlyCollection<int> characters)
    {
        try
        {
            Typeface face = Typeface.FromMemory(data);
            if ((face.Embedding & FontEmbedding.NoSubsetting) != 0)
            {
                return data.ToArray();
            }

            FontSubset subset = FontSubsetter.Subset(face, [0, .. FontSubsetter.GlyphsFor(face, characters)], new SubsetOptions
            {
                KeepCmap = true,
                LayoutClosure = true,
                Characters = characters,
            });
            return subset.Data.ToArray();
        }
        catch (Exception e) when (e is NotSupportedException or InvalidDataException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
