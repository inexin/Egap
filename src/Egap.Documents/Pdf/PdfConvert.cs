using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

using Egap.Pdf;


namespace Egap.Documents.Pdf;

/// <summary>The space between the page edges and the content, on each side.</summary>
/// <param name="Top">The top margin.</param>
/// <param name="Right">The right margin.</param>
/// <param name="Bottom">The bottom margin.</param>
/// <param name="Left">The left margin.</param>
public readonly record struct PageMargins(Length Top, Length Right, Length Bottom, Length Left)
{
    /// <summary>The same margin on every side.</summary>
    public static PageMargins All(Length margin) => new(margin, margin, margin, margin);

    /// <summary>One margin for the top and bottom and another for the left and right.</summary>
    public static PageMargins Symmetric(Length vertical, Length horizontal) => new(vertical, horizontal, vertical, horizontal);
}

/// <summary>How <see cref="PdfConvert"/> turns HTML, Markdown, DOCX, images, DjVu books, PostScript and XPS into PDF.</summary>
public sealed record PdfConvertOptions
{
    /// <summary>Gets the defaults: the input's own page size and margins, or A4 with 2 cm margins where it has none.</summary>
    public static PdfConvertOptions Default { get; } = new();

    /// <summary>
    /// Gets the page size every page is laid out on, in place of the input's own (a DOCX file's sections, an HTML
    /// <c>@page</c> rule); null (the default) to keep it.
    /// </summary>
    public PdfPageSize? PageSize { get; init; }

    /// <summary>Gets the page margins every page is laid out with, in place of the input's own; null (the default) to keep them.</summary>
    public PageMargins? Margins { get; init; }

    /// <summary>
    /// Gets the folder relative links to images and style sheets in HTML or Markdown given as text are read from; null
    /// (the default) to read none. Converting a file reads them from the file's own folder. Only files inside the folder
    /// are read, and nothing from the network.
    /// </summary>
    public string? BaseDirectory { get; init; }

    /// <summary>Gets the password of an encrypted DOCX file to convert; null (the default) for a file that is not encrypted.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// Gets an XSLT 1.0 style sheet that turns the input, XML of any vocabulary, into XSL-FO, which is then laid out; null
    /// (the default) to read the input by its kind. XML that names a style sheet in an <c>xml-stylesheet</c> instruction
    /// converts with this one, or with <see cref="ApplyStylesheetInstruction"/> on.
    /// </summary>
    public XslFoStylesheet? Stylesheet { get; init; }

    /// <summary>Gets the values of the style sheet's top-level parameters, by name; none by default.</summary>
    public IReadOnlyDictionary<string, string>? StylesheetParameters { get; init; }

    /// <summary>
    /// Gets whether an <c>.xml</c> file is transformed by the XSLT style sheet its
    /// <c>&lt;?xml-stylesheet type="text/xsl" href="..."?&gt;</c> instruction names, read (with its includes and imports)
    /// from the input's folder, or from <see cref="BaseDirectory"/>. Off by default: converting such a file then fails
    /// unless <see cref="Stylesheet"/> is set. A style sheet is a program, so turn this on only for files you trust.
    /// </summary>
    public bool ApplyStylesheetInstruction { get; init; }

    /// <summary>
    /// Gets how a PostScript or EPS file is run: the pages to keep, the limits on its work and memory and what finds its
    /// missing fonts; null (the default) for <see cref="PdfPostScriptOptions.Default"/>. Its pages keep their own sizes, so the
    /// page size, margins, bands and table of contents do not apply; <see cref="Export"/>'s pages, stamps, optimizing and
    /// PDF/A do.
    /// </summary>
    public PdfPostScriptOptions? PostScript { get; init; }

    /// <summary>
    /// Gets how an XPS or OpenXPS file is converted: the pages to keep and whether links, the outline and the structure are
    /// carried over; null (the default) for <see cref="PdfXpsOptions.Default"/>. Its pages keep their own sizes, so the page
    /// size, margins, bands and table of contents do not apply; <see cref="Export"/>'s pages, stamps, optimizing and PDF/A do.
    /// </summary>
    public PdfXpsOptions? Xps { get; init; }

    /// <summary>
    /// Gets the header put in the top margin of every page, in place of the input's own headers and top margin boxes;
    /// null (the default) to keep those.
    /// </summary>
    public PageBand? Header { get; init; }

    /// <summary>
    /// Gets the footer put in the bottom margin of every page, in place of the input's own footers and bottom margin boxes;
    /// null (the default) to keep those.
    /// </summary>
    public PageBand? Footer { get; init; }

    /// <summary>
    /// Gets whether the PDF gets a table of contents built from the headings, at HTML's <c>&lt;nav data-toc&gt;</c>, a
    /// Markdown <c>[TOC]</c> paragraph or the start; <see cref="TableOfContentsMode.None"/> (the default) for none.
    /// </summary>
    public TableOfContentsMode TableOfContents { get; init; }

    /// <summary>
    /// Gets the letterhead put behind the text of every page (see <see cref="Section.SetLetterhead"/>): its first page on the
    /// document's first page, its other pages on the rest; null (the default) for none.
    /// </summary>
    public PdfLetterhead? Letterhead { get; init; }

    /// <summary>
    /// Gets the PDF files whose pages follow the document, each page at its own size with its form fields and links (see
    /// <see cref="DocumentBuilder.AppendPdf(string, PdfAppendOptions?)"/>); null (the default) for none.
    /// </summary>
    public IReadOnlyList<PdfAppendFile>? AppendPdfs { get; init; }

    /// <summary>Gets the PDF/A level to write; <see cref="PdfAConformance.None"/> (the default) for none.</summary>
    public PdfAConformance Conformance { get; init; }

    /// <summary>
    /// Gets whether an image converted to PDF that carries a georeference, such as a GeoTIFF, keeps its coordinates as a
    /// geospatial viewport, as <see cref="PdfImagePageOptions.KeepGeoReference"/> says, and so does such a picture in a
    /// converted document (<see cref="PdfExportOptions.KeepGeoReference"/>). Defaults to true.
    /// </summary>
    public bool KeepGeoReference { get; init; } = true;

    /// <summary>Gets whether the PDF is tagged for accessibility. Defaults to false.</summary>
    public bool Tagged { get; init; }

    /// <summary>Gets whether a DOCX of the document is embedded as the PDF's source, as <see cref="PdfExportOptions.EmbedSource"/> says; not with a page range in <see cref="Export"/> that leaves pages out. Defaults to false.</summary>
    public bool EmbedSource { get; init; }

    /// <summary>
    /// Gets the rest of the export settings (outline, links, layout and save options); null for the defaults.
    /// <see cref="Conformance"/>, <see cref="Tagged"/> and <see cref="EmbedSource"/> are taken from these options when they are set here.
    /// </summary>
    public PdfExportOptions? Export { get; init; }

    internal PdfExportOptions ExportOptions()
    {
        PdfExportOptions export = Export ?? PdfExportOptions.Default;
        return export with
        {
            Conformance = Conformance != PdfAConformance.None ? Conformance : export.Conformance,
            Tagged = Tagged || export.Tagged,
            EmbedSource = EmbedSource || export.EmbedSource,
            KeepGeoReference = KeepGeoReference && export.KeepGeoReference,
        };
    }
}

/// <summary>
/// One-line conversions to PDF: HTML, Markdown, DOCX, images, DjVu books, PostScript and XPS in, a PDF file or an open <see cref="PdfDocument"/> out.
/// Each reads the input with Egap.Documents, lays it out and exports it as <see cref="PdfExport"/> does.
/// </summary>
/// <example>
/// <code>
/// PdfConvert.FromHtml("&lt;h1&gt;Invoice&lt;/h1&gt;&lt;p&gt;Total: 120 EUR&lt;/p&gt;", "invoice.pdf",
///     new PdfConvertOptions { PageSize = PdfPageSize.A4, Margins = PageMargins.All(Length.Mm(20)) });
/// PdfConvert.FromFile("report.docx", "report.pdf");
/// </code>
/// </example>
public static partial class PdfConvert
{
    /// <summary>
    /// Makes a PDF of a file: DOCX (and DOTX, DOCM), HTML, Markdown and any other format <see cref="Document.Load(string)"/>
    /// reads are laid out; an image file (JPEG, PNG, TIFF, WebP, GIF and the other formats Egami reads) becomes one page per
    /// frame; a DjVu book becomes its pages as <see cref="PdfDocument.FromDjVu(string, PdfDjVuOptions?, CancellationToken)"/>
    /// makes them, at their own sizes; a PostScript or EPS file is run as <see cref="PdfConvertOptions.PostScript"/> says and
    /// becomes the pages it shows, as
    /// <see cref="PdfDocument.FromPostScript(string, PdfPostScriptOptions?, CancellationToken)"/> makes them, with what it did not
    /// keep in <see cref="PdfDocument.Warnings"/>; an XPS or OpenXPS file, told by its content whatever it is named, becomes
    /// its pages as <see cref="PdfDocument.FromXps(string, PdfXpsOptions?, CancellationToken)"/> makes them, as
    /// <see cref="PdfConvertOptions.Xps"/> says. HTML and Markdown read their images from the file's own folder. HTML needs the
    /// Egap.Documents.Html package and <c>HtmlFormat.Register()</c>, Markdown the Egap.Documents.Markdown package and
    /// <c>MarkdownFormat.Register()</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="DocumentException">The file is not a document or image Egap can read.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static PdfDocument FromFile(string path, PdfConvertOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= PdfConvertOptions.Default;
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string extension = Path.GetExtension(path).ToUpperInvariant();
        Document document;
        Bands bands = new(path, null, null);
        string? named = options.Stylesheet is null && extension == ".XML" ? XslFoFormat.StylesheetInstruction(File.ReadAllBytes(path)) : null;
        if (named is not null && !options.ApplyStylesheetInstruction)
        {
            throw new DocumentException($"The file names a style sheet ({named}), which was not run. Set PdfConvertOptions.ApplyStylesheetInstruction to run it, or pass a style sheet as PdfConvertOptions.Stylesheet.");
        }

        if (options.Stylesheet is not null || named is not null)
        {
            // XML turned into XSL-FO: the style sheet given, or the one the file names, read from the file's folder only.
            XslFoLoadOptions xml = XslFoLoadOptions.InFolder(options.BaseDirectory ?? folder);
            document = XslFoFormat.Load(path, new XslFoLoadOptions
            {
                BaseUri = xml.BaseUri,
                ResourceResolver = xml.ResourceResolver,
                Stylesheet = options.Stylesheet,
                StylesheetParameters = options.StylesheetParameters,
                ApplyStylesheetInstruction = named is not null,
            });
            return ToPdf(document, options, bands);
        }

        if (extension is ".XPS" or ".OXPS" || IsXps(path))
        {
            // Before the extensions: an XPS file under another name is still a package of fixed pages.
            return FromXps(path, options);
        }

        switch (extension)
        {
            case ".HTML" or ".HTM" or ".XHTML":
                // HTML comes from its add-on, once registered; its images and style sheets are read from the file's folder only.
                string root = options.BaseDirectory ?? folder;
                document = DocumentFormatRegistry.FolderReaderFor(DocumentFormatKind.Html)!(path, root);
                bands = new Bands(path, root, options.Header?.HtmlContent is null && options.Footer?.HtmlContent is null ? null : File.ReadAllText(path));
                break;
            case ".MD" or ".MARKDOWN" or ".MDOWN" or ".MKD":
                // Markdown comes from its add-on, once registered; its images are read from the file's folder only.
                document = DocumentFormatRegistry.FolderReaderFor(DocumentFormatKind.Markdown)!(path, options.BaseDirectory ?? folder);
                break;
            case ".DOCX" or ".DOTX" or ".DOCM" or ".DOTM":
                document = DocxFormat.Load(path, new DocxLoadOptions { Password = options.Password });
                break;
            case ".FO" or ".XSLFO" or ".FOB":
                // XSL-FO's graphics are read from the file's folder only.
                document = XslFoFormat.Load(path, XslFoLoadOptions.InFolder(options.BaseDirectory ?? folder));
                break;
            case ".DJVU" or ".DJV":
                // A DjVu book keeps its pages' sizes and layers; an indirect one is read from beside its index.
                return Finished(PdfDocument.FromDjVu(path), options, "DjVu book's");
            case ".PS" or ".EPS" or ".EPSF" or ".EPSI":
                return FromPostScript(File.ReadAllBytes(path), options);
            default:
                byte[] bytes = File.ReadAllBytes(path);
                if (IsPostScript(bytes))
                {
                    // Before images: Egami reads an EPS file's preview as one.
                    return FromPostScript(bytes, options);
                }

                if (IsImage(bytes))
                {
                    return FromImages([bytes], options);
                }

                if (bytes is [(byte)'A', (byte)'T', (byte)'&', (byte)'T', (byte)'F', (byte)'O', (byte)'R', (byte)'M', _, _, _, _, (byte)'D', (byte)'J', (byte)'V', (byte)'U' or (byte)'M', ..])
                {
                    return Finished(PdfDocument.FromDjVu(path), options, "DjVu book's");
                }

                document = Document.Load(path, new DocumentLoadOptions { Password = options.Password });
                break;
        }

        return ToPdf(document, options, bands);
    }

    /// <summary>Converts a file to a PDF file, as <see cref="FromFile(string, PdfConvertOptions?)"/> reads it.</summary>
    /// <exception cref="ArgumentException">A path is empty.</exception>
    /// <exception cref="DocumentException">The file is not a document or image Egap can read.</exception>
    public static void FromFile(string inputPath, string outputPath, PdfConvertOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        using PdfDocument pdf = FromFile(inputPath, options);
        pdf.Save(outputPath, options?.Export?.Save);
    }

    /// <summary>
    /// A page for each image file, as <see cref="PdfDocument.FromImages(IEnumerable{string}, PdfImagePageOptions?)"/>
    /// makes them, fitted onto <see cref="PdfConvertOptions.PageSize"/> within the margins when one is given. The export's
    /// page range, stamps, optimizing and PDF/A then apply.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="paths"/> is null.</exception>
    public static PdfDocument FromImages(IEnumerable<string> paths, PdfConvertOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return FromImages(paths.Select(p => (ReadOnlyMemory<byte>)File.ReadAllBytes(p)), options);
    }

    /// <summary>
    /// Makes a PDF of a document already read, as <see cref="FromFile(string, PdfConvertOptions?)"/> does a file's: the page size,
    /// margins, table of contents, text header and footer, PDF/A and the rest of <paramref name="options"/> apply. For a document
    /// read with options of its own format, such as an e-mail message with its attachments drawn. The document is not
    /// changed: the options are set on a copy of it.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static PdfDocument FromDocument(Document document, PdfConvertOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= PdfConvertOptions.Default;
        bool changes = options.TableOfContents != TableOfContentsMode.None || options.Header is not null || options.Footer is not null || options.PageSize is not null
            || options.Margins is not null || options.Letterhead is not null || options.AppendPdfs is { Count: > 0 };

        // The options are set on a copy: the caller's document stays as it was.
        return ToPdf(changes ? document.CloneForExport() : document, options, new Bands(document.FileName, null, null));
    }

    /// <summary>Lays a document out on the options' page size and margins and exports it.</summary>
    internal static PdfDocument ToPdf(Document document, PdfConvertOptions options, Bands bands = default) =>
        ToPdf(document, options, bands, CancellationToken.None);

    /// <summary>Lays a document out on the options' page size and margins and exports it, checking <paramref name="cancellationToken"/>.</summary>
    internal static PdfDocument ToPdf(Document document, PdfConvertOptions options, Bands bands, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TableOfContentsPlacement.Apply(document, options.TableOfContents);
        if (options.Header is not null || options.Footer is not null)
        {
            PageBandContext context = new(document, bands.File, bands.Folder, bands.Source is null ? null : StyleSheets(bands.Source), bands.ReadHtml);
            options.Header?.Apply(document, header: true, context);
            options.Footer?.Apply(document, header: false, context);
        }

        foreach (Section section in document.Sections)
        {
            if (options.PageSize is { } size)
            {
                section.PageSetup.PageWidth = size.Width;
                section.PageSetup.PageHeight = size.Height;
                section.PageSetup.Orientation = size.Width > size.Height ? PageOrientation.Landscape : PageOrientation.Portrait;
            }

            if (options.Margins is { } margins)
            {
                section.PageSetup.MarginTop = margins.Top;
                section.PageSetup.MarginRight = margins.Right;
                section.PageSetup.MarginBottom = margins.Bottom;
                section.PageSetup.MarginLeft = margins.Left;
            }
        }

        if (options.Letterhead is { } letterhead)
        {
            // The first page of the document gets the first page's letterhead; the sections after it, the others'.
            PdfLetterhead later = new(letterhead.OtherPages ?? letterhead.FirstPage);
            for (int i = 0; i < document.Sections.Count; i++)
            {
                document.Sections[i].SetLetterhead(i == 0 ? letterhead : later);
            }
        }

        if (options.AppendPdfs is { Count: > 0 } appends)
        {
            DocumentBuilder builder = new(document);
            foreach (PdfAppendFile append in appends)
            {
                builder.AppendPdf(append.Path, append.Options);
            }
        }

        return document.ToPdf(options.ExportOptions(), cancellationToken);
    }

    /// <summary>
    /// Where a document came from, for the placeholders and the style sheets of HTML bands: its file, the folder HTML bands
    /// read images from (none when null), its HTML, and how bands' HTML is read when not through the format registry.
    /// </summary>
    internal readonly record struct Bands(string? File, string? Folder, string? Source, Func<string, string?, Document>? ReadHtml = null);

    /// <summary>The style and style sheet link elements of an HTML source, for a band to be styled as the page is.</summary>
    private static string StyleSheets(string html)
    {
        return string.Concat(StyleElements().Matches(html).Select(m => m.Value));
    }

    [GeneratedRegex(@"<style\b[^>]*>.*?</style\s*>|<link\b[^>]*\bstylesheet\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleElements();

    /// <summary>
    /// Whether a file is PostScript by its bytes: <c>%!PS</c> or a DOS EPS header, after the end-of-file character or the PJL
    /// commands printer drivers send first.
    /// </summary>
    internal static bool IsPostScript(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [4, ..])
        {
            bytes = bytes[1..];
        }

        return ImageData.GuessContentType(bytes) == "application/postscript"
            || (bytes.StartsWith("\u001b%-12345X"u8) && bytes[..Math.Min(bytes.Length, 16384)].IndexOf("%!PS"u8) > 0);
    }

    /// <summary>The pages a PostScript program shows, then what the export options ask of a finished PDF: stamps, optimizing and PDF/A.</summary>
    private static PdfDocument FromPostScript(byte[] bytes, PdfConvertOptions options)
    {
        PdfExportOptions export = options.ExportOptions();
        PdfPostScriptOptions run = options.PostScript ?? PdfPostScriptOptions.Default;
        PdfDocument pdf = PdfDocument.FromPostScript(bytes, run.Pages is null && export.Pages is { } pages ? run with { Pages = pages } : run);
        try
        {
            if (pdf.Pages.Count == 0)
            {
                PdfWarning? stopped = pdf.Warnings.FirstOrDefault(w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
                string message = stopped is null ? "The PostScript program shows no page." : "The PostScript program showed no page: " + stopped.Message;
                throw stopped?.Code == PdfWarningCode.PostScriptLimitReached ? new DocumentLimitException(message) : new DocumentException(message);
            }

            Finish(pdf, export, "PostScript file's");
            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>An XPS document's pages, then what the export options ask of a finished PDF.</summary>
    private static PdfDocument FromXps(string path, PdfConvertOptions options)
    {
        PdfExportOptions export = options.ExportOptions();
        PdfXpsOptions convert = options.Xps ?? PdfXpsOptions.Default;
        PdfDocument pdf = PdfDocument.FromXps(path, convert.Pages is null && export.Pages is { } pages ? convert with { Pages = pages } : convert);
        try
        {
            Finish(pdf, export, "XPS document's");
            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>Pages made from pictures, then the page range, stamps, optimizing and PDF/A the export options ask for.</summary>
    private static PdfDocument Finished(PdfDocument pdf, PdfConvertOptions options, string whose)
    {
        try
        {
            PdfExportOptions export = options.ExportOptions();
            if (export.Pages is { } range)
            {
                Keep(pdf, range);
            }

            Finish(pdf, export, whose);
            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>Leaves the pages <paramref name="range"/> chooses, in its order, each once.</summary>
    private static void Keep(PdfDocument pdf, PdfPageRange range)
    {
        List<PdfPage> chosen = [.. range.Resolve(pdf.Pages.Count).Distinct().Select(i => pdf.Pages[i])];
        if (chosen.Count == 0)
        {
            throw new ArgumentException($"The page range '{range}' chooses none of the {pdf.Pages.Count} pages.", nameof(range));
        }

        HashSet<PdfPage> kept = [.. chosen];
        for (int i = pdf.Pages.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(pdf.Pages[i]))
            {
                pdf.Pages.RemoveAt(i);
            }
        }

        for (int i = 0; i < chosen.Count; i++)
        {
            if (pdf.Pages[i] != chosen[i])
            {
                pdf.Pages.Move(pdf.Pages.IndexOf(chosen[i]), i);
            }
        }
    }

    /// <summary>The stamps, optimizing and PDF/A the export options ask of pages that were not laid out here.</summary>
    private static void Finish(PdfDocument pdf, PdfExportOptions export, string whose)
    {
        ExportPages.Stamp(pdf, export.Stamps, export.Conformance, export.UniversalAccessibility,
            () => new Layout.FontProvider(new Document(), export.Layout?.Fonts).Resolve(null, default).Typeface, null);
        if (export.Optimize is { } optimize)
        {
            pdf.Optimize(optimize);
        }

        if (export.Conformance != PdfAConformance.None && PdfAConverter.Convert(pdf, export.Conformance) is { Succeeded: false } report)
        {
            throw new DocumentException($"The {whose} pages cannot meet PDF/A-{export.Conformance.ToString()[4..]}: {string.Join("; ", report.Unmet.Take(3).Select(i => i.Description))}");
        }
    }

    /// <summary>
    /// Whether a file is an XPS or OpenXPS document by what it holds: a ZIP package whose relationships name a fixed document
    /// sequence (ECMA-388 9.1.1).
    /// </summary>
    internal static bool IsXps(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        using FileStream file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        if (file.ReadAtLeast(magic, 4, throwOnEndOfStream: false) < 4 || !magic.SequenceEqual("PK\u0003\u0004"u8))
        {
            return false;
        }

        try
        {
            file.Position = 0;
            using ZipArchive zip = new(file, ZipArchiveMode.Read);

            // The package's relationships, whole or in interleaved pieces; a few kilobytes at most.
            using MemoryStream relationships = new();
            byte[] buffer = new byte[4096];
            foreach (ZipArchiveEntry entry in zip.Entries
                .Where(e => e.FullName.Equals("_rels/.rels", StringComparison.OrdinalIgnoreCase) || e.FullName.StartsWith("_rels/.rels/[", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                using Stream part = entry.Open();
                int read;
                while ((read = part.Read(buffer)) > 0 && relationships.Length < 1 << 20)
                {
                    relationships.Write(buffer, 0, read);
                }
            }

            if (relationships.Length == 0)
            {
                return false;
            }

            relationships.Position = 0;
            return XDocument.Load(relationships).Root!.Elements()
                .Any(r => (string?)r.Attribute("Type") is "http://schemas.microsoft.com/xps/2005/06/fixedrepresentation" or "http://schemas.openxps.org/oxps/v1.0/fixedrepresentation");
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or NotSupportedException)
        {
            return false;
        }
    }

    private static PdfDocument FromImages(IEnumerable<ReadOnlyMemory<byte>> images, PdfConvertOptions? options)
    {
        PdfImagePageOptions pages = new()
        {
            PageSize = options?.PageSize,
            Margin = options?.Margins is { } m ? Math.Max(Math.Max(m.Top, m.Bottom), Math.Max(m.Left, m.Right)) : 0,
            KeepGeoReference = options?.KeepGeoReference ?? true,
        };
        PdfDocument pdf = PdfDocument.FromImages(images, pages);
        return options is null ? pdf : Finished(pdf, options, "images'");
    }

    /// <summary>A file's bytes when it lies inside the folder; null for anything outside it, missing or unreadable.</summary>
    internal static byte[]? ReadInside(string root, string path)
    {
        // The path comes from a document's link, which may hold what no file name can.
        try
        {
            if (FullPathIn(root, path) is not { } full)
            {
                return null;
            }

            string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && File.Exists(full)
                ? File.ReadAllBytes(full)
                : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The full path of <paramref name="path"/> taken from the folder <paramref name="root"/> (itself a full path); null, on
    /// Windows, for a path on a server or share the folder is not on, which is refused as written. Whether the full path lies
    /// inside the folder is the caller's to check.
    /// </summary>
    internal static string? FullPathIn(string root, string path, Func<string, string>? fullPath = null)
    {
        // Combine takes a rooted path as it is, so the joined path is the one to look at.
        string joined = Path.Combine(root, path);
        if (OperatingSystem.IsWindows() && joined is ['\\' or '/', '\\' or '/', ..]
            && !string.Equals(Path.GetPathRoot(joined), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return (fullPath ?? Path.GetFullPath)(joined);
    }

    private static bool IsImage(ReadOnlySpan<byte> bytes)
    {
        return bytes is [0xFF, 0xD8, 0xFF, ..]
            or [0x89, (byte)'P', (byte)'N', (byte)'G', ..]
            or [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..]
            or [(byte)'I', (byte)'I', 42, 0, ..]
            or [(byte)'M', (byte)'M', 0, 42, ..]
            or [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..]
            // "BM" alone starts many a text too: a bitmap's header has two reserved zero words and a known size of its own.
            || (bytes is [(byte)'B', (byte)'M', _, _, _, _, 0, 0, 0, 0, _, _, _, _, 12 or 16 or 40 or 52 or 56 or 64 or 108 or 124, 0, 0, 0, ..]);
    }
}
