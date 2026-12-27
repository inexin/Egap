# OpenDocument Text

Egap.Documents reads OpenDocument Text, the format LibreOffice and OpenOffice write and Word opens: ODT documents, OTT
templates and flat FODT files, from ODF 1.2 to 1.4. It reads them and writes them, from any document Egap reads, and
needs no add-on package.

## Reading

`OdtFormat.Load` reads a file or a stream. `Document.Load` and `Document.Identify` know ODT and OTT by the `mimetype`
entry an OpenDocument package starts with, and FODT by its root element, so a file is found whatever its extension.

```csharp
using Egap.Documents;

Document minutes = OdtFormat.Load("minutes.odt", out IReadOnlyList<ConversionWarning> warnings);
Document same = Document.Load("minutes.odt");                     // found by its mimetype entry
Document flat = OdtFormat.Load("minutes.fodt");                   // one XML file, pictures inline
minutes.SaveAsDocx("minutes.docx");
```

The reader follows the OpenDocument 1.3 specification and what LibreOffice writes. It reads:

- The package: the `mimetype` entry, the manifest, the content, styles, meta and settings parts and the pictures, and
  the same parts in one flat XML file. Document information and custom properties come from the meta part.
- Common styles as the model's styles, with their base and next style. A style LibreOffice names after one of Word's
  built-in styles gets Word's style id, such as `Heading1` for "Heading 1" and `Normal` for "Default Paragraph Style".
  Automatic styles become direct formatting, and default styles the document defaults.
- Character and paragraph formatting: fonts, sizes, colours, highlighting, underlines and strikes, raised and lowered
  text, spacing, scaling, caps, hidden text, languages, alignment, indents, spacing, line height, borders, shading,
  tab stops, keeping together and with the next paragraph, widows and orphans, and page and column breaks.
- Lists from list styles, with each level's numbering, labels and indents, numbered paragraphs too; a new list restarts
  its numbers, and a list that continues another (`text:continue-numbering`, `text:continue-list`) goes on counting.
  Headings are numbered by the outline style, and restart where the file says.
- Tables with their columns, header rows, cells spanning columns and rows, nested tables, borders, shading, padding
  and alignment.
- Page styles as sections: each master page's size, orientation, margins, columns and page numbering, its headers and
  footers, and a different first page or left page. Sections and indexes with columns become continuous sections. Hidden
  sections are left out with a warning, and saving as ODT keeps them.
- Footnotes and endnotes, comments with their ranges, authors, dates and whether they are resolved, bookmarks, and links.
- Fields as Word's fields: page numbers and counts, dates and times, document information, file names, chapters,
  sequences, references to bookmarks, sequences and notes, custom properties and mail merge columns. The number of the
  next or previous page, or one counted on from the page's own, is a formula field such as `{ = { PAGE } + 1 }`, which
  the layout works out on every page, showing nothing where that page does not exist. A table of contents
  or other index is a `TOC` field holding its entries. Fields Word has nothing like, such as variables, keep their text.
- Tracked insertions and deletions with their authors and dates, a deletion that spans paragraphs too, and inserted and
  deleted table rows as LibreOffice marks them. Tracked formatting changes are read as accepted, with a warning.
- Hyphenation: ODF turns it on per style (`fo:hyphenate`), so a style that hyphenates turns
  `DocumentSettings.AutoHyphenation` on, with that style's line limit (`fo:hyphenation-ladder-count`), zone and capitals
  switch (LibreOffice's `loext:hyphenation-zone` and `loext:hyphenation-no-caps`). Paragraphs whose style does not
  hyphenate get `SuppressAutoHyphens`.
- Ruby (`text:ruby`) as `Ruby` inlines, with the ruby style's position and alignment and the ruby text's style, and
  emphasis marks (`style:text-emphasis`) as `RunFormat.Emphasis`; the writer writes both back. ODF has no tate-chu-yoko
  of its own, so `RunFormat.CombineUpright` is not written.
- Frames: pictures (stored in the package or, in a flat file, inline), text boxes, rectangles, ellipses and lines,
  inline or floating, placed and wrapped as the frame says. A frame holding only a table, as LibreOffice writes Word's
  floating tables, is a floating table. A frame's padding is a text box's insets, and a link around a frame (`draw:a`)
  a `Hyperlink`. A text box keeps its rotation; a turned picture is shown unturned, with a warning. A picture that is a
  PDF file, as LibreOffice stores PDF images, reads as a PDF
  picture of its first page, with the frame's replacement image in `Picture.Fallback`.

Charts, formulas and other embedded objects come in as islands that keep their markup and draw the picture the file
holds for them; other drawing shapes and groups are islands too. A formula is read from its MathML, in the package or
inline in a flat file, and lays out and draws as an equation; its `Island.Text` is its linear form. A picture's crop
(`fo:clip`) is read as `Picture.Crop`, and a floating text box with no width of its own gets width 0, which the layout fits to its
text. Each of those is
reported as a `ConversionWarning`, and so is a picture the package does not hold. Markup the reader does not know is
kept in the document's extension data under the format name `odt`.

## Writing

`OdtFormat.Save` writes a document to a file or a stream, and `Document.Save` writes one to a file named .odt, .ott,
.fodt or .fott. Both return the `ConversionWarning`s for what OpenDocument could not hold. `OdtSaveOptions` picks the
kind, the ODF version, a password and whether to keep the markup an ODT input brought along.

```csharp
using Egap.Documents;

Document report = Document.Load("report.docx");
report.Save("report.odt");                                         // ODF 1.3, a package
IReadOnlyList<ConversionWarning> warnings = OdtFormat.Save(report, "report.fodt", new OdtSaveOptions
{
    Kind = OdtKind.FlatDocument,                                   // one XML file, pictures inline
    Version = OdfVersion.Odf12,                                    // for older readers
});
```

Without `Kind` the file name decides: .ott is a template, .fodt a flat document and .fott a flat template; anything else,
and a stream, is a document. `Version` is ODF 1.3 unless you pick 1.2 or 1.4. The writer follows the OpenDocument 1.3
specification and writes what the reader reads:

- Styles: the model's paragraph, character, table and list styles as common styles with LibreOffice's names for Word's
  built-in ones, the document defaults as default styles, and direct formatting as automatic styles. Automatic
  hyphenation goes on the default style and on Standard, where LibreOffice reads Word's settings.
- Lists as `text:list` with their list styles; a list that continues another goes on counting. Headings with their
  outline level.
- Sections as master pages and page layouts, with their headers and footers, a different first page (as ODF 1.3 writes
  it, or as a first master page for ODF 1.2) and different left pages, page numbering and columns. A continuous section
  with columns is a `text:section`, and so is the section before it when it has columns too. Headers of continuous
  sections, odd and even page starts and vertical alignment get a warning.
- Tables with their columns, header rows and spans (as covered cells), nested tables, borders, shading and padding.
  Cells spanning past 1,024 columns are narrowed, and rows that start or end partway across the table are filled with
  empty cells, with a warning.
- Footnotes and endnotes, comments with their ranges and replies (as LibreOffice writes them), bookmarks, links, and tracked insertions and deletions, a deletion
  across paragraphs too. Inserted and deleted table rows are marked as LibreOffice marks them. Moves are written as a
  deletion and an insertion, with a `MovesSplit` warning, and tracked format changes as accepted, with a
  `ChangesAccepted` warning.
- Fields as OpenDocument's own where there is one: page numbers and counts, dates and times, document information,
  references to bookmarks and notes, sequences (a sequence numbered by chapter keeps its number as text) and the table
  of contents. Other fields keep their last result, with a
  warning, and so does a field whose result holds tracked changes, which are kept.
- Pictures (stored in the package, inline in a flat file), text boxes, rectangles, ellipses and lines. A PDF picture is
  stored as a one-page PDF file with a PNG replacement in the same frame (`Picture.Fallback` when set), as LibreOffice
  stores PDF images, so LibreOffice shows it and exports it as vectors.

A document read from ODT keeps what the reader did not know: unknown markup, charts and other embedded objects, and the
settings part go back as they came, so an ODT to ODT round trip loses little. Set `KeepUnknownMarkup` to false to leave
them out.

## Document protection

A document's `Protection` is written as LibreOffice keeps it: read-only as the `LoadReadonly` setting, form protection
as the `ProtectForm` setting with the text in a protected section, and the ranges someone may edit as LibreOffice's
permission bookmarks. The protection's kind and password hash go in a settings entry of Egap's own, so a document Egap
writes and reads again keeps its password. Reading takes the same settings from a file LibreOffice wrote.

```csharp
using Egap.Documents;

Document form = Document.Load("application.docx");
form.Protection.Protect(ProtectionKind.Forms, "s3cret");
form.Save("application.odt");
```

## Password-protected files

Give the password in `OdtLoadOptions.Password`, or in `DocumentLoadOptions.Password` with `Document.Load`. A missing or
wrong password throws a `DocumentPasswordException`, whose `WrongPassword` tells the two apart; `PasswordCallback` is
asked for another password, with the attempt's number, until it gives a right one or null. `Document.IsEncrypted` tells
whether an ODT is encrypted, so a program can ask for the password first. `OdtSaveOptions.Password`
encrypts a package Egap writes: each file with AES-256 in CBC mode and the key from PBKDF2, as LibreOffice writes for
ODF 1.2 to 1.4, or with `Encryption = OdtEncryption.AesGcm` the whole package in one file, as LibreOffice 24.2 and later
do. A flat file cannot be encrypted.

```csharp
using Egap.Documents;

if (Document.IsEncrypted("report.odt"))
{
    Document report = Document.Load("report.odt", new DocumentLoadOptions { Password = "s3cret" });
}

Document asked = OdtFormat.Load("report.odt", new OdtLoadOptions
{
    PasswordCallback = attempt => attempt <= 3 ? Console.ReadLine() : null,
});
OdtFormat.Save(asked, "locked.odt", new OdtSaveOptions { Password = "s3cret", Encryption = OdtEncryption.AesGcm });
```

Egap reads every encryption LibreOffice writes:

| Written by | Encryption |
| --- | --- |
| LibreOffice 24.2 and later, by default | The whole package in one file, AES-256 in GCM mode, the key from Argon2id |
| LibreOffice for ODF 1.2 to 1.4, other ODF writers | Each file with AES-256 in CBC mode, the key from PBKDF2 |
| OpenOffice.org, LibreOffice for ODF 1.0 and 1.1 | Each file with Blowfish, the key from PBKDF2 |

A file whose key derivation asks for more work than any writer uses (more than 10,000,000 PBKDF2 iterations for one
file or 20,000,000 for all the package's different keys; Argon2id with more than 256 MiB, or passing over more than 1 GiB for one file or 4 GiB for all)
throws a `DocumentLimitException` instead of running for minutes. Encrypted files are held to `MaxTotalSize` and
`MaxCompressionRatio` by what they inflate to.

## Limits

An ODT package is read under `DocumentLimits` like DOCX: the number of entries, the size of each part and of all of them,
the compression ratio and the nesting depth. Pass your own in `OdtLoadOptions.Limits`, or in `DocumentLoadOptions.Limits`
with `Document.Load`; a file past a limit throws a `DocumentLimitException`.

A few bytes of XML can name content many times over, and each use is a copy. So what repeated cells and rows, a master
page's headers and footers in one section after another and a deletion marked more than once add up to is held to a
sixteenth of `MaxTotalSize` (128 MiB of XML by default), and a document's tables to 1,000,000 cells and 100,000 rows
without cells. A style takes what its nearest 63 parents set, and a named style with 63 parents or more is not based on
another.

```csharp
using Egap.Documents;

Document upload = OdtFormat.Load("upload.odt", new OdtLoadOptions
{
    Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 },
});
```
