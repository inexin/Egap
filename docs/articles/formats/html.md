# HTML

HTML and XHTML come from the add-on package Egap.Documents.Html. It reads a page into the document model, styled through
the CSS cascade, and writes the model back as HTML. It also brings HTML to PDF, HTML stamps and HTML page bands, and the
two formats built on HTML: [MHTML](mhtml.md) web archives and [EPUB](epub.md) books.

```sh
dotnet add package Egap.Documents.Html
```

The format's class is `HtmlFormat`, in namespace `Egap.Documents`. Call `HtmlFormat.Register()` once at startup so that
`Document.Load`, `Document.Save` and `PdfConvert.FromFile` handle `.html` files too, and `.mht`, `.mhtml` and `.epub`. Calling `HtmlFormat` or the members it
adds to `Document` (`Document.ParseHtml`, `Document.LoadHtml`, `ToHtml`, `SaveAsHtml`) needs no registration.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

HtmlFormat.Register();                                           // once at startup: Document.Load and Save know .html
Document page = Document.LoadHtml("invoice.html");
page.SaveAsDocx("invoice.docx");
string html = Document.LoadDocx("report.docx").ToHtml();
PdfConvert.FromHtml("<h1>Invoice</h1><p>Total: 120 EUR</p>", "invoice.pdf");
```

## Reading

HTML is parsed by AngleSharp as browsers parse it, and styled through Egami.Css's cascade with HTML's default style sheet,
for print media unless `Media` says `"screen"`. The computed styles become paragraphs, runs, lists, tables, and flex and
grid containers ([CSS layout](#css-layout)). Scripts never run, and nothing outside the page is fetched unless you pass a
resolver:

```csharp
using Egap.Documents;

Document page = HtmlFormat.Load("invoice.html", new HtmlLoadOptions
{
    BaseUri = new Uri("https://example.com/"),
    ResourceResolver = uri => File.Exists(uri.LocalPath) ? File.ReadAllBytes(uri.LocalPath) : null,
});
```

| Option | Default | Does |
| --- | --- | --- |
| `BaseUri` | None | The address relative URLs (images, style sheets) are resolved against |
| `ResourceResolver` | None | Fetches what the page links to by absolute URL, or returns null to leave it out; `data:` URLs need none |
| `ResourceResolverAsync` | None | The same, asynchronously, for `LoadAsync` and `ParseAsync` (see [Fetching asynchronously](#fetching-asynchronously)) |
| `Encoding` | UTF-8 when the bytes are valid UTF-8, else windows-1252 | The encoding of bytes when neither a byte order mark nor a meta charset names one |
| `Media` | `"print"` | The media the style sheets apply for: `"print"` or `"screen"` |
| `UserStyleSheets` | None | Style sheets applied as the user's, after the default one and before the page's own |
| `Kashida` | `KashidaLevel.None` | How far `text-align: justify` paragraphs stretch Arabic lines with tatweels; CSS has no kashida value and browsers justify at spaces, so none by default |
| `Limits` | `DocumentLimits` defaults | The largest page and how deep elements are read as structure (see [Limits](index.md#limits)). Content beyond 32 nested tables is kept as plain text. |

`PdfConvert.FromFile` reads an HTML file's images and style sheets from the file's own folder, or from
`PdfConvertOptions.BaseDirectory` when set, and never from the network.

Style sheets' `@import` rules are followed through the resolver, resolved against the importing sheet's own address,
and the imported rules come before the importing sheet's own. An import whose media list does not match is skipped. A
sheet imported twice is read once, and imports nest at most eight deep.

Besides `Limits`, a few things a page may ask for have a fixed most. Nothing throws for these, and the text is kept:

- Lengths are held to about 25 million points, and font sizes to 10,000 points.
- At most 16 formatting elements (`b`, `font`, `a` and the like) stay unclosed at once in a table cell, or in the page
  around the tables. Further ones are left out, with a warning.
- Row spans add at most 100,000 cells to a page's tables. Further spans end at their first row, with a warning.

### Fetching asynchronously

`HtmlFormat.LoadAsync` and `HtmlFormat.ParseAsync` fetch through `ResourceResolverAsync`, which gets the absolute URL and
the load's `CancellationToken`. The page is read once, what it asked for is fetched, up to six at once, and the page is
read again with what came back. A round can turn up new addresses (a fetched style sheet's `@import`), so this repeats
up to three rounds of fetching; what is still missing then is left out, as a resolver that returns null leaves it out. The
page is parsed on the calling thread, checking the token before each block.

These rules decide which resolver is called:

- `Load` and `Parse` call `ResourceResolver`. With only `ResourceResolverAsync` set they throw `ArgumentException` that
  names the asynchronous method to use instead.
- `LoadAsync` and `ParseAsync` call `ResourceResolverAsync` when it is set, else `ResourceResolver`.
- `LoadMhtml` reads only synchronously and needs `ResourceResolver` for what the archive does not hold.

```csharp
using Egap.Documents;

using HttpClient http = new();
using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
Document page = await HtmlFormat.LoadAsync("newsletter.html", new HtmlLoadOptions
{
    BaseUri = new Uri("https://example.com/news/"),
    ResourceResolverAsync = async (uri, cancellationToken) =>
        uri.Scheme == Uri.UriSchemeHttps ? await http.GetByteArrayAsync(uri, cancellationToken) : null,
}, timeout.Token);
```

`PdfConvert.FromHtmlAsync` converts a page this way (see
[Convert a web page with its images from the network](../guides/pdf-export-and-conversion.md#convert-a-web-page-with-its-images-from-the-network)).
`EpubFormat` and `EmailFormat` take a `ResourceResolverAsync` with the same rules for what lies outside the book or message.

A PDF file the page shows becomes a PDF picture, which a PDF export draws as vectors: an `img` whose `src` is a PDF, an
`object` whose `data` names a PDF or whose `type` is `application/pdf`, and an `embed` or `iframe` whose `src` is a PDF.
A `#page=N` fragment picks the page; without one, it is page 1. The picture takes its size from the element's width and
height, or else the page's own size. Other `object`, `embed` and `iframe` content is not fetched and is left out with a
warning, as before. The writer writes a PDF picture as a PNG.

## What CSS and HTML map to

Besides fonts, colours, spacing, borders, lists and tables, these read into the model:

- Form controls (text inputs, check boxes, radio buttons, selects and text areas) are read as content controls that hold
  their values, as Word's are, so they keep their place in the text and a PDF export can turn them into form fields.
- `word-spacing`, `text-decoration: overline`, `font-feature-settings`, `font-variant-ligatures`, `font-variant-numeric`,
  `word-break` and `overflow-wrap` set the [text options](../guides/flow-documents.md#text-options).
- `hyphens: auto` turns the document's automatic hyphenation on for the paragraphs that ask for it, with no hyphenation
  zone (browsers have none); the others suppress it. `hyphenate-character` and `hyphenate-limit-chars` set the
  paragraph's `HyphenCharacter` and `HyphenationMinWordLength`, `HyphenationMinBefore` and `HyphenationMinAfter`.
  `text-wrap: pretty` gives the paragraph optimal line filling (`ParagraphFormat.LineFill`), `text-wrap: balance`
  balanced lines. Each run's language, from `lang`, picks the hyphenation dictionary
  (see [Page layout](../guides/flow-documents.md#page-layout)). The writer writes them all back.
- `break-inside: avoid` on a box of several blocks makes a group that is kept on one page, and `-webkit-line-clamp`
  clamps a paragraph to a number of lines (see [Page layout](../guides/flow-documents.md#page-layout)).
- `@page` rules set the page size (`size`, as a length pair, a name such as `A4` or `letter`, and `landscape` or
  `portrait`) and the margins. `break-before` and `break-after` with `page`, `left`, `right`, `recto` or `verso` (and
  `page-break-before` and `page-break-after` with `always`, `left` or `right`) start a new page; `avoid` on
  `break-after` keeps a block with the next one, and `break-inside: avoid` keeps a block on one page.
  `PdfConvertOptions.PageSize` and `Margins` override the page's own.
- `@page` margin box rules such as `@top-left` and `@bottom-center`, with `counter(page)` and `counter(pages)`, become
  margin boxes. An element with `position: running(name)` leaves the body and shows in the boxes whose content is
  `element(name)`. Margin boxes are written back as the same rules.
- `<ruby>` with its `<rt>` (and `<rb>`, `<rtc>`; `<rp>` is dropped) reads as a `Ruby` per base, with `ruby-position`
  and `ruby-align`. `text-emphasis` (with its longhands and `-webkit-` forms) sets the run's emphasis marks and
  `text-combine-upright` its `CombineUpright` (see
  [Ruby and emphasis marks](../guides/flow-documents.md#ruby-and-emphasis-marks)). The writer writes them back, ruby with
  `<rp>` parentheses for readers without ruby.
- `<nav data-toc>` is read as a table of contents field.
- A MathML `<math>` element is an equation: it lays out as math, its `Island.Text` is its linear form, and the HTML writer
  writes it back, without event handler attributes. Fences that pair in a flat row become delimiters up to 62 deep, and a
  table whose short rows would need more than 1,000 made-up cells, and more than it has, keeps them short.
- `dir` and `direction` make right-to-left paragraphs.
- Underlines and lines through text reach the elements inside, and a translucent colour is mixed with the background it
  shows over.
- Text and elements directly in a table, row group or row get a cell of their own, as browsers give them one.

## CSS layout

`display: flex` and `display: grid` read into [flex and grid containers](../guides/flow-documents.md#flex-and-grid-layout),
laid out as browsers lay them out and broken across pages between lines and rows. Each child element is an item, and text
directly in the container an item of its own.

| CSS | Read |
| --- | --- |
| Flex containers | `flex-direction`, `flex-wrap`, `flex-flow`, `justify-content`, `align-items`, `align-content`, `gap`, `row-gap`, `column-gap` |
| Flex items | `flex`, `flex-grow`, `flex-shrink`, `flex-basis`, `order`, `align-self` |
| Grid containers | `grid-template-columns` and `grid-template-rows` (lengths, `%`, `fr`, `auto`, `min-content`, `max-content`, `minmax()`, `fit-content()`, `repeat()` with a count, `auto-fill` or `auto-fit`), `grid-template-areas`, `grid-template`, `grid-auto-rows`, `grid-auto-columns`, `grid-auto-flow` with `dense`, the gaps, `justify-items`, `align-items`, `justify-content` and `place-items` |
| Grid items | `grid-area` (a name or lines), `grid-row`, `grid-column` and their `-start` and `-end` forms, `span`, negative lines, `justify-self`, `align-self`, `place-self` |
| Boxes | `margin`, `padding`, `border`, `background-color`, `border-radius`, `box-shadow` (the first outer shadow), `width`, `height`, `min-height` and `box-sizing` on containers and items |
| Positioned boxes | `position: absolute` and `fixed` with `top`, `right`, `bottom`, `left`, `width`, `height` and `z-index` |

Pages break between a container's lines and rows, and inside a line or row too tall for the room left, between its
items' lines of text and table rows, as browsers break them. A block with `border-radius` or `box-shadow` becomes a group
with a box around its blocks; other blocks keep their
borders and background as paragraph borders and shading. A table with `float: left` or `float: right` floats at that side of
the column with the text wrapping beside it, and is written back with the float. An absolutely positioned box becomes a text box floating in front
of the text (behind it for a negative `z-index`), placed on the first page's body area, or from its positioned parent's
first line; a fixed box goes in the header, so it shows on every page. `position: sticky`, subgrid, masonry, named grid
lines and `inline-flex` and `inline-grid` boxes are not laid out as such; the last two read as inline content.

## Writing

The model is written as HTML in UTF-8, with what HTML cannot hold returned as warnings. Equations, from Word, RTF,
OpenDocument or HTML, are written as MathML Core, which browsers draw. An alignment point (`&`) of an equation array is
written as `maligngroup`, which draws nothing and reads back as the alignment point, and characters XML does not allow are
left out.

| Option | Default | Does |
| --- | --- | --- |
| `ImageWriter` | None | Stores a picture and returns the URL the page uses for it, such as a file beside the page |
| `EmbedImages` | `true` | Embeds pictures no writer stored as `data:` URLs |
| `WritePageSetup` | `true` | Writes the page size, margins and simple headers and footers as `@page` rules (first and even pages' own as `@page :first` and `:left`) |
| `RevisionView` | `Final` | How tracked changes are written: `Final` as if accepted (with a `ChangesAccepted` warning), `Markup` as a redline, `Original` as if rejected |

A page colour (`Document.PageColor`) is written as the body's `background-color`. A numbered list keeps its numbers
(`start` and `value`), right-to-left paragraphs and lists get `dir="rtl"`, and a paragraph with leading or repeated spaces
is written with `white-space: pre-wrap`. A table that runs right to left is
written with `dir="rtl"`.

The page rule comes from the first section: a later section with another page setup or its own headers and footers gives a
`PageLayoutDropped` warning. A cropped picture is written cut to the part it shows (as PNG, or JPEG for a JPEG). A cropped
picture written by its address (`ImageWriter` or a linked picture) is the file as it is; a linked one gives a warning.

A link whose address runs script (`javascript:`, `vbscript:`, or `data:` of HTML or XML, SVG included) keeps its text and
is written without the address, with a warning, in HTML, MHTML and EPUB. Raw markup with `<svg>` or `<math>` whose
link cannot be taken off on its own is written as text. Comments and attribute values in raw markup that hold such a link
have its `<` written as `&lt;`.

In `Markup`, inserted text is in `<ins>` and deleted text in `<del>`, each with `data-author` and `datetime` and a class
`egap-author-1`, `egap-author-2` and so on that colours it per author, in the colours of PDF markup. A deleted paragraph is
a `<p>` holding a `<del>`. A deleted or inserted table row is a `<tr>` with the class `egap-row-deleted` or
`egap-row-inserted`; `Final` leaves deleted rows out. Text whose formatting changed is in a `<span class="egap-format-change">` whose `title` names
the formatting before, such as "Formatted. Was: not bold, 12 pt". MHTML and EPUB (`EpubSaveOptions.RevisionView`) write
the same.

## HTML to PDF

`PdfConvert.FromHtml` turns HTML into a PDF in one call, with page size, margins, header and footer bands and a table of
contents. `PdfStamp.Html` lays out a piece of HTML as a stamp on every page of a PDF, and `PageBand.Html` makes a header
or footer band styled with the page's own style sheets. [PDF export and conversion](../guides/pdf-export-and-conversion.md)
shows each one.
