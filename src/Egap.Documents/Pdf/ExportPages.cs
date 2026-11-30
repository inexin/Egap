using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>What document and workbook export share when only some pages are written, or stamps are added.</summary>
internal static class ExportPages
{
    /// <summary>
    /// Removes structure elements left with no content because their pages were not written (the tree is built from the
    /// model before drawing), from the leaves up; the tree's root elements stay.
    /// </summary>
    public static void RemoveEmptyElements(PdfDocument pdf)
    {
        foreach (PdfStructureElement root in pdf.Structure.Children)
        {
            Prune(root);
        }

        static bool Prune(PdfStructureElement element)
        {
            bool empty = true;
            foreach (PdfStructureNode child in element.Children)
            {
                if (child is PdfStructureElement inner && Prune(inner))
                {
                    element.Remove(inner);
                }
                else
                {
                    empty = false;
                }
            }

            return empty;
        }
    }

    /// <summary>
    /// Stamps the new PDF. Where the file must embed its fonts (PDF/A, PDF/UA), a text stamp without a font takes
    /// <paramref name="defaultFont"/>; in PDF/A-1, which has no transparency, a see-through stamp is drawn opaque in its colour
    /// blended toward white, and <paramref name="madeOpaque"/> hears of it.
    /// </summary>
    public static void Stamp(PdfDocument pdf, IReadOnlyList<PdfStamp>? stamps, PdfAConformance conformance, bool universalAccessibility,
        Func<Egami.Fonts.Typeface> defaultFont, Action<PdfStamp>? madeOpaque)
    {
        if (stamps is not { Count: > 0 })
        {
            return;
        }

        bool embed = conformance != PdfAConformance.None || universalAccessibility;
        Egami.Fonts.Typeface? font = null;
        foreach (PdfStamp given in stamps)
        {
            if (given is null)
            {
                throw new ArgumentException("A stamp in the list is null.", nameof(stamps));
            }

            PdfStamp stamp = given;
            if (embed && stamp.Template is not null && stamp.Font is null)
            {
                font ??= defaultFont();
                stamp = stamp with { Font = font };
            }

            if (conformance == PdfAConformance.PdfA1b && stamp.Opacity < 1)
            {
                stamp = Opaque(stamp);
                madeOpaque?.Invoke(given);
            }

            pdf.Stamp(stamp);
        }
    }

    /// <summary>
    /// The stamp drawn opaque, for PDF/A-1, which has no transparency: its colour blended toward white by its opacity, so
    /// light text on a white page looks as it would see-through.
    /// </summary>
    public static PdfStamp Opaque(PdfStamp stamp)
    {
        double opacity = stamp.Opacity;
        Rgba8 color = stamp.Color;
        return stamp with
        {
            Opacity = 1,
            Color = new Rgba8(Blend(color.R), Blend(color.G), Blend(color.B), 255),
        };

        byte Blend(byte channel)
        {
            return (byte)Math.Round(255 - ((255 - channel) * opacity));
        }
    }
}
