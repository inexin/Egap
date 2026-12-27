# PDF export and conversion

Egap.Documents saves documents as PDF and turns PDF pages back into documents, in namespace `Egap.Documents.Pdf`. HTML and
Markdown come from their add-on packages, Egap.Documents.Html and Egap.Documents.Markdown, which add `PdfConvert.FromHtml`,
`PdfConvert.FromMarkdown`, `PdfStamp.Html` and HTML page bands.

## Documents to PDF

A document saves as PDF with its links, outline and, when asked, tags for accessibility. PDF/A works the same way.
Tagged output marks each equation as a `Formula` whose alternate text is its linear form, such as `(a+b)/2`, and which
carries its MathML as an associated file, as PDF/UA-2 asks. A numbered heading is tagged as a heading, and merged and
header cells of a table say which rows and columns they cover.

```csharp
using Egap.Documents;
using Egap.Pdf;
using Egap.Documents.Pdf;

Document doc = Document.Load("report.docx");
doc.SaveAsPdf("report.pdf", new PdfExportOptions { Tagged = true, Conformance = PdfAConformance.PdfA2a });

Document page = HtmlFormat.Load("invoice.html");
page.SaveAsPdf("invoice.pdf");
```

`Save` takes the `PdfSaveOptions` the file is written with, such as a password and
[permissions](editing.md#passwords-and-permissions). Without them the PDF is not encrypted, so readers may print it at
full quality and copy its text.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document certificate = Document.Load("certificate.docx");
certificate.SaveAsPdf("certificate.pdf", new PdfExportOptions
{
    Save = new PdfSaveOptions
    {
        Encryption = PdfEncryption.Aes256("", "owner secret", PdfPermissions.All & ~PdfPermissions.Modify),
    },
});
```

A control in a header, a footer or a table's header row becomes a field on the first page that shows it; later pages show
its text.

With `FormFields`, HTML form controls and Word content controls become PDF form fields where they were laid out, each
named by its HTML name or Word tag and starting with its value. A value keeps its line breaks, and text deleted as a
tracked change is not part of it.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document form = HtmlFormat.Load("application.html");
form.SaveAsPdf("application.pdf", new PdfExportOptions { FormFields = true });
```

With `Comments = PdfCommentMode.Annotations`, the document's comments become PDF annotations any viewer shows and
edits, as Acrobat writes them: a highlight over the text each is about (a note icon where it is about no text) with its
author, date and text in a popup, replies threaded under it, and a resolved comment marked `Completed`.
`IncludeResolvedComments = false` leaves resolved comments out. The annotations print and have appearances, so PDF/A-2 and later
hold, and tagged output puts each in an `Annot` element. Reading the PDF back gives the comments again, on the words they
were about.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document draft = Document.Load("draft.docx");
draft.SaveAsPdf("draft-for-review.pdf", new PdfExportOptions { Comments = PdfCommentMode.Annotations, IncludeResolvedComments = false });
draft.SaveAsPdf("draft-printed.pdf", new PdfExportOptions { Comments = PdfCommentMode.Margin });
```

`PdfCommentMode.Margin` prints the comments instead, as Word prints a document showing markup: each page keeps its paper
size, its content is drawn smaller on the left by Word's rule (the page width over the width up to the right margin plus
the 266.45-point pane, about 75 % on A4 and Letter), and a grey pane on the right holds a balloon per comment, replies under
it, beside the line it is about, moved up or down only as far as the balloons around it need. The commented words are shaded in
their author's colour, the balloon starts "Commented [initials and number]:", and a dotted
line runs from the line to its balloon. When a page's balloons do not all fit, the first beside each line stays, as in Word, and the rest go to a Comments list at the end of the
document, each with its page number. Links and bookmarks follow the smaller page; form fields cannot be written with this
mode. In tagged output each balloon is a `Note` beside the paragraph its comment is in. With `RevisionBalloons`, tracked
changes share the pane (see [Print markup as Word does](#print-markup-as-word-does)).

### Pages, blank pages and stamps

`Pages` writes only some pages, chosen as `PdfPageRange` reads them (`"1-3,z"`, where `z` is the last page), counted as laid
out. `BlankPages = BlankPageMode.Omit` leaves out the blank pages the layout adds so a section starts on an odd or even page,
as Word does for odd and even page section breaks; a page the document itself leaves empty stays. The pages left keep their
printed numbers: page fields such as PAGE and NUMPAGES count the laid-out pages, and the PDF gets page labels so a viewer
shows the same numbers. Links, named destinations and outline entries that lead to a page left out are dropped. Each
laid-out page tells whether the layout added it with `PageLayout.IsInserted`.

A section's `PageSetup.ForcePageCount` adds a blank page at its end to make its page count, or its last page number, even
or odd, as XSL-FO's `force-page-count` asks. Blank pages the layout adds show the `HeaderBlank` and `FooterBlank` headers
and footers where a section has them, and a section's last page its `HeaderLast` and `FooterLast`; Word has none of these,
so DOCX, RTF and the other Word formats leave them out.

Tab leaders (`TabStop.Leader`) are drawn as Word draws them: the leader character in the tab's font, its cells on a grid
from the page's left edge at the character's width rounded to 1/600 inch, each wholly between the tab's start and the
text after it, so dots line up from line to line down a table of contents.

`Stamps` draws stamps on the new PDF after its pages, as `PdfDocument.Stamp` does: a watermark, page numbers, a Bates number,
an image or another page. They are page furniture, so tagged PDFs and PDF/UA stay valid, and `{page}` and `{total-pages}`
count the PDF's own pages. In PDF/A and PDF/UA a text stamp without a font takes the document's default font, so it is
embedded. PDF/A-1 has no transparency: a stamp less than fully opaque is drawn opaque, its colour blended toward white by
its opacity, and the layout warns `StampDrawnOpaque`.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document book = Document.Load("book.docx");
book.SaveAsPdf("book-screen.pdf", new PdfExportOptions
{
    Pages = PdfPageRange.Parse("1-20"),
    BlankPages = BlankPageMode.Omit,
    Stamps = [PdfStamp.Watermark("DRAFT"), PdfStamp.Text("Sheet {page} of {total-pages}") with { Anchor = StampAnchor.TopRight }],
});
```

`SheetPdfOptions` takes `Pages` and `Stamps` the same way for workbooks, counting pages in print order.

### Tracked changes

A document's tracked changes print as if accepted unless `RevisionView` says otherwise; the layout then warns
`ChangesAccepted` once. `RevisionView.Markup` prints a redline: inserted text underlined and deleted text struck through,
each in its author's colour (the first author red, then blue, as Word prints them, then green and five more), moved text
green with a double line, text whose formatting changed in its new look with a dotted underline, and a black bar in the
outside margin beside each changed line. Deleted paragraphs and rows keep their space. `RevisionView.Simple` prints the
text as if every change were accepted, with the change bars only (Word's Simple Markup). `RevisionView.Original` prints the
document as if every change were rejected. A document's own Show Markup choices (`DocumentSettings.MarkupVisibility`, DOCX
`w:revisionView`) are followed: with formatting hidden the formatting changes are not marked, and with insertions and
deletions hidden inserted text is plain and deleted text is left out; change bars mark only the changes shown, as in Word.

`RevisionBalloons` says which changes leave the text for balloons in the margin, as Word's Show Revisions in Balloons does:
`Revisions` takes deleted and moved-away text out of the lines, so they break as in the final text, and marks where it was
with a small triangle; `Formatting` does that for formatting changes only, which then lose their dotted underline;
`Inline` (the default) keeps everything in the text. The balloons are drawn in the pane beside the page that
`PdfCommentMode.Margin` uses, in one stack with the comments: "Deleted:", "Formatted:" (with Word's words for the change,
such as "Font: Bold" or "Centered") and "Moved up [1]:", each in its author's colour, with a dotted line to its place.
Only pages with balloons shrink. The same views are on
`LayoutOptions`, for pages, images and previews, and on the HTML, EPUB and Markdown save options, where a redline is
`<ins>` and `<del>` markup ([HTML](../formats/html.md#writing), [Markdown](../formats/markdown.md#writing)). In tagged output the marked-up text keeps its reading order and the
change bars are artifacts.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;

Document contract = Document.Load("contract-redline.docx");
contract.SaveAsPdf("contract-markup.pdf", new PdfExportOptions { RevisionView = RevisionView.Markup, Tagged = true });
contract.SaveAsPdf("contract-before.pdf", new PdfExportOptions { RevisionView = RevisionView.Original });
contract.SaveAsPdf("contract-balloons.pdf", new PdfExportOptions { RevisionView = RevisionView.Markup, RevisionBalloons = RevisionBalloons.Revisions });
contract.SaveAsPdf("contract-simple.pdf", new PdfExportOptions { RevisionView = RevisionView.Simple });
```

### Images and file size

Without options a picture goes into the PDF at its full size: a JPEG as it is stored, anything else lossless. `Optimize`
takes the presets of [`PdfDocument.Optimize`](pdf-tools.md#optimize) and applies them while the PDF is written. Each picture is
written once, after the last page is drawn, at the size its largest placement needs: above 1.5 times the preset's
resolution (Print 300, Ebook 150, Screen 96 dpi) it is downsampled with a bicubic filter, a photo is written as JPEG at
the preset's quality, a chart or screenshot stays lossless, and a black and white scan becomes JBIG2 or CCITT G4 (see
[Optimize](pdf-tools.md#optimize)). A JPEG already at
or under the target size and quality goes in with its samples untouched, its Huffman tables optimized. The parts of a
picture a crop hides are cut out of the samples, so they leave the file; a stored JPEG is cut only when the preset allows
lossy changes, and otherwise kept whole and clipped. `Lossless` changes no pixel. Duplicates are merged, fonts subset and
empty content removed afterwards, as `PdfDocument.Optimize` does; `ToPdf` returns a document whose
`LastOptimizeReport` lists every picture made smaller.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document brochure = Document.Load("brochure.docx");
brochure.SaveAsPdf("brochure-web.pdf", new PdfExportOptions { Optimize = PdfOptimizeOptions.Ebook });

using PdfDocument print = brochure.ToPdf(new PdfExportOptions { Optimize = PdfOptimizeOptions.Print with { JpegQuality = 90 } });
Console.WriteLine($"{print.LastOptimizeReport!.Images.Count} pictures made smaller");
print.Save("brochure-print.pdf");
```

This is faster than exporting and then optimizing, which writes every picture at full size, reads it back and writes it
again, and it can cut cropped parts away, which the optimizer on a finished PDF cannot tell from the rest.

## One-line conversions

`PdfConvert` turns HTML, Markdown, DOCX, images, DjVu books, PostScript (`.ps` and `.eps`) and XPS (`.xps` and `.oxps`) into
PDF in one call. A page size and margins in the options replace the input's own, except for DjVu, PostScript and XPS, whose
pages keep their size. Converting a file reads its images from the file's own folder; HTML or Markdown given as text reads them only
from `BaseDirectory`, and never from the network. Pages made from images and DjVu books also get the options' PDF/A level,
page range, stamps and optimizing. `FromDocument` leaves your document as it was. `FromFile` handles HTML and Markdown files once their add-on is
registered with `HtmlFormat.Register()` or `MarkdownFormat.Register()`.

```csharp
using Egap.Pdf;
using Egap.Documents.Pdf;

PdfConvert.FromFile("report.docx", "report.pdf");
PdfConvert.FromHtml("<h1>Invoice</h1><p>Total: 120 EUR</p>", "invoice.pdf", new PdfConvertOptions
{
    PageSize = PdfPageSize.A4,
    Margins = PageMargins.All(Length.Mm(20)),
    Conformance = PdfAConformance.PdfA3b,
});
using PdfDocument scans = PdfConvert.FromImages(["scan-1.jpg", "scan-2.png"], new PdfConvertOptions { PageSize = PdfPageSize.A4 });
scans.RenderPagesToFiles("thumbs/page-{page:00}.png", new PdfRenderOptions { Dpi = 72 });
```

`Header` and `Footer` put the same band on every page, in the top or bottom margin, in place of the input's own headers
and footers. A text band has up to three parts (left, middle and right); an HTML band is styled with the page's own style
sheets. Both take the placeholders `{page}`, `{total-pages}`, `{label}`, `{date}`, `{time}`, `{title}` and `{file}`, and
a number format after a colon, as in `{page:000}`. HTML pages can set the same thing themselves with `@page` margin boxes
and running elements (`position: running(header)` with `content: element(header)`).

```csharp
using Egap.Documents.Pdf;

PdfConvert.FromHtml("<title>Invoice 2026-118</title><style>.hdr { text-align: right }</style><p>Total: 120 EUR</p>", "invoice.pdf", new PdfConvertOptions
{
    Header = PageBand.Html("<div class='hdr'><b>ACME</b> {date}</div>"),
    Footer = PageBand.Text(left: "{title}", center: "Page {page} of {total-pages}") with { FontSize = 8 },
});
```

`TableOfContents` builds a table of contents from the headings, each entry linked to its heading, with or without page
numbers. It goes where HTML has `<nav data-toc>` or Markdown a `[TOC]` paragraph, else at the start.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

MarkdownFormat.Register();
PdfConvert.FromFile("handbook.md", "handbook.pdf", new PdfConvertOptions { TableOfContents = TableOfContentsMode.WithPageNumbers });
```

`PdfStamp.Html` lays out a piece of HTML as a stamp, such as a seal or a letterhead, and draws it on every page.

```csharp
using Egap.Pdf;
using Egap.Documents.Pdf;

using PdfDocument invoice = PdfDocument.Open("invoice.pdf");
invoice.Stamp(PdfStamp.Html("<div style='border:3px solid green;color:green;font:bold 28pt sans-serif'>PAID</div>", Length.Mm(50))
    with { Anchor = StampAnchor.TopRight, Offset = new(-40, -40), Rotation = 15 });
invoice.Save("invoice-paid.pdf");
```

## PDF to documents

`PdfToDocument` analyses the pages into blocks, reading order, headings, lists, tables and figures, and builds a document you
can save as DOCX, HTML or Markdown. Tagged PDFs, such as Word's, keep their tables' merged and nested cells.
Lines of Chinese or Japanese text join without a space between them. A picture shows what the page shows: an image cut by
a clipping path comes out cropped, and a scan with its writing painted over it keeps the writing. Text written down the
page reads column by column from the right, and text in spot, Lab and other special colours keeps its colour. Where page
numbering starts again, or a running header or footer changes for good, a new section starts. In `Exact` mode each side of
a wide gap keeps its place, and turned text stays turned.

Comments, filled form fields and text typed on the page (free text annotations) come along, also on pages that are only a
table or a form. Numbered clauses such as 3.1 and 3.2 keep their numbers. To keep conversion time and memory in bounds, a
page whose tagged table cells span very many rows and columns is analysed from its layout instead of its tags, a code
line's indent is at most 200 spaces, and on a page with very many drawn bars or links, later text can lose its underlines
and links.

```csharp
using Egap.Documents;
using Egap.Pdf;
using Egap.Documents.Pdf;

using PdfDocument pdf = PdfDocument.Open("paper.pdf");
Document flow = PdfToDocument.Convert(pdf);
flow.Save("paper.docx");
```

A hybrid PDF carries the editable document inside it. Export with `PdfExportOptions.EmbedSource` (or
`PdfConvertOptions.EmbedSource`) and a DOCX of the document is attached as the PDF's source, an associated file marked
`/Source`. Loading the PDF then gives that document back, styles and all, instead of analysing the pages. The copy is used
only when it is marked as the source, is a DOCX, was embedded by Egap and the PDF has not been changed or signed since: it
has not been saved again in any way, its pages are the ones that were written (also before the first save) and they were not
imported into another PDF; otherwise the pages are analysed and a `PdfToDocumentWarningKind.EmbeddedSourceSkipped` warning says why.
`PdfToDocumentOptions.EmbeddedSource` chooses `Prefer` (the default), `Ignore` or `Require`. PDF/A-1 and PDF/A-2 do not
allow embedded files, so the export throws with them; PDF/A-3, PDF/A-4f and plain PDF carry the copy.
[Redacting](redaction-and-pdfa.md#redaction) a hybrid PDF takes the copy out of the file, so loading it afterwards analyses
the pages. The copy holds the whole document, so the
export throws an `ArgumentException` when `Pages` leaves any page out.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document report = Document.LoadDocx("report.docx");
report.SaveAsPdf("report.pdf", new PdfExportOptions { EmbedSource = true, Conformance = PdfAConformance.PdfA3b });

Document again = Document.LoadPdf("report.pdf");                 // the DOCX inside, not an analysis of the pages
Document pages = Document.LoadPdf("report.pdf", new PdfToDocumentOptions { EmbeddedSource = EmbeddedSourceMode.Ignore });
```

The same analysis can tag an untagged PDF, write its layout as DoclingDocument JSON, or export its tables as CSV. A scanned
page stays a picture unless you load with `Document.LoadPdfAsync` and an OCR engine (see
[OCR and searchable scans](ocr.md#scans-in-document-conversion)).

## Recipes

Short answers to common tasks in this area. Each one is complete: open, change, save.

### Stop an export that takes too long

`SaveAsPdf`, `ToPdf` and `SaveAsPdfAsync` take a `CancellationToken`. A token from a `CancellationTokenSource` with a
delay gives the export a time limit. A cancelled export throws `OperationCanceledException` and writes nothing;
`SaveAsPdfAsync` to a file leaves the file that was there as it was.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
Document report = await Document.LoadAsync("report.docx", cancellationToken: timeout.Token);

// Laid out and drawn on this thread; the file is written asynchronously.
await using FileStream output = File.Create("report.pdf");
await report.SaveAsPdfAsync(output, new PdfExportOptions { Tagged = true }, timeout.Token);
```

The token is checked before each paragraph is laid out and before each page and picture is drawn. Saving the finished PDF
is not interrupted.

### Convert a web page with its images from the network

`PdfConvert.FromHtmlAsync` fetches what the page links to through `HtmlLoadOptions.ResourceResolverAsync`. Egap never
opens a connection itself: the resolver decides what to fetch, here with an `HttpClient`. It fetches up to six resources at
once.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

using HttpClient http = new();
using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
HtmlLoadOptions load = new()
{
    BaseUri = new Uri("https://example.com/invoices/"),
    ResourceResolverAsync = async (uri, cancellationToken) =>
    {
        // Only this site's own files; anything else is left out.
        if (uri.Host != "example.com")
        {
            return null;
        }

        using HttpResponseMessage response = await http.GetAsync(uri, cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken) : null;
    },
};

string html = await File.ReadAllTextAsync("invoice.html", timeout.Token);
using PdfDocument pdf = await PdfConvert.FromHtmlAsync(html, new PdfConvertOptions { PageSize = PdfPageSize.A4 }, load, timeout.Token);
await using FileStream output = File.Create("invoice.pdf");
await pdf.SaveAsync(output, cancellationToken: timeout.Token);
```

### Export some pages

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document report = Document.Load("report.docx");
report.SaveAsPdf("summary.pdf", new PdfExportOptions { Pages = PdfPageRange.Parse("1-3,z") });
```

Pages are counted as laid out, from 1; `z` is the last page. The PDF's page labels keep the printed numbers, so the last page
still shows as, say, page 42.

### Leave out blank pages

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document book = Document.Load("book.docx");
book.SaveAsPdf("book-screen.pdf", new PdfExportOptions { BlankPages = BlankPageMode.Omit });
```

Only the blank pages the layout adds before a section that starts on an odd or even page go; the others keep their numbers.

### White pages for printing

A document's page colour (`Document.PageColor`, Word's Design > Page Color) is in its PDFs by default, on every page,
marked as an artifact in a tagged PDF. Turn it off for white pages, as Word's own PDFs have unless its "Print background
colors and images" option is on:

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document flyer = Document.Load("flyer.docx");
flyer.SaveAsPdf("flyer-print.pdf", new PdfExportOptions { DrawPageColor = false });
```

### Watermark at export

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document contract = Document.Load("contract.docx");
contract.SaveAsPdf("contract-draft.pdf", new PdfExportOptions
{
    Stamps = [PdfStamp.Watermark("DRAFT") with { Color = new Egami.Pixels.Rgba8(200, 0, 0, 255) }],
    Tagged = true,
});
```

The watermark is page furniture, so the tagged PDF stays valid and `RemoveStamps` takes it off again. In PDF/A-1 it is drawn
opaque in a lighter colour instead.

### Turn a Word file into an e-book

```csharp
using Egap.Documents;

Document handbook = Document.LoadDocx("handbook.docx");
handbook.Properties.Title ??= "Staff handbook";
handbook.SaveAsEpub("handbook.epub", new EpubSaveOptions { NavigationDepth = 2 });
```

Each level 1 heading starts a chapter, and the headings make the book's table of contents. See [EPUB](../formats/epub.md).

### Check a report's diagrams before you send it

```csharp
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;

Document report = Document.Load("report.docx");
foreach (Island diagram in report.Sections.SelectMany(s => s.Body.Paragraphs).SelectMany(p => p.Inlines).OfType<Island>().Where(i => i.Kind == IslandKind.SmartArt))
{
    Console.WriteLine($"Diagram: {diagram.Text.Replace("\n", "; ")}");
}

report.SaveAsPdf("report.pdf", new PdfExportOptions
{
    Tagged = true,
    Layout = new LayoutOptions { OnWarning = w => Console.WriteLine(w) },
});
```

Each SmartArt diagram's `Text` holds its points, one per line, in the diagram's order. In a tagged PDF a diagram is a
figure whose alternative text is the description the file gives it or, without one, those points. A diagram drawn as a
list because the file stores no drawing of it shows up as a `SmartArtDrawnAsList` warning.

### Print an e-book as PDF

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document book = Document.LoadEpub("novel.epub");
book.SaveAsPdf("novel.pdf", new PdfExportOptions { Outline = OutlineFrom.Headings });
```

Each chapter starts a new page, and the book's table of contents becomes the PDF's bookmarks.

### Print markup as Word does

```csharp
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;

Document contract = Document.Load("contract-redline.docx");
contract.SaveAsPdf("contract-review.pdf", new PdfExportOptions
{
    RevisionView = RevisionView.Markup,
    RevisionBalloons = RevisionBalloons.Revisions,
    Comments = PdfCommentMode.Margin,
    Tagged = true,
});
```

This is Word's *Print Markup* with *Show Revisions in Balloons*: insertions stay underlined in the text, deletions, moves
and formatting changes leave it for balloons in a grey pane beside the page, and comments share the pane, all in the
order of the lines they belong to. A deleted paragraph or table row takes no room, its balloon saying what went. Use
`RevisionBalloons.Formatting` for Word's *Show Only Comments and Formatting in Balloons*, or leave `Comments` out to print
the changes alone. Balloons are artifacts in tagged output and comments `Note`s, so PDF/UA-1 and PDF/A-2 hold. From the
command line: `egap convert contract-redline.docx -o contract-review.pdf --revisions markup --balloons revisions --comments margin`.

### Save a page as one file

```csharp
using Egap.Documents;

Document page = HtmlFormat.Load("offer.html", new HtmlLoadOptions
{
    BaseUri = new Uri(new FileInfo("offer.html").FullName),
    ResourceResolver = uri => uri.IsFile && File.Exists(uri.LocalPath) ? File.ReadAllBytes(uri.LocalPath) : null,
});
page.SaveAsMhtml("offer.mhtml");
```

The archive holds the page with its pictures, and opens in Chromium, Edge and Word. See [MHTML](../formats/mhtml.md).

### Turn a DjVu book into a searchable PDF

```csharp
using Egap.Pdf;

using PdfDocument book = PdfDocument.FromDjVu("book.djvu", new PdfDjVuOptions { BackgroundQuality = 60 });
book.Save("book.pdf");
```

Each page keeps its size and stays in layers as DjVu stores them: the text as JBIG2 symbols painted in their colour (a
book's shared shape dictionary is written once and shared by its pages), the paper or photo as the JPEG or JPEG 2000 the
book stores, so the PDF stays a few times smaller than page images. The book's hidden text becomes invisible text, so the
PDF can be searched and copied from without OCR, its links become link annotations, its bookmarks the outline and its page
titles page labels, and its title and author go into the PDF's metadata. `Pages` picks pages, `Text = false` leaves the
text out, `Links = false` and `Outline = false` leave those out, and `MaskCoding = PdfDjVuMaskCoding.Ccitt` writes the
text as CCITT G4 stencils instead. An indirect book is read from its index file's path. From the command line:
`egap convert book.djvu -o book.pdf`.

### Turn XPS or OpenXPS into PDF

```csharp
using PdfDocument pdf = PdfDocument.FromXps("report.oxps", new PdfXpsOptions { Pages = PdfPageRange.Parse("1-3") });
pdf.Save("report.pdf");
foreach (PdfWarning warning in pdf.Warnings)
{
    Console.WriteLine(warning.Message);
}
```

Each page of each document in the file (`.xps` from Windows, `.oxps` to ECMA-388) becomes a PDF page of its size. Paths
stay vectors, text stays text that can be searched and copied, in subsets of the file's own fonts, and pictures are kept
without loss. Gradients, picture and drawing fills in all their tile modes, opacity masks and every line cap stay vectors.
A bleed box becomes the page's bleed and a content box its art box.

Colours stay as the file has them: CMYK stays CMYK, colours and pictures of ICC profiles keep their profiles, spot and
named colours keep their names for their own plates, and colours of five to eight inks stay in inks. A gradient between
colours of different spaces is blended in sRGB.

Hyperlinks become link annotations and named places destinations, the document outline becomes bookmarks, and the title,
author and dates go into the PDF's metadata. Where the file says what its sections, paragraphs, lists, tables and figures
are and in which order they are read, the PDF is tagged so. `Links = false`, `Outline = false` and `Structure = false`
leave those out. Links to files and scripts are not carried over.

`PdfConvert.FromFile` and `egap convert` take XPS files too, and know them by what they hold, whatever they are named.
`PdfConvertOptions.Xps` takes the options above. From the command line: `egap convert report.oxps -o report.pdf`.

A broken page, font or picture is left out with an `XpsContentSkipped` warning, and so is what a file built to repeat its
content without end would draw past a limit, and canvases nested more than 512 deep. A colour whose profile cannot be used is read by its number of channels, with
an `XpsFeatureIgnored` warning. Digital signatures are not checked or carried over. Print settings, signature requests and 3D
content are left out without a warning.

### Turn PostScript or EPS into PDF

```csharp
using Egap.Pdf;

PostScriptInfo info = PostScriptInfo.Read("figure.eps");
Console.WriteLine($"{info.Pages ?? 1} page(s), box {info.BoundingBox}, made by {info.Creator}");

using PdfDocument figure = PdfDocument.FromPostScript("figure.eps", new PdfPostScriptOptions { MaxSteps = 50_000_000 });
figure.Save("figure.pdf");
foreach (PdfWarning warning in figure.Warnings)
{
    Console.WriteLine(warning);
}
```

Egap runs the PostScript program itself, with no printer driver or other program, and each page it shows becomes a PDF
page: paths, fills, strokes and clips stay vectors, gray, RGB and CMYK colours stay in their spaces, CIE-based colours
become Lab, spot colours become Separation and DeviceN colours with their tint functions, and overprint is kept. An EPS
file is one page the size of its bounding box; a DOS EPS file with a TIFF or metafile preview works too. A PostScript
file's pages take the size `setpagedevice` gives them, else the `%%BoundingBox` comment's, else US Letter.
`PostScriptInfo.Read` reads the page count, box, title and creator from the comments without running the file. From the
command line: `egap convert figure.eps -o figure.pdf`.

The easiest way to turn a file into a finished PDF, with page numbers, a smaller size or PDF/A, is `PdfConvert`, which takes
the same options in `PostScript`:

```csharp
using Egap.Documents.Pdf;
using Egap.Pdf;

PdfConvert.FromFile("paper.ps", "paper.pdf", new PdfConvertOptions
{
    PostScript = new PdfPostScriptOptions { Pages = PdfPageRange.Parse("1-10"), MaxSteps = 500_000_000 },
    Export = new PdfExportOptions { Optimize = PdfOptimizeOptions.Ebook },
});
```

The program cannot reach the disk or the network. `MaxSteps` limits its work and `MaxMemory` what the job keeps: the
program's own values and the pages, images, colour spaces and fonts made for it. A job that needs more, such as one with
very many large pages, can raise them. A program that stops with an error or at a limit keeps the pages it finished, with
a `PostScriptError` or `PostScriptLimitReached` warning. Transfer functions are worked into the colours, images and
shadings they change. Halftone screens, which a PDF has no place for, are left out with a `PostScriptFeatureIgnored`
warning.

`setpagedevice` works as on a printer: the page size, `Orientation`, `PageOffset`, the `Install`, `BeginPage` and `EndPage`
procedures (so a job that puts several pages on a sheet does) and `Policies`. What only a printer can do, such as stapling
or choosing a tray, is accepted and has no effect. The names older jobs use in `statusdict` (`a4tray`, `setduplexmode`,
`setpageparams` and the like) are there as well.

#### Images, patterns and shadings

`image`, `imagemask` and `colorimage` become PDF images at their own resolution, whatever filters their data goes through:
ASCIIHex, ASCII85, LZW, Flate, run length, CCITT fax, DCT and `SubFileDecode`, one inside another. A JPEG stays the JPEG it
was when nothing else has to change it. Masked images (a stencil of their own, or a range of colours left out) keep their
mask. Tiling patterns become PDF tiling patterns and shadings of all seven types PDF shadings, so gradients stay smooth at
any zoom; forms (`execform`) are drawn where they are used. An image whose data is damaged is drawn as far as its data
goes, with a `PostScriptFeatureIgnored` warning.

#### Fonts and text

Text stays text: a page made from PostScript can be searched and copied from. Type 1 fonts (`.pfa` and `.pfb`, the
fonts TeX's `dvips` writes), CFF fonts, Type 42 (TrueType) fonts and CIDFonts in the program are embedded, their text
read from the glyph names or from the CIDFont's character collection; Type 3 fonts, whose glyphs the program draws itself
(as `dvips` draws bitmap fonts), become PDF Type 3 fonts, each glyph drawn once. TrueType fonts whose glyphs are added as
the job goes, as Windows' PostScript driver sends them, are read too. Composite fonts with CMaps, vertical
text, `charpath` outlines (which fill, stroke and clip like any path) and the whole `show` family work as the PostScript
Language Reference says.

A font the program uses but does not include is looked for with `FontResolver`, which gets the font's PostScript name
and returns its file (Type 1, TrueType or OpenType) or null:

```csharp
using Egap.Pdf;

PdfPostScriptOptions options = new()
{
    FontResolver = name => File.Exists($"fonts/{name}.pfb") ? File.ReadAllBytes($"fonts/{name}.pfb") : null,
};
using PdfDocument paper = PdfDocument.FromPostScript("paper.ps", options);
paper.Save("paper.pdf");
```

A font it does not find is drawn with a bundled one. Times, Helvetica, Helvetica-Narrow, Courier, Symbol and ZapfDingbats
keep Adobe's widths, so lines align where they did. The rest of the 35 standard PostScript fonts (Palatino, Bookman,
AvantGarde, NewCenturySchlbk and ZapfChancery) take the bundled font's own widths, so their spacing can differ; give them
through `FontResolver` when that matters. Any other name is drawn the same way, with a `PostScriptFontSubstituted`
warning.

### Turn XML into PDF with an XSLT style sheet

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

XslFoStylesheet manual = XslFoStylesheet.Load("manual.xsl", XslFoStylesheet.FolderResolver("."));
Document document = XslFoFormat.Load("manual.xml", new XslFoLoadOptions { Stylesheet = manual });
document.SaveAsPdf("manual.pdf", new PdfExportOptions { Tagged = true });
```

The style sheet turns the XML into XSL-FO, which is laid out as any FO file is; compile it once and use it for every file.
Only XSLT 1.0 runs, with `document()`, scripts and DTDs off; [XSL-FO](../formats/xsl-fo.md#xml-through-xslt) has the
rest. From the command line: `egap convert manual.xml -o manual.pdf --xsl manual.xsl --param edition=2`. XML that names
its style sheet in an `xml-stylesheet` instruction runs it only when asked: set
`PdfConvertOptions.ApplyStylesheetInstruction`, or pass `--apply-stylesheet-instruction`. A style sheet is a program, so
do this only for files you trust.

### Smaller PDFs with images

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document report = Document.Load("site-survey.docx");
report.SaveAsPdf("site-survey.pdf", new PdfExportOptions { Optimize = PdfOptimizeOptions.Screen with { ImageResolution = 120 } });
```

Photos are written once, at 120 dpi where they are shown larger than that, as JPEG at quality 60; cropped parts are cut
away. Use `PdfOptimizeOptions.Print` for a file to print and `Ebook` for reading on screens. From the command line:
`egap convert site-survey.docx -o site-survey.pdf --optimize screen --image-dpi 120`.
