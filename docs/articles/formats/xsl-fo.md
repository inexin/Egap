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
`data:` addresses; nothing outside that folder and nothing on the network is read. `XslFoLoadOptions` changes that: give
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

## What is read

The reader follows XSL 1.1. Its property engine handles inheritance, shorthands (`margin`, `padding`, `border`, `font`,
`background` and the others), lengths in every unit, percentages of the right reference area, the expression language
with its functions (`proportional-column-width`, `body-start`, `label-end`, `from-parent`, `inherited-property-value`,
`from-nearest-specified-value`, `rgb`, `rgb-icc` and the others), named and hex colours, font-family lists and the
corresponding absolute and relative properties for left-to-right and right-to-left writing. It reads:

- Page masters: `fo:simple-page-master` with its page size and margins, `fo:region-body` with its margins and columns,
  and `fo:region-before` and `fo:region-after` as the header and footer. `fo:page-sequence-master` picks the masters for
  the first, odd, even, last and blank pages, and each `fo:page-sequence` becomes a section with its own page numbering
  (`initial-page-number`, `format`). The last page's master gives the sequence's last page its own header and footer
  (`HeaderFooterKind.HeaderLast` and `FooterLast`), the layout finding which page that is; `force-page-count` becomes
  `PageSetup.ForcePageCount`, the blank page it adds taking the blank pages' master (`HeaderBlank` and `FooterBlank`). A
  master for a sequence's only page is used for its last page.
- `fo:static-content` for the regions before and after as headers and footers, for the first, odd and even pages; for the
  regions at the start and end as margin boxes.
- Blocks and inlines: `fo:block`, `fo:block-container`, `fo:inline`, `fo:wrapper`, `fo:character` and
  `fo:bidi-override`, with fonts, colours, borders, padding, backgrounds, space before and after, start and end
  indents, text alignment, line height, white-space handling, text decoration and transformation, baseline shifts,
  hyphenation with its language, keeps, breaks, widows and orphans, and `span="all"` in a flow of several columns.
- `fo:list-block`, whose labels hang in front of their bodies.
- `fo:table` with its columns (lengths, percentages and proportional widths), fixed and automatic layout, header and
  footer rows (the header repeated on each page), cells spanning rows and columns, cells that start and end rows
  themselves, and the collapsing and separate border models; `fo:table-and-caption`.
- `fo:footnote`, whose citation becomes the note's mark; `fo:float` at the start or end of the column, which text wraps
  around.
- `fo:leader`: one that fills the line, as tables of contents use, becomes a tab to the end of the line with dots or a
  rule in front of it, which the layout draws as Word draws tab leaders.
- `fo:external-graphic` (bitmaps, SVG and PDF) and `fo:instream-foreign-object` holding SVG, as pictures sized by
  `content-width`, `content-height`, `scaling` and their viewport; MathML, as an equation.
- `fo:basic-link` to an id or an address, every `id` as a bookmark, `fo:page-number` and `fo:page-number-citation` as
  page fields that layout fills in, and `fo:bookmark-tree` as the PDF's outline.
- `fo:marker`, `fo:retrieve-marker` and `fo:retrieve-table-marker`, as running headers and table headers use them: the
  layout shows on each page the marker that `retrieve-position` and `retrieve-boundary` pick (first or last, starting or
  ending on the page or carried over; within the page, the page sequence or the document, or the table's rows on the
  page). A marker shows as plain text in the formatting of the first marker of its class.

What the model or the layout cannot show as XSL-FO asks is laid out as near as they can and reported as a
`ConversionWarning`: a page break to an odd or even page, rotated regions and containers, vertical writing, an inline
container, a leader of a set
length, background images and change bars among them. Elements and properties that are not XSL 1.1's are reported too,
and left out.
