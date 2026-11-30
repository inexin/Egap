using Egap.Cli.Host;
using Egap.Documents;
using Egap.Pdf;
using Egap.Presentations;

namespace Egap.Cli.Commands;

/// <summary>What the commands that read decks share: telling a deck from other files, loading one and choosing its slides.</summary>
internal static class PresentationFiles
{
    /// <summary>Whether the file, by its contents and then its extension, is a PowerPoint deck (PPTX or PPT) or an OpenDocument presentation.</summary>
    public static bool IsDeck(string path)
    {
        PresentationDocument.Register();
        return File.Exists(path) && Document.Identify(path) is DocumentFormatKind.Pptx or DocumentFormatKind.Odp or DocumentFormatKind.Ppt;
    }

    /// <summary>The deck in an input, which must be a named file holding one.</summary>
    public static Presentation Load(InputFile file, string? password)
    {
        if (file.Path is null)
        {
            throw new UsageException("Decks are read from files, not standard input; give the file's name.");
        }

        if (!IsDeck(file.Path))
        {
            throw new UsageException($"{file.Display} is not a PPTX, PPTM, PPSX, PPSM, POTX, POTM, PPT, PPS, POT, ODP, OTP or FODP deck.");
        }

        return Presentation.Load(file.Path, new PresentationLoadOptions { Password = password });
    }

    /// <summary>
    /// Leaves the deck showing only the slides <paramref name="range"/> chooses, by number from 1 in the deck's order, and
    /// hidden ones only when <paramref name="hidden"/> says so: the others are marked hidden, which every output leaves out,
    /// so the slides keep their numbers. Returns the slides shown, in order.
    /// </summary>
    public static List<Slide> Choose(Presentation deck, PdfPageRange? range, bool hidden)
    {
        HashSet<int> chosen;
        try
        {
            chosen = [.. (range ?? PdfPageRange.All).Resolve(deck.Slides.Count)];
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new InvalidOperationException($"The slides '{range!.Text}' are not all in the deck, which has {deck.Slides.Count} slide{(deck.Slides.Count == 1 ? string.Empty : "s")}.");
        }

        List<Slide> shown = [];
        for (int i = 0; i < deck.Slides.Count; i++)
        {
            Slide slide = deck.Slides[i];
            bool show = chosen.Contains(i) && (hidden || !slide.Hidden);
            if (slide.Hidden == show)
            {
                slide.Hidden = !show;
            }

            if (show)
            {
                shown.Add(slide);
            }
        }

        return shown;
    }
}
