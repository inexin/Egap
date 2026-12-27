# Document formats

Egap.Documents reads each format below into one document model and writes the model back out, so any format it reads can
be saved as any format it writes. DOCX, DOC (read only), RTF, OpenDocument Text, XSL-FO (read only), PDF, plain text and
Docling JSON are built in. HTML, MHTML and EPUB come from the
add-on package Egap.Documents.Html, Markdown from Egap.Documents.Markdown, and e-mail messages from Egap.Documents.Email.

Each format has its own page with its options and what it keeps. This page covers what they share: loading and saving
without naming the format, how a file's format is found, warnings and limits.

## At a glance

| Format | Package | Reads | Writes |
| --- | --- | --- | --- |
| [DOC](doc.md) | Egap.Documents | Word 97 to 2003, Word 6 and Word 95 binary documents and templates, password-protected ones too | Not written: save as DOCX |
| [DOCX](docx.md) | Egap.Documents | DOCX, DOTX, DOCM and DOTM, strict and transitional | The same four kinds; DOCX to DOCX keeps what the model does not name |
| [E-mail (EML)](email.md) | Egap.Documents.Email | EML messages, Apple Mail's EMLX and Outlook's MSG files with their calendar items, with a header block like Outlook's printed memo, the HTML or text body and its pictures, and the attachments listed | Not written |
| [EPUB](epub.md) | Egap.Documents.Html | EPUB 2 and 3 books, a section per chapter, the table of contents as the outline; books under DRM refused | EPUB 3.3 with a navigation document, a toc.ncx and accessibility metadata |
| [HTML](html.md) | Egap.Documents.Html | HTML and XHTML, parsed as browsers parse it and styled through the CSS cascade | HTML (UTF-8), with the page setup as `@page` rules |
| [Markdown](markdown.md) | Egap.Documents.Markdown | CommonMark with GitHub's extensions and YAML front matter | GitHub Flavored Markdown (UTF-8) |
| [MHTML](mhtml.md) | Egap.Documents.Html | Web archives as Chromium, Edge and Word save them | One-file web archives in Chromium's shape |
| [OpenDocument Presentation](odp.md) | Egap.Presentations | ODP, OTP and flat FODP decks from ODF 1.2 to 1.4, encrypted ones too, as presentations that draw, export and convert like PPTX; `Document.Load` reads them after `PresentationDocument.Register()` | Not written: save as PPTX |
| [OpenDocument Text](odt.md) | Egap.Documents | ODT, OTT and flat FODT from ODF 1.2 to 1.4, with styles, lists, tables, page styles, notes, fields and tracked changes | ODF 1.3 (1.2 and 1.4 as options) as ODT, OTT, FODT and FOTT, encrypted with a password if asked; ODT to ODT keeps what the model does not name |
| [PowerPoint 97-2003](ppt.md) | Egap.Presentations | PPT, PPS and POT decks from PowerPoint 97 to 2003 and later, with the PresentationML newer PowerPoint keeps beside the binary records, as presentations that draw, export and convert like PPTX; `Document.Load` reads them after `PresentationDocument.Register()` | Not written: save as PPTX |
| [RTF](rtf.md) | Egap.Documents | RTF as Word 2007 and later write it, with tables, lists, notes, comments, tracked changes and pictures | RTF 1.9.1 as Word writes it, 7-bit with Unicode escapes |
| [Word 4 and 5 for the Macintosh](word-mac.md) | Egap.Documents | Word 4.0 and 5.x documents, in their data fork or in a MacBinary or AppleSingle wrapper, with styles, character and paragraph formats, tables, footnotes, page setup, sections, headers and footers and PICT pictures kept | Not written: save as DOCX |
| [XSL-FO](xsl-fo.md) | Egap.Documents | XSL 1.1 formatting objects, laid out by Egap's own engine: page masters, static content, lists, tables, footnotes, floats, leaders, graphics, links and bookmarks | Not written: save as PDF or DOCX |
| [Plain text](text.md) | Egap.Documents | One paragraph per line | The text in reading order, for search and indexing |
| [Docling JSON](docling-json.md) | Egap.Documents | DoclingDocument JSON, from Docling or from Egap | Page layouts of a PDF, through `DoclingJson.Write` |
| PDF | Egap.Documents | Pages analysed into blocks, headings, lists, tables and figures | Tagged PDF and PDF/A |

PDF in and out is covered in [PDF export and conversion](../guides/pdf-export-and-conversion.md).
PostScript, EPS, DjVu and XPS files are pages, not flowing text, so they become a PDF directly with `PdfConvert` or
`egap convert` instead of being read into the model; an EPS picture inside a document is drawn as it is.

## Loading and saving

`Document.Load` and `Document.Save` work out the format by themselves. `Load` looks at the file's first bytes and, for
text, at its extension; `Save` goes by the extension. DOCX, DOC, RTF, ODT, XSL-FO, PDF, plain text and Docling JSON need nothing more. HTML,
MHTML, EPUB, Markdown and e-mail join them once you register their add-on at startup; until then, loading such a file throws a
`NotSupportedException` that names the package and the call to make. `Document.Identify` tells which format a file is in
without loading it and without any add-on, so a program can say what a file needs.

```csharp
using Egap.Documents;

HtmlFormat.Register();                                            // once at startup: Load and Save now read and write HTML
MarkdownFormat.Register();
DocumentFormatKind kind = Document.Identify("upload.bin");        // Pdf, Docx, Doc, Xlsx, Encrypted, Rtf, Odt, Epub, Html, Mhtml, Eml, Msg, Markdown, Text, DoclingJson or Unknown
Document notes = TextFormat.Load("notes.txt");                    // one paragraph per line
```

`Identify` decides in this order:

1. A ZIP package whose first entry is EPUB's `mimetype` is `Epub`.
2. A ZIP package whose first entry is an OpenDocument Text or template `mimetype`, or whose extension is `.odt`, `.ott` or
   `.fodt`, is `Odt`.
3. A ZIP package with a part under `xl/`, or whose extension is `.xlsx`, `.xlsm`, `.xltx`, `.xltm` or `.xlsb`, is `Xlsx`: an Excel
   workbook, which Egap.Documents does not load as a document.
4. Another ZIP package is `Docx`. A compound file with a `WordDocument` stream is `Doc`, a binary Word file (see
   [DOC](doc.md)); one with a `__properties_version1.0` stream is `Msg`, an Outlook item (see
   [E-mail](email.md#outlook-msg-files)). A password-protected Word file is still `Docx` or `Doc`, and
   `Document.IsEncrypted` tells that it needs a password; it loads with its password (see
   [DOCX passwords](docx.md#passwords) and [DOC passwords](doc.md#passwords)). Another compound file is `Docx`, and
   reading it fails with an error that says so.
5. A Word 4 or 5 data fork for the Macintosh, bare or in a MacBinary, AppleSingle or AppleDouble wrapper, is `MacWord` (see
   [Word 4 and 5 for the Macintosh](word-mac.md)). A MacBinary or AppleSingle file whose fork is a compound file (Word 6 and
   Word 98 for the Macintosh) is judged by that compound file.
6. `%PDF-` in the first 1024 bytes is `Pdf`.
7. `{\rtf` at the start, after a byte order mark or white space, is `Rtf`.
8. Text whose extension names HTML (`.html`, `.htm`, `.xhtml`), MHTML (`.mht`, `.mhtml`), e-mail (`.eml`, `.emlx`),
   Markdown (`.md`, `.markdown`, `.mdown`, `.mkd`) or plain text (`.txt`, `.text`) is that format.
9. Text that starts with mail header lines, a sender and a recipient, date, message ID or route (after an EMLX length
   line), is `Eml` (see [E-mail](email.md#telling-a-message-apart)); other text that starts with MIME header lines naming
   `multipart/related` is `Mhtml`.
10. A JSON object that names the `DoclingDocument` schema is `DoclingJson`.
11. XML whose root is an OpenDocument Text `office:document` is `Odt`.
12. Text that starts with a tag is `Html`, and other text is `Markdown`.
13. Binary data no format knows is `Unknown`.

`Save` writes `.docx`, `.dotx`, `.docm` and `.dotm` as Word's, `.rtf` as RTF, `.odt`, `.ott`, `.fodt` and `.fott` as
OpenDocument Text, `.pdf` as PDF, `.txt` as plain text, and, once their add-on is registered, `.html` and `.htm` as HTML,
`.mht` and `.mhtml` as MHTML, `.epub` as EPUB and `.md` and `.markdown` as Markdown. Any other extension throws an `ArgumentException`.

Each format also has its own class (`DocxFormat`, `RtfFormat`, `OdtFormat`, `HtmlFormat`, `EpubFormat`, `MarkdownFormat`, `TextFormat`, `DoclingJson`) with its
own options, and members on `Document` that forward to it, such as `Document.LoadDocx`, `ToHtml` and `SaveAsMarkdown`.
Calling a format directly needs no `Register()`.

## Warnings

Each `Load` has a form with an `out` list of `ConversionWarning`s for what could not be read as it was, and each `Save`
returns a list of what the format could not hold, so a program can log it or show it.

## Limits

DOCX, RTF, ODT, HTML, MHTML, EPUB and e-mail files are read under `DocumentLimits`, so an untrusted file cannot exhaust memory. Pass your own
in the format's load options (`DocxLoadOptions.Limits`, `RtfLoadOptions.Limits`, `OdtLoadOptions.Limits`, `HtmlLoadOptions.Limits`, `EpubLoadOptions.Limits`, `EmailLoadOptions.Limits`); a file past a limit throws a
`DocumentLimitException`.

| Limit | Default | Does |
| --- | --- | --- |
| `MaxEntries` | 10,000 | The most entries a DOCX package or an EPUB book may have, or parts an MHTML archive |
| `MaxPartSize` | 512 MiB | The largest uncompressed part, or the largest HTML page |
| `MaxTotalSize` | 2 GiB | The most uncompressed bytes in all parts together |
| `MaxCompressionRatio` | 1,000 | The highest compression ratio a part over 1 MiB may have, against ZIP bombs |
| `MaxDepth` | 256 | How deep elements, tables and other structures may nest; deeper HTML is kept as plain text |

A DOCX file can name one thing many times: a header that several sections use, a note referred to more than once, an
embedded RTF part. Each use is read into the document. After the first, these reads may together come to a 32nd of
`MaxTotalSize` (64 MiB by default); an RTF part counts as sixteen times its size.

DOC files take the same limits in `DocumentLoadOptions.Limits` (see [DOC](doc.md#limits)). XML is read with DTDs
prohibited and no resolver, so a file cannot reach other files or the network through its markup. Pictures are decoded
under Egami's `SafetyLimits` (by default at most 268 million pixels a frame and 2 GiB in all); to tighten them, set
Egami's default context once at startup, before any other call:

```csharp
using Egami;

EgamiContext.SetDefault(new EgamiContext { Limits = new SafetyLimits { MaxPixels = 40_000_000 } });
```

Reading is lenient: a reader repairs what it can and reports it as a `ConversionWarning`. The DOCX, DOC, RTF and ODT
readers throw only a `DocumentException` (a `DocumentLimitException` or `DocumentPasswordException` included) for a file
they cannot read, and HTML and Markdown have no invalid input. Each reader is fuzzed against that rule. To
reject a file that reads but would not print as it should, lay it out with `LayoutOptions.Strict`, which throws a
`LayoutException` for text that runs out of its box, content past the page or a font with no stand-in (see
[Page layout](../guides/flow-documents.md#page-layout)).
