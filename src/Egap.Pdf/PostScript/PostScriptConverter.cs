using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>Runs a PostScript or EPS file on the PDF device and makes the document (<see cref="PdfDocument.FromPostScript(ReadOnlyMemory{byte}, PdfPostScriptOptions?, CancellationToken)"/>).</summary>
internal static class PostScriptConverter
{
    /// <summary>US Letter, the page a PostScript file gets when nothing sets one.</summary>
    private const double LetterWidth = 612, LetterHeight = 792;

    public static PdfDocument Convert(ReadOnlyMemory<byte> data, PdfPostScriptOptions options, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> program = PostScriptInfo.PostScriptOf(data);
        PostScriptInfo info = PostScriptInfo.Read(data);
        PdfDocument pdf = Create();
        try
        {
            PostScriptPdfDevice device = new(pdf);
            SizePage(device, info);
            PostScriptLimits limits = new() { MaxSteps = options.MaxSteps, MaxMemory = options.MaxMemory };
            PostScriptInterpreter interpreter = new(limits, cancellationToken) { Device = device };
            interpreter.InitGraphics();
            Run(interpreter, program, pdf);

            // The page being drawn when the program ended: kept when it has marks, as is an EPS file's one page.
            if (device.HasMarks || (info.IsEncapsulated && device.PageCount == 0))
            {
                device.TransmitPage();
            }

            foreach ((PdfWarningCode code, string message) in interpreter.Warnings)
            {
                pdf.Log.Add(code, message);
            }

            AddPages(pdf, device.Pages, options.Pages);
            if (info.Title is { Length: > 0 } title)
            {
                pdf.Metadata.Title = title;
            }

            if (info.Creator is { Length: > 0 } creator)
            {
                pdf.Metadata.Creator = creator;
            }

            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The first page's size: an EPS file's bounding box, fixed; for other files the bounding box when it starts at the
    /// origin (a page box), else US Letter, made larger when the box would not fit on it.
    /// </summary>
    private static void SizePage(PostScriptPdfDevice device, PostScriptInfo info)
    {
        PdfRectangle? box = info.HiResBoundingBox ?? info.BoundingBox;
        if (info.IsEncapsulated)
        {
            if (box is { } b)
            {
                device.SetPageSize(b.Width, b.Height, b.Left, b.Bottom);
            }

            device.FixedSize = true;
            return;
        }

        if (box is { } page && page.Width <= 1e5 && page.Height <= 1e5)
        {
            if (Math.Abs(page.Left) < 1 && Math.Abs(page.Bottom) < 1)
            {
                device.SetPageSize(page.Right, page.Top);
                return;
            }

            if (page.Left >= 0 && page.Bottom >= 0 && (page.Right > LetterWidth + 1 || page.Top > LetterHeight + 1))
            {
                device.SetPageSize(Math.Max(LetterWidth, page.Right), Math.Max(LetterHeight, page.Top));
                return;
            }
        }

        device.SetPageSize(LetterWidth, LetterHeight);
    }

    private static void Run(PostScriptInterpreter interpreter, ReadOnlyMemory<byte> program, PdfDocument pdf)
    {
        try
        {
            PostScriptJobResult result = interpreter.Run(program);
            if (!result.Succeeded)
            {
                pdf.Log.Add(PdfWarningCode.PostScriptError, result.Command is null
                    ? $"The PostScript program stopped with the error {result.ErrorName}; the pages it finished are kept."
                    : $"The PostScript program stopped with the error {result.ErrorName} in {result.Command}; the pages it finished are kept.");
            }
        }
        catch (PdfLimitException e)
        {
            pdf.Log.Add(PdfWarningCode.PostScriptLimitReached, e.Message + " It was stopped; the pages it finished are kept.");
        }
    }

    private static void AddPages(PdfDocument pdf, IReadOnlyList<PostScriptPdfDevice.PageRecord> pages, PdfPageRange? range)
    {
        IReadOnlyList<int> chosen = range is null ? [.. Enumerable.Range(0, pages.Count)] : range.Resolve(pages.Count);
        foreach (int index in chosen)
        {
            PostScriptPdfDevice.PageRecord record = pages[index];
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, record.Width, record.Height));
            page.Dictionary["Resources"] = record.Resources;
            if (record.Content.Length > 0)
            {
                PdfStream stream = new();
                stream.SetDecodedBytes(record.Content, compress: record.Content.Length > 64);
                page.Dictionary["Contents"] = pdf.Objects.Add(stream);
            }
        }
    }

    private static PdfDocument Create() => PdfDocument.Create();
}
