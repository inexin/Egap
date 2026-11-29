using Egami;
using Egami.Pixels;

using Egap.Cli.Host;
using Egap.Pdf;
using Egap.Presentations;

namespace Egap.Cli.Commands;

/// <summary>The directions of <c>egap convert</c> and <c>egap render</c> that draw a deck's slides, notes pages or handouts.</summary>
internal static class PresentationConvert
{
    /// <summary>What a deck prints: slides, notes pages or handouts.</summary>
    public static PresentationPdfContent Content(string? print) => print switch
    {
        null or "slides" => PresentationPdfContent.Slides,
        "notes" => PresentationPdfContent.NotesPages,
        "handouts" => PresentationPdfContent.Handouts,
        string other => throw new UsageException($"--print '{other}' is not slides, notes or handouts."),
    };

    /// <summary>The slides chosen, as PowerPoint's Save as PDF writes them.</summary>
    public static void ToPdf(EgapSession session, Presentation deck, string path, PresentationPdfContent content, int perPage, bool tagged, PdfAConformance conformance)
    {
        PresentationPdfOptions options = new() { Content = content, SlidesPerPage = perPage, Tagged = tagged, Conformance = conformance };
        Output.Write(session, path, stream => deck.SaveAsPdf(stream, options));
    }

    /// <summary>The slides chosen, or their notes pages or handout pages, one image or SVG file each.</summary>
    public static List<string> ToImages(EgapSession session, InputFile file, Presentation deck, List<Slide> slides, OutputTemplate template, string extension, PresentationPdfContent content, int perPage, double dpi, int? width)
    {
        if (template.IsStdout)
        {
            throw new UsageException("A deck's slides are written to one file each; give a folder or a template such as out/{name}-{page}.png.");
        }

        if (dpi is <= 0 or > 4800)
        {
            throw new UsageException("--dpi must be above 0 and at most 4800.");
        }

        if (extension == "svg" && content != PresentationPdfContent.Slides)
        {
            throw new UsageException("SVG is written for slides; give --print slides, or an image format for notes pages and handouts.");
        }

        SlideRenderOptions options = new() { Dpi = dpi, Width = width };
        List<string> written = [];
        if (content == PresentationPdfContent.Handouts)
        {
            HandoutOptions handout = new() { SlidesPerPage = perPage };
            int pages = deck.GetHandoutPageCount(handout);
            for (int page = 0; page < pages; page++)
            {
                session.Cancellation.ThrowIfCancellationRequested();
                string path = RenderCommand.PagePath(session, template, file, extension, page + 1);
                using Raster<Rgba8> image = deck.RenderHandoutPage(page, handout, options);
                Output.Write(session, path, stream => image.Save(stream, extension));
                written.Add(path);
            }

            return written;
        }

        foreach (Slide slide in slides)
        {
            session.Cancellation.ThrowIfCancellationRequested();
            string path = RenderCommand.PagePath(session, template, file, extension, deck.Slides.IndexOf(slide) + 1);
            if (extension == "svg")
            {
                Output.Write(session, path, stream => slide.SaveAsSvg(stream, options));
            }
            else
            {
                using Raster<Rgba8> image = content == PresentationPdfContent.NotesPages ? slide.RenderNotesPage(options) : slide.Render(options);
                Output.Write(session, path, stream => image.Save(stream, extension));
            }

            written.Add(path);
        }

        return written;
    }

    /// <summary>Checks a handout's slides per page: 1, 2, 3, 4, 6 or 9.</summary>
    public static int PerPage(int perPage) => perPage is 1 or 2 or 3 or 4 or 6 or 9 ? perPage
        : throw new UsageException($"--handout-slides {perPage} is not 1, 2, 3, 4, 6 or 9.");
}
