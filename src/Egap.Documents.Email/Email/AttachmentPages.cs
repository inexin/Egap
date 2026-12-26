using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.Email;

/// <summary>
/// A message's attachments drawn after its body (<see cref="EmailAttachmentOptions.Draw"/>), each from a new page under a
/// heading with its name: a PDF page by page, a picture, a document Egap reads, plain text, or an attached message with its
/// own header block and attachments. What cannot be drawn is named in a warning and stays an attachment.
/// </summary>
internal static class AttachmentPages
{
    /// <summary>How deep attached messages are drawn inside each other; a message deeper than this is only listed.</summary>
    public const int MaxDepth = 8;

    /// <summary>The most PDF pages drawn for one message, its attached messages' included.</summary>
    private const int MaxPdfPages = 2000;

    private const string HeadingFont = "Calibri";

    /// <summary>The room a page keeps above a drawn PDF page or picture for the heading, in points.</summary>
    private const double HeadingRoom = 40;

    /// <summary>What one message's drawing counts across its attached messages.</summary>
    internal sealed class Budget
    {
        public int PdfPages;
    }

    public static void Draw(Document document, EmailMessage message, EmailLoadOptions options, int depth, Budget budget, WarningCollector warnings)
    {
        foreach (EmailAttachment attachment in message.Attachments)
        {
            options.Limits.Cancellation.ThrowIfCancellationRequested();
            string name = attachment.FileName;
            try
            {
                if (!Add(document, attachment, options, depth, warnings, budget, out string? why))
                {
                    warnings.Add(ConversionWarningKind.AttachmentNotShown, $"The attachment \"{name}\" is not drawn: {why}");
                }
            }
            catch (Exception e) when (e is DocumentException or NotSupportedException or InvalidDataException or ArgumentException
                or Egap.Pdf.PdfException or Egami.EgamiException or FormatException or OverflowException)
            {
                warnings.Add(ConversionWarningKind.AttachmentNotShown, $"The attachment \"{name}\" is not drawn: {Reason(e)}");
            }
        }
    }

    private static string Reason(Exception e) => e switch
    {
        DocumentPasswordException or Egap.Pdf.PdfPasswordException => "it is encrypted with a password.",
        DocumentLimitException or Egap.Pdf.PdfLimitException => "it is past a limit (" + e.Message.TrimEnd('.') + ").",
        NotSupportedException => e.Message,
        _ => "it cannot be read (" + e.Message.TrimEnd('.') + ").",
    };

    /// <summary>Draws one attachment; false, with why, when it is of a kind Egap does not draw.</summary>
    private static bool Add(Document document, EmailAttachment attachment, EmailLoadOptions options, int depth, WarningCollector warnings,
        Budget budget, out string? why)
    {
        why = null;
        EmailMessage? inner = attachment.Message;

        // An attached message is drawn from what was read of it; its bytes are not asked for.
        byte[] data = inner is null ? attachment.Data.ToArray() : [];
        if (inner is null && IsMessageFile(attachment, data))
        {
            inner = EmailFormat.ReadMessage(data, new EmailLoadOptions { Limits = options.Limits });
        }

        if (inner is not null)
        {
            if (depth + 1 > MaxDepth)
            {
                why = $"attached messages are drawn {MaxDepth} deep at most.";
                return false;
            }

            Document drawn = EmailDocument.Build(inner, options, depth + 1, budget, out IReadOnlyList<ConversionWarning> innerWarnings);
            foreach (ConversionWarning warning in innerWarnings)
            {
                for (int i = 0; i < warning.Count; i++)
                {
                    warnings.Add(warning.Kind, warning.Message);
                }
            }

            Append(document, drawn, attachment.FileName);
            return true;
        }

        if (IsPdf(attachment, data))
        {
            return AddPdf(document, attachment, data, budget, out why);
        }

        string type = ImageData.GuessContentType(data);
        if (type.StartsWith("image/", StringComparison.Ordinal) && type != "image/x-wmf")
        {
            Section section = NewSection(document, attachment.FileName);
            (double width, double height) = type is "image/svg+xml" or "image/x-emf" ? (0d, 0d) : ImageSize.Intrinsic(data);
            (double boxWidth, double boxHeight) = Box(section);
            if (width <= 0 || height <= 0)
            {
                (width, height) = (boxWidth, boxWidth * 3 / 4);
            }

            double scale = Math.Min(1, Math.Min(boxWidth / width, (boxHeight - HeadingRoom) / height));
            Paragraph paragraph = section.Body.AddParagraph();
            Single(paragraph);
            paragraph.AddPicture(new ImageData(data, type), width * scale, height * scale);
            return true;
        }

        if (Loaded(attachment, data, options) is { } loaded)
        {
            Append(document, loaded, attachment.FileName);
            return true;
        }

        why = "Egap does not read its format.";
        return false;
    }

    /// <summary>A PDF attachment, each page a picture fitted to the page, the first under the heading.</summary>
    private static bool AddPdf(Document document, EmailAttachment attachment, byte[] data, Budget budget, out string? why)
    {
        why = null;
        List<(double Width, double Height)> sizes = [];
        using (Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(data))
        {
            foreach (Egap.Pdf.PdfPage page in pdf.Pages)
            {
                Egap.Pdf.PdfRectangle crop = page.CropBox;
                (double width, double height) = (Math.Abs(crop.Width), Math.Abs(crop.Height));
                sizes.Add(page.Rotate % 180 == 0 ? (width, height) : (height, width));
            }
        }

        if (sizes.Count == 0)
        {
            why = "the PDF has no pages.";
            return false;
        }

        if (budget.PdfPages + sizes.Count > MaxPdfPages)
        {
            why = $"a message's attachments draw {MaxPdfPages} PDF pages at most.";
            return false;
        }

        budget.PdfPages += sizes.Count;
        Section section = NewSection(document, attachment.FileName);
        (double boxWidth, double boxHeight) = Box(section);
        for (int i = 0; i < sizes.Count; i++)
        {
            (double width, double height) = sizes[i];
            if (!(width > 0 && height > 0 && double.IsFinite(width + height)))
            {
                (width, height) = (612, 792);
            }

            double scale = Math.Min(boxWidth / width, (boxHeight - HeadingRoom) / height);
            Paragraph paragraph = section.Body.AddParagraph();
            paragraph.Format.SpaceBefore = 0;
            paragraph.Format.SpaceAfter = 0;
            paragraph.Format.Alignment = ParagraphAlignment.Center;
            Single(paragraph);
            if (i > 0)
            {
                paragraph.Format.PageBreakBefore = true;
            }

            // Every page shares the attachment's bytes, so the file is opened once to draw them all.
            paragraph.AddPicture(new ImageData(data, i == 0 ? "application/pdf" : $"application/pdf; page={i + 1}"), width * scale, height * scale);
        }

        return true;
    }

    /// <summary>The attachment read as a document, or null when Egap does not read its format.</summary>
    private static Document? Loaded(EmailAttachment attachment, byte[] data, EmailLoadOptions options)
    {
        string extension = Path.GetExtension(attachment.FileName).ToLowerInvariant();
        DocumentFormatKind kind;
        using (MemoryStream probe = new(data, writable: false))
        {
            kind = Document.Identify(probe, attachment.FileName);
        }

        DocumentLoadOptions load = new() { Limits = options.Limits };
        if (extension is ".csv" or ".tsv" || attachment.ContentType is "text/csv" or "text/tab-separated-values")
        {
            // A table of values reads best as the text it is, as a mail reader's preview shows it.
            return HtmlFormat.Parse(EmailDocument.TextAsHtml(Text(data, attachment.Charset)), out _, new HtmlLoadOptions { Limits = options.Limits });
        }

        switch (kind)
        {
            case DocumentFormatKind.Docx or DocumentFormatKind.Doc or DocumentFormatKind.MacWord or DocumentFormatKind.Rtf or DocumentFormatKind.Odt or DocumentFormatKind.Epub
                or DocumentFormatKind.Mhtml or DocumentFormatKind.Xlsx or DocumentFormatKind.Pptx or DocumentFormatKind.Ppt or DocumentFormatKind.Odp:
                {
                    using MemoryStream stream = new(data, writable: false);
                    return Document.Load(stream, out _, load);
                }

            // Text formats go by what the attachment says it is, not by its first bytes, which any text would pass.
            case DocumentFormatKind.Html when extension is ".html" or ".htm" or ".xhtml" || attachment.ContentType is "text/html" or "application/xhtml+xml":
                // A byte order mark or the part's charset says how the page is encoded; else the page's own meta charset does.
                return ByteOrderMark(data) is null && Named(attachment.Charset) is null
                    ? HtmlFormat.Load(data, out _, new HtmlLoadOptions { Limits = options.Limits })
                    : HtmlFormat.Parse(Text(data, attachment.Charset), out _, new HtmlLoadOptions { Limits = options.Limits });

            case DocumentFormatKind.Markdown or DocumentFormatKind.Text or DocumentFormatKind.Html
                when extension is ".txt" or ".text" or ".log" or ".csv" or ".md" || attachment.ContentType.StartsWith("text/", StringComparison.Ordinal):
                return HtmlFormat.Parse(EmailDocument.TextAsHtml(Text(data, attachment.Charset)), out _, new HtmlLoadOptions { Limits = options.Limits });

            default:
                return null;
        }
    }

    /// <summary>
    /// A text attachment's text: as its byte order mark says, else in the charset its part names, else UTF-8 when the bytes
    /// are valid UTF-8, else windows-1252.
    /// </summary>
    private static string Text(byte[] data, string? charset)
    {
        System.Text.Encoding encoding = ByteOrderMark(data) ?? Named(charset)
            ?? (System.Text.Unicode.Utf8.IsValid(data) ? System.Text.Encoding.UTF8 : Html.MimeInput.CodePage(1252) ?? System.Text.Encoding.Latin1);
        string text = encoding.GetString(data);
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    /// <summary>The encoding a byte order mark at the start names, or null.</summary>
    private static System.Text.Encoding? ByteOrderMark(byte[] data) => data switch
    {
        [0xEF, 0xBB, 0xBF, ..] => System.Text.Encoding.UTF8,
        [0xFF, 0xFE, ..] => System.Text.Encoding.Unicode,
        [0xFE, 0xFF, ..] => System.Text.Encoding.BigEndianUnicode,
        _ => null,
    };

    /// <summary>The encoding a part's charset names, or null when it names none Egap knows; US-ASCII is left to be guessed.</summary>
    private static System.Text.Encoding? Named(string? charset) =>
        charset is { Length: > 0 } && !charset.Trim().Trim('"').Equals("us-ascii", StringComparison.OrdinalIgnoreCase) ? Html.MimeInput.Charset(charset) : null;

    private static bool IsPdf(EmailAttachment attachment, byte[] data) =>
        data.AsSpan(0, Math.Min(data.Length, 1024)).IndexOf("%PDF-"u8) >= 0
        && (attachment.ContentType is "application/pdf" or "application/x-pdf" || attachment.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || data.AsSpan().StartsWith("%PDF-"u8));

    private static bool IsMessageFile(EmailAttachment attachment, byte[] data) =>
        (attachment.ContentType is "message/rfc822" or "application/vnd.ms-outlook"
            || attachment.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)
            || attachment.FileName.EndsWith(".msg", StringComparison.OrdinalIgnoreCase))
        && data.Length > 0;

    /// <summary>A new section for an attachment, on a new page with the message's page setup, starting with its heading.</summary>
    private static Section NewSection(Document document, string name)
    {
        Section section = document.Sections.Count > 0 ? document.Sections[0].Clone(deep: false) : new Section(document);
        section.PageSetup.SectionStart = SectionStart.NewPage;
        OwnStories(document, section);
        document.Sections.Add(section);
        section.Body.Blocks.Add(Heading(document, name));
        return section;
    }

    /// <summary>Another document's sections after the message's, the first under the attachment's heading and on a new page.</summary>
    private static void Append(Document document, Document attached, string name)
    {
        if (attached.Sections.Count == 0)
        {
            NewSection(document, name);
            return;
        }

        // One context for all sections, so a list that runs over them stays one list and each style is copied once.
        CloneContext context = new(document);
        SourceLook.Keep(attached, document, context);
        bool first = true;
        foreach (Section source in attached.Sections)
        {
            Section copy = (Section)source.CloneInto(context, deep: true, finish: false);
            if (first)
            {
                copy.PageSetup.SectionStart = SectionStart.NewPage;
                copy.Body.Blocks.Insert(0, Heading(document, name));
                OwnStories(document, copy);
                first = false;
            }

            document.Sections.Add(copy);
        }

        context.Finish();
    }

    /// <summary>
    /// Gives an attachment's first section an empty header or footer for each kind it lacks and an earlier section has, so its
    /// pages do not show the message's or another attachment's.
    /// </summary>
    private static void OwnStories(Document document, Section section)
    {
        foreach (Section earlier in document.Sections)
        {
            foreach (HeaderFooter story in earlier.HeadersFooters)
            {
                // A last page's header or footer is never taken from an earlier section.
                if (story.Kind is not (HeaderFooterKind.HeaderLast or HeaderFooterKind.FooterLast))
                {
                    section.HeadersFooters.GetOrAdd(story.Kind);
                }
            }
        }
    }

    /// <summary>Single line spacing, so a picture's line is no taller than the picture where the message's style spaces lines out.</summary>
    private static void Single(Paragraph paragraph)
    {
        paragraph.Format.LineSpacingRule = LineSpacingRule.Multiple;
        paragraph.Format.LineSpacing = 1;
    }

    /// <summary>The attachment's heading: its name in bold over a thin rule.</summary>
    private static Paragraph Heading(Document document, string name)
    {
        Paragraph heading = new(document);
        heading.Format.SpaceBefore = 0;
        heading.Format.SpaceAfter = 12;
        heading.Format.KeepWithNext = true;
        heading.Format.BorderBottom = new Border(BorderStyle.Single, 1, DocumentColor.FromRgb(new Rgba8(0, 0, 0, 255)), 1);
        heading.AddRun(name, new RunFormat
        {
            Bold = true,
            Size = 12,
            FontAscii = HeadingFont,
            FontHighAnsi = HeadingFont,
            Color = DocumentColor.FromRgb(new Rgba8(0, 0, 0, 255)),
        });
        return heading;
    }

    /// <summary>The width and height inside a section's margins, in points; Letter with 1-inch margins where it says nothing.</summary>
    private static (double Width, double Height) Box(Section section)
    {
        PageSetup setup = section.PageSetup;
        double width = (setup.PageWidth ?? 612) - (setup.MarginLeft ?? 72) - (setup.MarginRight ?? 72);
        double height = (setup.PageHeight ?? 792) - (setup.MarginTop ?? 72) - (setup.MarginBottom ?? 72);
        return (Math.Max(width, 72), Math.Max(height, 72 + HeadingRoom));
    }
}
