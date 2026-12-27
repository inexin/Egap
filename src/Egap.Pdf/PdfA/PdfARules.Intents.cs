namespace Egap.Pdf.PdfA;

/// <summary>The output intents (ISO 19005-2 6.2.3).</summary>
internal sealed partial class PdfARules
{
    /// <summary>
    /// Gives the file a PDF/A output intent whose profile is the one every intent with a profile names. Of the profiles the
    /// file has, the first that suits the colours painted is kept, so it is run after the colour scan. Returns the colour
    /// space of the intent's profile.
    /// </summary>
    private string OutputIntent(ColorScan scan)
    {
        List<PdfDictionary> intents = [.. (document.Catalog.Get<PdfArray>("OutputIntents") ?? []).Select(i => i.Resolve()).OfType<PdfDictionary>()];
        List<PdfDictionary> pdfa = [.. intents.Where(d => d.GetName("S")?.Value == "GTS_PDFA1")];
        PdfStream? first = pdfa.Count > 0 ? pdfa[0].Get<PdfStream>("DestOutputProfile") : null;
        bool agreed = first is not null && pdfa.All(d => ReferenceEquals(d.Get<PdfStream>("DestOutputProfile"), first));

        // The intent whose profile stays, or null for the profile given, or sRGB.
        PdfDictionary? source = agreed ? pdfa[0]
            : options.OutputIntentProfile is not null ? null
            : pdfa.Concat(intents.Except(pdfa)).FirstOrDefault(d => d.Get<PdfStream>("DestOutputProfile") is PdfStream p && Suits(p, scan));
        PdfStream? shared = source?.Get<PdfStream>("DestOutputProfile");
        string space = (shared is null ? null : Space(shared)) ?? (options.OutputIntentProfile is { } given ? ColorScan.ProfileSpace(given.Span) : "RGB");

        // Saving only sees that there is a PDF/A intent: other intents' profiles are the caller's to choose.
        bool others = allowLossy && intents.Any(d => d.ContainsKey("DestOutputProfile") && !pdfa.Contains(d)
            && (shared is null || !ReferenceEquals(d.Get<PdfStream>("DestOutputProfile"), shared)));
        // From PDF/A-2 no output intent may point at a profile outside the file (PDF/X-4p's way).
        bool referring = part >= 2 && intents.Any(d => d.ContainsKey("DestOutputProfileRef") && (allowLossy || pdfa.Contains(d)));
        if (agreed && !others && !referring)
        {
            return space;
        }

        string added = shared is not null ? $"the file's {space} profile"
            : options.OutputIntentProfile is { } profile ? $"the given {ColorScan.ProfileSpace(profile.Span)} profile" : "sRGB";
        string what = pdfa.Count == 0 && !others ? $"the file has no PDF/A output intent; one with {added} is added"
            : agreed && !others ? "an output intent refers to a profile outside the file; the reference is removed"
            : agreed ? "output intents name other profiles than the PDF/A one; they are given that one or lose theirs"
            : $"the output intents lack a profile or name different ones; they are made to agree on {added}";
        Issue("6.2.3", what, () => Agree(intents, pdfa, source, agreed));
        return space;
    }

    private void Agree(List<PdfDictionary> intents, List<PdfDictionary> pdfa, PdfDictionary? source, bool agreed)
    {
        PdfDictionary? kept = agreed || (source is not null && pdfa.Contains(source)) ? source : null;
        foreach (PdfDictionary intent in pdfa)
        {
            if (!ReferenceEquals(intent, kept))
            {
                intent["S"] = PdfName.Get("GTS_PDFX");
            }
        }

        if (kept is null)
        {
            if (source is null)
            {
                PdfAWriter.AddOutputIntent(document, options.OutputIntentProfile, options.OutputCondition);
                kept = document.Catalog.Get<PdfArray>("OutputIntents")!.Select(i => i.Resolve()).OfType<PdfDictionary>()
                    .First(d => d.GetName("S")?.Value == "GTS_PDFA1");
            }
            else
            {
                kept = (PdfDictionary)source.Clone();
                kept["S"] = PdfName.Get("GTS_PDFA1");
                document.Catalog.Get<PdfArray>("OutputIntents")!.Add(document.Objects.Add(kept));
            }
        }

        PdfStream target = kept.Get<PdfStream>("DestOutputProfile")!;
        PdfReference reference = (PdfReference)kept["DestOutputProfile"]!;
        foreach (PdfDictionary intent in intents)
        {
            if (part >= 2)
            {
                intent.Remove("DestOutputProfileRef");
            }

            if (!intent.ContainsKey("DestOutputProfile") || ReferenceEquals(intent.Get<PdfStream>("DestOutputProfile"), target))
            {
                continue;
            }

            // An equal copy of the profile is pointed at the one kept; another profile cannot stay.
            if (intent.Get<PdfStream>("DestOutputProfile") is PdfStream other && SameBytes(other, target))
            {
                intent["DestOutputProfile"] = reference;
            }
            else
            {
                intent.Remove("DestOutputProfile");
                intent.Remove("DestOutputProfileRef");
            }
        }
    }

    /// <summary>Whether a profile can be the PDF/A intent's for the device colours the content paints with.</summary>
    private static bool Suits(PdfStream profile, ColorScan scan)
    {
        return Space(profile) is ("RGB" or "CMYK" or "GRAY") and string space && !(scan.UsesRgb && space != "RGB") && !(scan.UsesCmyk && space != "CMYK");
    }

    private static string? Space(PdfStream profile)
    {
        try
        {
            return ColorScan.ProfileSpace(profile.GetDecodedBytes());
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            return null;
        }
    }
}
