using Egami.Fonts;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>
    /// How wide PowerPoint sets text in a font, measured with the face Egap's font chain picks for the name (installed
    /// fonts, Office's cloud fonts, then the standard substitutes): what a run's character spacing makes up to the PDF's width.
    /// Mapped family names are kept per PDF font.
    /// </summary>
    internal sealed class TextMeasurer
    {
        /// <summary>The size fonts are measured at; advances scale with the size.</summary>
        private const float Reference = 100;

        private readonly FontProvider provider = new(new Document());
        private readonly Dictionary<(string Family, bool Bold, bool Italic), Egami.Fonts.Font?> fonts = [];
        private readonly Dictionary<PdfFont, string> families = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PdfFont, int> pitches = new(ReferenceEqualityComparer.Instance);

        /// <summary>The family a PDF font maps to, as <see cref="SceneTextStyle"/> names it.</summary>
        public string Family(PdfFont? font)
        {
            if (font is null)
            {
                return FontNames.Map(FontTraits.Family(null));
            }

            if (!families.TryGetValue(font, out string? family))
            {
                family = FontNames.Map(FontTraits.Family(font));
                families[font] = family;
            }

            return family;
        }

        /// <summary>
        /// The font's pitch and family as Windows names them (<c>a:latin/@pitchFamily</c>), from its descriptor's flags: 49 for
        /// fixed pitch, 18 for a serif, 66 for a script, 34 for the rest; 0 for a symbol font or none.
        /// </summary>
        public int Pitch(PdfFont? font)
        {
            if (font is null)
            {
                return 0;
            }

            if (!pitches.TryGetValue(font, out int pitch))
            {
                PdfFontFlags flags = font.Flags;
                pitch = (flags & PdfFontFlags.Symbolic) != 0 && (flags & PdfFontFlags.Nonsymbolic) == 0 ? 0
                    : (flags & PdfFontFlags.FixedPitch) != 0 ? 0x31
                    : (flags & PdfFontFlags.Serif) != 0 ? 0x12
                    : (flags & PdfFontFlags.Script) != 0 ? 0x42 : 0x22;
                pitches[font] = pitch;
            }

            return pitch;
        }

        /// <summary>The advance of <paramref name="text"/> at <paramref name="size"/> points; null when it cannot be measured.</summary>
        public double? Width(string text, string family, bool bold, bool italic, double size)
        {
            if (!fonts.TryGetValue((family, bold, italic), out Egami.Fonts.Font? font))
            {
                try
                {
                    FontStyle style = new(bold ? 700 : 400, 5, italic ? FontSlant.Italic : FontSlant.Upright);
                    font = new Egami.Fonts.Font(provider.Resolve(family.Length == 0 ? "Calibri" : family, style).Typeface, Reference);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException)
                {
                    font = null;
                }

                fonts[(family, bold, italic)] = font;
            }

            if (font is null)
            {
                return null;
            }

            try
            {
                return font.Value.MeasureText(text).Advance * size / Reference;
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }
    }
}
