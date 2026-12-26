# XSL-FO

Egap.Documents reads XSL-FO, the formatting objects of the W3C's Extensible Stylesheet Language (XSL) 1.1, that report
and publishing pipelines produce from XML with an XSLT stylesheet. It reads a `.fo` file into the document model, and
Egap's own layout engine lays it out, so an FO file becomes a PDF, a DOCX or any other format Egap writes. It needs no
add-on package. XSL-FO is read, not written.

## Reading

`XslFoFormat.Load` reads a file or a stream, and `XslFoFormat.Parse` reads XSL-FO held in a string. `Document.Load` and
`Document.Identify` recognize XSL-FO by its root element, `root` in the namespace `http://www.w3.org/1999/XSL/Format`, so
an FO file is found whatever its extension; `.fo`, `.xslfo` and `.fob` files are taken as XSL-FO too.
`PdfConvert.FromFile` and `egap convert` lay an FO file out as they do any other document.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document report = XslFoFormat.Load("report.fo", out IReadOnlyList<ConversionWarning> warnings);
Document same = Document.Load("report.fo");                       // found by its root element
PdfConvert.FromFile("report.fo", "report.pdf");
report.SaveAsDocx("report.docx");
```

A file's graphics (`fo:external-graphic`) are read from the file's own folder and the folders below it, and from
`data:` addresses; nothing outside that folder and nothing on the network is read. That holds for `XslFoFormat.Load` of a
path with options that give no resolver too. A graphic named more than once is read once. `XslFoLoadOptions` changes that: give
`BaseUri` to resolve relative addresses against another place and `ResourceResolver` to fetch the bytes yourself.
`SourceResolution` is the resolution, in pixels per inch, of `px` lengths and of bitmaps that do not give their own (72,
as most FO processors take it, unless you set it); `Limits` bounds the input's size and nesting depth and carries a
cancellation token.

```csharp
using Egap.Documents;

Document invoice = XslFoFormat.Parse(File.ReadAllText("invoice.fo"), new XslFoLoadOptions
{
    BaseUri = new Uri("file:///c:/invoices/images/"),
    ResourceResolver = uri => uri.IsFile ? File.ReadAllBytes(uri.LocalPath) : null,
    SourceResolution = 96,
});
```

The reader refuses document type definitions and external entities, so an FO file cannot make it read other files.

A file is also held to fixed limits, far above what documents use. Past one of these the load throws a
`DocumentLimitException`:

- brackets and functions in property expressions nest at most 128 deep, counting the expressions of ancestors that a
  property function such as `from-parent()` computes on the way;
- the graphics, each counted once, come to at most `Limits.MaxTotalSize`;
- a table has at most 2,000 columns;
- the cells that cells spanning rows continue into, and each table's columns past its first 64, come to at most 250,000
  in the whole file.

The retrieve-markers of a file copy at most 8,000,000 characters of marker content (each element counting as 100); markers
past that are left out with a warning. A number or length larger than 10,000,000 is read as 10,000,000.

## XML through XSLT

Most XSL-FO is made from XML by an XSLT style sheet. Egap runs XSLT 1.0 style sheets itself, through .NET's
`XslCompiledTransform`, so the XML goes straight to a document: compile the style sheet once with `XslFoStylesheet.Load`
(a file or a stream) or `XslFoStylesheet.Parse` (a string), give it as `XslFoLoadOptions.Stylesheet`, and pass its
`xsl:param` values, as strings, in `StylesheetParameters`. A compiled style sheet can be used for many files, from many
threads.

```csharp
using Egap.Documents;

XslFoStylesheet invoices = XslFoStylesheet.Load("invoice.xsl", XslFoStylesheet.FolderResolver("."));
Document invoice = XslFoFormat.Load("invoice-117.xml", new XslFoLoadOptions
{
    Stylesheet = invoices,
    StylesheetParameters = new Dictionary<string, string> { ["currency"] = "EUR" },
});
```

The defaults are safe for style sheets and XML from others:

- The `document()` function and embedded scripts (`msxsl:script`) are off.
- `xsl:include` and `xsl:import` read nothing unless you pass a resolver: `XslFoStylesheet.FolderResolver(folder)` reads
  them from one folder and the folders below it, and any other `XmlResolver` reads what it allows.
- Document type definitions are refused, in the style sheet and in the XML.
- The XML may not nest deeper than `Limits.MaxDepth`, 256 elements by default.
- The XSL-FO the style sheet writes is held to `Limits.MaxPartSize`, and the transform stops when the limits'
  cancellation token is cancelled.

A style sheet can still run for a long time or recurse deeply, as XSLT allows, so use style sheets you trust. Only XSLT
1.0 runs: a style sheet whose `version` is 2.0 or 3.0 is refused with a `DocumentException` that says so. Compiling needs
dynamic code, so native AOT builds cannot use style sheets.

XML that names its style sheet in an `<?xml-stylesheet type="text/xsl" href="..."?>` instruction is transformed by it
when `ApplyStylesheetInstruction` is on: the style sheet, its includes and its imports are fetched through
`ResourceResolver` relative to `BaseUri`, as graphics are. A file that names itself as its style sheet is refused.

Converting a file does not run the style sheet it names unless you ask. `PdfConvert.FromFile` fails for such an `.xml`
file with a `DocumentException`, unless `PdfConvertOptions.Stylesheet` passes a style sheet or
`PdfConvertOptions.ApplyStylesheetInstruction` is on; the named one is then read from the file's folder. A style sheet is a
program, so turn it on only for files you trust. From the command line,
`egap convert data.xml -o data.pdf --xsl style.xsl --param name=value` passes a style sheet, whose includes are read from
its own folder, and `--apply-stylesheet-instruction` runs the named one. The MCP server's convert tool takes `xsl` and
`param`, and never runs a named style sheet.

## FOP extensions

Apache FOP's extensions in the namespace `http://xmlgraphics.apache.org/fop/extensions` (prefix `fox`) that FO files
made for FOP use most are read:

- `fox:destination internal-destination="id"`, as a child of `fo:root` or `fo:declarations`, names a destination in the
  PDF. Every id is a named destination in Egap's PDF export already, so it only checks that the id is there.
- `fox:alt-text` on `fo:external-graphic` and `fo:instream-foreign-object` is the picture's description, the alternate
  text of its figure in tagged PDF.
- `fox:external-document` as a child of `fo:root` adds the pages of a PDF file, or an image, each on a page of its own at
  its own size. `pages="1-3,7"` picks pages; `page-width` and `page-height` give the pages a size, the content shrinking
  to fit and placed by `text-align` and `display-align`; `id` names the first page.
- The `role` property of `fo:block` and `fo:table` tags them in tagged PDF as that standard PDF structure type
  (`H1`, `BlockQuote`, `Caption` and the others), for PDF/UA. A role that is not a standard type is reported and left out.

Other `fox:` elements and properties are reported as warnings and left out.

## What is read

The reader follows XSL 1.1. Its property engine handles inheritance, shorthands (`margin`, `padding`, `border`, `font`,
`background` and the others), lengths in every unit, percentages of the right reference area, the expression language
with its functions (`proportional-column-width`, `body-start`, `label-end`, `from-parent`, `inherited-property-value`,
`from-nearest-specified-value`, `from-table-column`, `rgb`, `rgb-icc` and the others), named and hex colours,
font-family lists (the first family, with the second and the generic family taken where it is not there) and the
corresponding absolute and relative properties for left-to-right and right-to-left writing. It reads:

- Page masters: `fo:simple-page-master` with its page size and margins, `fo:region-body` with its margins and columns,
  and `fo:region-before` and `fo:region-after` as the header and footer. `fo:page-sequence-master` picks the masters for
  the first, odd, even, last and blank pages, and each `fo:page-sequence` becomes a section with its own page numbering
  (`initial-page-number`, `format`). The last page's master gives the sequence's last page its own header and footer
  (`HeaderFooterKind.HeaderLast` and `FooterLast`), the layout finding which page that is; `force-page-count` becomes
  `PageSetup.ForcePageCount`, the blank page it adds taking the blank pages' master (`HeaderBlank` and `FooterBlank`). A
  master for a sequence's only page is used for its last page where none is named for that. Of single masters referred to
  one after another, the first takes the first page and the last repeating one the pages after it. More than one `fo:flow`
  in a sequence is read one after another into the body. A master's `reference-orientation` lays its pages out
  turned, the page's margins turned with them, and shows them turned back (the PDF page's `/Rotate`).
- `fo:static-content` for the regions before and after as headers and footers, for the first, odd and even pages; for the
  regions at the start and end as boxes down the page's sides at their extent, with `display-align`. Regions before and
  after stop at the side regions unless they take `precedence`. `xsl-footnote-separator` is drawn above the footnotes;
  without it there is no line there.
- Blocks and inlines: `fo:block`, `fo:block-container`, `fo:inline`, `fo:wrapper`, `fo:character` and
  `fo:bidi-override`, with fonts, colours, borders, padding, backgrounds, space before and after, start and end
  indents, text alignment, line height, white-space handling, text decoration and transformation, baseline shifts,
  hyphenation with its language, keeps, breaks, widows and orphans, and `span="all"` in a flow of several columns.
  Text kept within a line (`keep-together.within-line`, `wrap-option="no-wrap"`) does not break. Borders, padding and
  space before are left out where a block breaks across pages unless their `conditionality` is `retain`. `clear` starts
  a block below the floats on its sides.
- `fo:block-container` with its size, `display-align` and `reference-orientation` (its content turned 90, 180 or 270
  degrees in a frame of the width and height it gives), and with `absolute-position` placed by `top`, `left`, `right` and
  `bottom` over its region or the page.
- `fo:change-bar-begin` and `fo:change-bar-end`, as bars beside the paragraphs between them in their colour, width, style,
  offset and placement.
- `fo:list-block`, whose labels hang in front of their bodies.
- `fo:table` with its columns (lengths, percentages and proportional widths), fixed and automatic layout, header and
  footer rows (repeated on each page unless `table-omit-header-at-break` or `table-omit-footer-at-break` says not), cells
  spanning rows and columns, cells that start and end rows
  themselves, and the collapsing and separate border models; `fo:table-and-caption`. In the collapsing model a row's, a
  group's and a column's borders are drawn where the cells have none of their own; a cell's height is its row's least.
- `fo:footnote`, whose citation becomes the note's mark; `fo:float` at the start or end of the column, which text wraps
  around.
- `fo:leader`: one that fills the line (a length of 100%, or a justified last line where `leader-length.maximum` is
  longer than the optimum), as tables of contents use, becomes a tab to the end of the line with dots or a
  rule in front of it, which the layout draws as Word draws tab leaders; `leader-pattern="use-content"` repeats the
  leader's own content instead.
- `fo:external-graphic` (bitmaps, SVG and PDF) and `fo:instream-foreign-object` holding SVG, as pictures sized by
  `content-width`, `content-height`, `scaling` and their viewport; MathML, as an equation.
- `fo:basic-link` to an id or an address, every `id` as a bookmark, `fo:page-number` and `fo:page-number-citation` and
  `fo:page-number-citation-last` (the last page the element is on) as page fields that layout fills in, and `fo:bookmark-tree` as the PDF's outline.
- `fo:marker`, `fo:retrieve-marker` and `fo:retrieve-table-marker`, as running headers and table headers use them: the
  layout shows on each page the marker that `retrieve-position` and `retrieve-boundary` pick (first or last, starting or
  ending on the page or carried over; within the page, the page sequence or the document, or the table's rows on the
  page). A marker shows as plain text in the formatting of the first marker of its class.

What the model or the layout cannot show as XSL-FO asks is laid out as near as they can and reported as a
`ConversionWarning`: a page break to an odd or even page, turned regions, vertical writing, an inline container, a
leader of a set length and background images among them. Elements and properties that are not XSL 1.1's are reported too,
and left out.
