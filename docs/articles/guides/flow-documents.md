# Flow documents

Egap.Documents holds one editable document model for DOCX, plain text and, with the add-on packages Egap.Documents.Html
and Egap.Documents.Markdown, HTML and Markdown: sections, paragraphs, runs, tables, lists, pictures, headers and footers,
notes, fields, comments and tracked changes, with Word's style model.

```csharp
using Egap.Documents;

Document doc = Document.Load("report.docx");                      // any format Egap reads, told apart by content
foreach (Paragraph p in doc.Descendants<Paragraph>())
{
    Console.WriteLine($"{p.ListLabel?.Text} {p.GetText()}");    // list labels computed as Word numbers them
}

DocumentBuilder builder = new(doc);                               // edit from code at a cursor
builder.Writeln("Added at the end.");
doc.Replace("colour", "color");                                   // also where the text crosses runs
IReadOnlyList<TextMatch> found = doc.Find("color");               // paragraph, offset and text of each match
doc.Save("report-edited.docx");                                   // what the model does not name is kept
IReadOnlyList<ConversionWarning> dropped = doc.Save("report.txt"); // the format from the extension, with what it left out
```

DOCX to DOCX is lossless: what the model does not name travels along in each node's extension data. Saving to a format that
cannot hold something, such as Markdown, returns a warning for each thing left out.

Each format also reads as members of `Document`, which forward to the format's class with the same options and warnings:

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

Document report = Document.LoadDocx("report.docx");
report.SaveAsDocx("report-copy.docx");
string text = report.ToText();                                    // as TextFormat.ToText
report.SaveAsPdf("report.pdf");
Document scanned = Document.LoadPdf("scanned.pdf");               // as PdfToDocument.Convert
```

`Document.Load` and `Save` know DOCX, PDF, plain text and Docling JSON by themselves; HTML and Markdown join them once
their add-on package is registered. Each format has its own page under [Document formats](../formats/index.md), with its
options and what it keeps. A file that cannot be read throws `DocumentException`, and an encrypted one without its password
`DocumentPasswordException`; `DocumentLoadOptions.Password` and `PasswordCallback` give the password, for PDF files too.

## Find and replace

`Replace` and `Find` on a document cover every story in it: the body, tables (nested ones too), the headers and footers
of each section, and the text in text boxes and shapes. Called on a node, such as a table or a paragraph, they cover what
is under that node. Each paragraph is matched as one string, so a placeholder that Word split over several runs is still
found, and the replacement takes the formatting of the first run the match touches. Matches never cross paragraphs. As in
Word, field codes are not text: a field's result is matched and changed, its code is left alone.
`FindOptions` sets `MatchCase`, `WholeWord` and whether text with a tracked deletion is skipped (`SkipDeletedText`, on by
default). A whole word has no letter or digit right before or after it, so `C#` and `.NET` are found as
words too.

```csharp
using System.Text.RegularExpressions;
using Egap.Documents;

Document certificate = Document.Load("certificate-template.docx");
certificate.Replace("$Name", "Kari Nordmann");                    // body, tables, headers, footers and text boxes
certificate.Replace(new Regex(@"\$Date\b"), _ => DateTime.Today.ToString("d MMMM yyyy"));
foreach (TextMatch match in certificate.Find("$Course"))
{
    string around = match.Paragraph.GetText();                    // the whole paragraph the placeholder is in
    match.Paragraph.Replace("$Course", "First aid");
}
```

For templates built with Word's MERGEFIELD fields, use [Mail merge](#mail-merge) instead.

## Threads

A `Document` is not safe to use from more than one thread at a time, for reading or for changing it. Separate documents
can be loaded, changed and saved as PDF on separate threads at once. To fill one template many times in parallel, keep
the file's bytes and load a document from them in each job, or clone the template on one thread and hand each clone to
its own job.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

byte[] template = File.ReadAllBytes("certificate-template.docx");
Parallel.ForEach(new[] { "Ola", "Kari" }, name =>
{
    Document certificate = Document.Load(new MemoryStream(template));
    certificate.Replace("$Name", name);
    certificate.SaveAsPdf($"certificate-{name}.pdf");
});
```

## Restricting editing

A document can ask the program that opens it to keep it read only, or to allow only comments, tracked changes or form
filling, with editable ranges as exceptions and a password that lifts it. Word enforces this; Egap reads and writes it.

```csharp
using Egap.Documents;

Document contract = Document.Load("contract.docx");
contract.Protection.Protect(ProtectionKind.TrackedChanges, "legal");   // every change is tracked
contract.Save("contract-for-review.docx");

if (contract.Protection.Verify("legal"))
{
    contract.Protection.Unprotect();
}
```

The [DOCX page](../formats/docx.md#editing-restrictions) has the details and the editable ranges.

## Text options

Besides fonts, sizes and colours, runs take word spacing, an overline and any OpenType feature, such as ligatures,
tabular or old-style figures and stylistic sets. Paragraphs choose where lines may break inside words. HTML's
`word-spacing`, `text-decoration: overline`, `font-feature-settings`, `font-variant-ligatures`, `font-variant-numeric`,
`word-break` and `overflow-wrap` read into the same settings. DOCX keeps the features Word has (ligatures, number forms
and spacing, stylistic sets, contextual alternates); Word has no word spacing or overline.

Thai, Lao, Khmer and Myanmar, written without spaces between words, break into lines between words that Egami's word
dictionaries find, as Word and browsers break them; before, such a line broke only at a space or overflowed. Find and
Replace with `WholeWord`, PDF text search and document comparison use the same word boundaries.

Justified and distributed paragraphs break lines as Word 2013 and later do: a line takes one more word when its spaces
can shrink to fit it, by up to a quarter of their width, so justified text often takes fewer lines than in a browser, and
they hyphenate without the hyphenation zone, as Word does.
`DocumentSettings.WordCompatibility.ShrinkJustifiedSpaces` turns this off. It follows the compatibility mode: on in
mode 15, off for files from Word 2010 and older, and off for documents read from ODT, HTML, EPUB and Markdown, whose own
applications only stretch justified lines.

With automatic hyphenation on, Word 2013 and later keep the last line of a page from ending in a hyphen: the line moves to
the next page. `DocumentSettings.WordCompatibility.AllowHyphenationAtTrackBottom` lets it stay, and
`UseWord2013TrackBottomHyphenation` off breaks the line again before the hyphenated word instead of moving it. Files from
Word 2010 and older keep their hyphens at the foot of the page.

A justified paragraph can also stretch its Arabic lines with tatweels (kashida) between letters, as Word's low, medium
and high kashida alignments do: set `ParagraphFormat.Kashida` to `KashidaLevel.Low`, `Medium` or `High` with
`ParagraphAlignment.Justify`. What the tatweels do not take goes to word spaces, and lines in other scripts justify at
spaces as before. In PDF exports the inserted tatweels are left out of the text, so copy and search give the words as typed.

In a justified paragraph the line before a manual line break (`BreakKind.Line`) stretches to the margins, as in Word,
unless `DocumentSettings.WordCompatibility.DoNotExpandShiftReturn` is set; the format page for
[DOCX](../formats/docx.md#word-compatibility) says how page and column breaks and documents from other formats differ.

```csharp
using Egap.Documents;

Document doc = new();
DocumentBuilder builder = new(doc);
builder.Font.WordSpacing = 2;
builder.Font.Overline = true;
builder.Font.Features = FontFeatures.Parse("liga=0, tnum");
builder.ParagraphFormat.WordBreak = WordBreak.Anywhere;
builder.Writeln("Invoice 2026-118: https://example.com/a/very/long/address/that/must/break");

builder.ParagraphFormat.Bidi = true;
builder.ParagraphFormat.Alignment = ParagraphAlignment.Justify;
builder.ParagraphFormat.Kashida = KashidaLevel.Medium;
builder.Writeln("تعلم اللغة العربية يفتح أبواب الأدب والعلوم والتاريخ للطلاب في كل مكان");
```

### Ruby and emphasis marks

A `Ruby` inline sets a short annotation, such as furigana or pinyin, in small type over the inlines it holds, as Word's
phonetic guide does. Its `Text` is the annotation and `TextFormat` its formatting over the base's; `FontSize` is its size
(half the base's when null) and `Raise` how far its baseline is above the base's (Word's `w:hpsRaise`), and `Position`,
`Alignment` and `Language` say the rest. Layout keeps the annotation over its base, never hanging over the characters
beside it, and makes the line tall enough for it. The annotation is not part of the paragraph's text: `GetText`, find and
replace and text output see the base, a tagged PDF puts base and annotation in RB and RT elements, and DOCX, ODT, HTML and
EPUB keep it. RTF and Markdown write the base.

`RunFormat.Emphasis` puts emphasis marks (Word's `w:em`) beside each character: a dot, a comma (CSS's sesame), a circle,
or a dot under the text. `RunFormat.CombineUpright` is tate-chu-yoko, Word's horizontal in vertical: Egap lays text out
horizontally, where it changes nothing, and keeps it for files that are read and written.

```csharp
using Egap.Documents;

Document doc = new();
Paragraph paragraph = doc.AddSection().Body.AddParagraph("Tokyo is ");
Ruby ruby = new(doc, "とうきょう") { FontSize = 5, Alignment = RubyAlignment.DistributeSpace };
ruby.Inlines.Add(new Run(doc, "東京"));
paragraph.Inlines.Add(ruby);
Run marked = paragraph.AddRun("大切");
marked.Format.Emphasis = EmphasisMark.Comma;
```

## Pictures

A `Picture` holds its image as bytes with a media type (`ImageData`; `ImageData.FromBytes` tells the type from the bytes).
Layout, rendering and PDF export draw PNG, JPEG and the other raster formats Egami reads, and EMF, WMF, SVG and
Encapsulated PostScript (EPS, `application/postscript`) as vectors. A picture placed without a size takes its own: a
raster's pixels at 96 an inch, an SVG drawing's width and height or view box.

An EPS picture is drawn by running its PostScript, so it is as sharp as the program that made it meant, and in a PDF its
text stays text; Word shows only the small preview such a file carries. The program cannot reach files or the network, and
it stops after 50 million steps, at 256 MB or after 30 seconds. A document's pictures run a billion steps together at
most; the ones after that are not run. One that fails, passes a limit, is not run or draws nothing is drawn
by the file's preview, with a `LayoutWarningKind.EpsPictureFallback` warning: Photoshop's full image (`%ImageData`), else
the TIFF preview, else the Windows metafile preview, drawn as vectors, else the EPSI bitmap. One without any of these that
passes a limit or draws nothing
is left as an empty box with a `LayoutWarningKind.PictureNotDrawn` warning. DOCX and ODT keep the EPS
file as it is. RTF, which has no EPS, writes the picture as an EMF of its vectors with a PNG beside it for readers
without EMF; a drawing whose EMF would pass 4 MB, such as a plot of many thousands of marks, goes in as the PNG alone.
HTML, EPUB and Markdown write the picture as a PNG.

A picture can also show a page of a PDF file (`ImageData.FromPdf`, or `InsertPdfPage`, `AddPdfPage` and a report's
`PdfPage`, which size it for you). Its natural size is the page's size in points, after the page's rotation. PDF export
places the page itself, so its text stays text and its drawings stay sharp; pages of one file share the fonts and images
they copy. Rendering, RTF, HTML and Markdown show the page as an image; DOCX and ODT keep the PDF beside the image (see
[Keep PDF pages in other formats](#keep-pdf-pages-in-other-formats)). `PdfExportOptions.PdfPictures` draws the pages as
images instead, and in a PDF/A export a page that cannot be made to meet the part is drawn as an image with a
`LayoutWarningKind.PdfPictureRasterized` warning.

## Barcodes

`InsertBarcode` writes a barcode as a picture of the size you give. Layout and PDF export draw it as vectors; DOCX keeps it
as an SVG picture with a PNG stand-in at 300 pixels per inch, as Word stores SVG pictures, so older readers show it too. Any
SVG picture can carry such a stand-in in `Picture.Fallback`.

```csharp
using Egami.Barcodes;
using Egap.Documents;

Document label = new();
DocumentBuilder builder = new(label);
builder.Writeln("Parcel 2026-118");
builder.InsertBarcode(Barcode.Code128("PARCEL-2026-118"), 200, 50);
label.Save("label.docx");
```

### Barcode fields

Word's own barcodes are fields: `DISPLAYBARCODE "data" TYPE [switches]`, and `MERGEBARCODE FieldName TYPE [switches]` in a
mail merge template. Egap reads them from DOCX, RTF and DOC as `FieldKind.DisplayBarcode` and `FieldKind.MergeBarcode`, keeps
their codes when it saves, and layout, PDF export and rendering draw a DISPLAYBARCODE field's symbol, in vectors, in place
of its result, as Word does. The types are Word's: `QR`, `CODE128`, `CODE39`, `NW7` (Codabar), `EAN13` and `JAN13`, `EAN8`
and `JAN8`, `UPCA`, `UPCE`, `ITF14` and `CASE`, and `JPPOST` (the Japan Post customer barcode). The switches:

| Switch | Meaning |
| --- | --- |
| `\s n` | Scale in percent, 10 to 1000. |
| `\h n` | Height in twips: a linear symbol's bars, or a QR Code's side; at most 31680 (22 inches). |
| `\r n` | Rotation in quarter turns clockwise, 0 to 3. |
| `\f n`, `\b n` | Foreground and background colour, 0xRRGGBB; no background by default. |
| `\t` | The text under a linear symbol. |
| `\q n` | QR error correction, 0 to 3 or L, M, Q, H. |
| `\p` | EAN and UPC style: `SUP2` and `SUP5` take an add-on after a space in the data. |
| `\x` | Puts right a wrong check digit (EAN, JAN, UPC, ITF-14). |
| `\d`, `\c` | Code 39 and NW7 start and stop characters, ITF-14 style: Egap always draws them, and bearer bars. |

Word does not say what size it draws a symbol at, so Egap draws each at its standard's nominal size at 100 %: an X of
0.33 mm for EAN and UPC, 1.016 mm for ITF-14, 0.254 mm for Code 128, Code 39 and NW7, the manual's 0.6 mm for Japan Post and
0.53 mm for a QR Code module. Data a type cannot hold draws nothing, and the field shows its stored result (Word shows an
error there). A mail merge makes each MERGEBARCODE field the DISPLAYBARCODE field of its value, with the same type and
switches, as Word does; one without a value is removed with a warning.

```csharp
using Egap.Documents;

Document label = new();
Paragraph paragraph = label.AddSection().Body.AddParagraph("Track your parcel: ");
paragraph.AddField("DISPLAYBARCODE \"https://egap.dev/t/118\" QR \\q 3 \\s 80");
paragraph.AddRun(" ");
paragraph.AddField("DISPLAYBARCODE \"490123456789\" JAN13 \\t");
label.Save("label.docx");
```

## Fields

`Document.UpdateFields` recomputes every field Egap understands, and `Field.Update` one of them: DATE, TIME and the other
dates, document properties (AUTHOR, TITLE, DOCPROPERTY and the rest), DOCVARIABLE, FILENAME, REF, NOTEREF, SEQ, STYLEREF, HYPERLINK,
IF, formulas, TOC, INDEX and, with a resolver you give, INCLUDETEXT. Fields are updated in the order Word updates them, nested fields before the field that holds them, so
an IF or a formula reads their new results. Page fields (PAGE, NUMPAGES, SECTIONPAGES, PAGEREF) are filled in by layout,
and so is a formula that adds to or takes from the page number, such as `{ = { PAGE } - 1 }`;
locked fields and fields Egap does not know keep the result they have, as does a DOCPROPERTY field naming a property the
document does not have (Company or Pages, which only Word holds, say). A field with more than 64 levels of fields inside it
is not read as a field; Word stops at 20. A field's `\*` format (`Upper`, `ROMAN`, `CardText`
and the rest) and `\#` numeric picture apply to its new result; as in Word, `CardText` and `OrdText` write lower case unless
`FirstCap`, `Caps` or `Upper` is added. An updated result keeps the character style of the old one, and its tabs and line
breaks are `Tab` and `Break` inlines. `Field.Code` and `Field.Result` show a nested field's result, never its code.

A STYLEREF field shows the text of the nearest paragraph with the style (`STYLEREF 1` names Heading 1), or with `\n`,
`\s`, `\r` or `\w` that paragraph's number. It keeps its result when the number is not one Egap can give.

A SEQ field with `\s n` starts again at 1 after a heading of level 1 to n, as chapter numbering of captions does. A REF
field that shows a paragraph's number or position (`\n`, `\r`, `\w` or `\p`) keeps the result it has. One update writes at
most 16 million characters into results longer than 1,024 characters; a field past that keeps its result, and so do the
REF and STYLEREF fields after it.

A `\#` picture works as Word's: `0` shows a digit or a zero, `#` a digit or a space, `x` drops the digits to its left (after
the decimal point it rounds there), a comma groups the digits by thousands, `-` and `+` show the sign, text in apostrophes
and other characters show as they are, and semicolons split the picture into the positive, negative and zero cases:
`$#,##0.00;($#,##0.00);'none'` shows 1234.5 as `$1,234.50`, -8 as `($8.00)` and 0 as `none`.

### Formula fields

A formula field (`FieldKind.Formula`) is `=` and an expression: numbers, `+ - * / ^`, `%` after a number (`8%` is 0.08),
the comparisons `= <> < <= > >=` (1 when true, 0 when not) and parentheses; Word's functions `ABS`, `AND`, `AVERAGE`,
`COUNT`, `DEFINED`, `FALSE`, `IF`, `INT`, `MAX`, `MIN`, `MOD`, `NOT`, `OR`, `PRODUCT`, `ROUND`, `SIGN`, `SUM` and `TRUE`;
bookmark names (the number a bookmark holds) and nested fields. In a table cell a formula reads the table's cells: `B2` or
`R2C2`, ranges such as `A1:C3`, `B:B` and `2:2`, lists such as `A1,B3`, and `LEFT`, `RIGHT`, `ABOVE` and `BELOW`, the
numbers next to the field's cell up to the first empty or text cell after them. As in Word, a row's cells count in order
whatever columns they span, and `RnCn` names single cells only. `SUM(Prices B:B)` reads a column of the table the
bookmark `Prices` is in. A cell's number may have digit grouping (`1,234.50`), a minus sign or parentheses, a percent
sign and a currency symbol set apart by a space (`€ 2.25`). Other text, such as `$1.50` or `12 kg`, stops a run of
numbers, but when `LEFT`, `RIGHT`, `ABOVE` or `BELOW` meets it before any number it reads the numbers in it, as Word
does. The decimal symbol and the separator between a function's arguments are the document's (Word's `decimalSymbol`
and `listSeparator` settings), a period and a comma unless the file names others. Without a `\#` picture a result shows
at most two decimals, its digits grouped when a cell number it read was, and a negative result in parentheses when a
cell number was written so. A formula that cannot be worked out shows Word's error text, such as `!Zero Divide`,
`!Syntax Error, $` or `!Undefined Bookmark, TOTAL`. So does one whose parentheses, signs, functions and powers nest
more than 256 deep.

```csharp
using Egap.Documents;

Document invoice = new();
Table table = invoice.AddSection().Body.AddTable(3, 2);
table.Rows[0].Cells[0].AddParagraph("Bolts");
table.Rows[0].Cells[1].AddParagraph("4.50");
table.Rows[1].Cells[0].AddParagraph("Nuts");
table.Rows[1].Cells[1].AddParagraph("1,200.00");
table.Rows[2].Cells[0].AddParagraph("Total");
Field total = table.Rows[2].Cells[1].AddParagraph().AddField("= SUM(ABOVE) \\# \"$#,##0.00\"");
invoice.UpdateFields();
Console.WriteLine(total.Start.GetField()!.Result); // $1,204.50
```

An IF field compares numbers as numbers: a formula, a nested field's result or a bookmark holding one, as in
`IF { = SUM(ABOVE) } > 100 "Yes" "No"`; without the false text it shows nothing then. Other operands compare as text, `=` and `<>` with Word's `*` and `?` wildcards. A
nested field's result is one operand, with or without quotes around the field, also when it has spaces or is empty. A
mail merge works out its IF fields the same way.

### Document variables

`Document.Variables` holds a document's variables (Word's document variables): text values by name, which a DOCVARIABLE
field (`FieldKind.DocVariable`) shows. Names compare without regard to case, as in Word. A field naming a variable the
document does not have shows Word's text, `Error! No document variable supplied.` (one that names none,
`Error! Document Variable not defined.`), whatever its switches. DOCX (`w:docVars`), RTF (`\docvar`) and DOC read the
variables and DOCX and RTF write them; OpenDocument has no document variables, so saving as ODT leaves them out with a
warning. `Clone` and mail merge copy them, and a comparison's document has the variables of the one it was built on.

```csharp
using Egap.Documents;

Document letter = new();
letter.Variables["Customer"] = "Acme AS";
Paragraph greeting = letter.AddSection().Body.AddParagraph("Dear ");
Field customer = greeting.AddField("DOCVARIABLE Customer");
letter.UpdateFields();
// The field's result, customer.Start.GetField()!.Result, is now "Acme AS".
```

### Included text

An INCLUDETEXT field (`FieldKind.Include`) shows the text of another document, or of a bookmark in it:
`INCLUDETEXT "parts/terms.docx" Payment`. **Egap reads no file for an INCLUDETEXT field on its own.** `UpdateFields()`
and `Field.Update()` leave every INCLUDETEXT field's result as it is; only an update with
`FieldUpdateOptions.IncludeResolver` set includes anything, and the resolver decides what each field gets. A document from
someone else can name any path or address in a field code, so never pass a resolver that opens whatever path it is given.
`FieldIncludes.FromFolder(folder)` gives one that loads documents from under one folder only: a relative path is taken
from that folder, and a path that leads out of it (`..`, another drive, a rooted path, a symbolic link or junction), a UNC
path or an address (`https:`, `file:`), or a file that is not a word-processing or text document (.docx, .doc, .rtf, .odt,
.html, .md, .txt and their template kinds) is refused, and the field keeps its result. A resolver of your own gets a
`FieldInclude` with the field's `Path` and `Bookmark`, and `Including`, the include a nested field came in with; it returns
the `Document` to include, or null to refuse.

```csharp
using Egap.Documents;

Document letter = Document.Load("letter.docx");
letter.UpdateFields(new FieldUpdateOptions { IncludeResolver = FieldIncludes.FromFolder("parts") });
letter.Save("letter-updated.docx");
```

The included document's paragraphs and tables become the field's result, as Word splices them in: the first paragraph's
text runs on after the field's start, and a whole document brings its last paragraph mark along, so the rest of the
field's paragraph starts a new paragraph after it (a bookmark's part runs on into it). Styles are found by name in this
document, and the ones it does not have are copied; lists keep their numbering. A bookmark the document does not have
shows `Error! Bookmark not defined.` Fields in the included text are updated in this document, as Word does (a TITLE
shows this document's title), unless the field has `\!`, which keeps their results from the included document.
Included text can include more, twenty levels deep as in Word, where a field keeps its result; so a document that
includes itself, directly or through others, stops there with no error, as it does in Word. One update includes at most
1,000 documents, after which INCLUDETEXT fields keep their results. The `\c`, `\t`, `\x` and `\n` switches (converter,
XSL transform, XPath and namespaces) are kept in the code and ignored.

### Index

An XE field (`FieldKind.IndexEntry`) marks an index entry and shows nothing: `XE "Fruit:Apple"`, where a colon starts a
sub-entry (up to nine levels; `\:` is a colon in the text). `\b` and `\i` make its page number bold or italic, `\r Name`
gives the pages of the bookmark `Name` as a range (`4–6`), `\t "See Fruit"` shows that text in place of a page number,
`\f x` gives the entry a type and `\y` its yomi, the text it sorts by.

An INDEX field (`FieldKind.Index`) lists the entries in the document's body when the fields are updated: one paragraph per
entry, in the built-in styles Index 1 to Index 9 by level (`BuiltInStyle.Index1` and on), sorted as Word sorts them in
the document's language (or the one `\z` gives by its LCID, such as `\z "1044"` for Norwegian), case left out. An entry
marked more than once lists each page once, separated by `, `. **Updating an INDEX field lays the document out**, as Word
does, to find the page each entry is on, and writes the numbers as plain text; it lays the document out again while the
new index moves entries to other pages, at most three times. Updates of documents without an INDEX field lay nothing
out. As in Word, the index ends with a paragraph mark, so the field's end is in a paragraph of its own after the last
entry, with the look the field's paragraph had. Without entries the field shows Word's text, `No index entries found.`

| INDEX switch | What it does |
|---|---|
| `\h "A"` | A heading in the Index Heading style over each letter's entries, the letter put in place of the `A`. As in Word, a letter whose accent the sort order ignores goes under the plain letter (É under E, and in English Å under A), a ligature sorted as two letters under the first (Æ under A in English), and an entry that starts with a digit or symbol under that character. `\h " "` leaves a blank line. |
| `\c "2"` | Two columns (up to four), when the index is all its section holds; an index sharing its section with other text leaves the section's columns as they are. Word instead puts the index between continuous section breaks of its own, so its field spans sections, and Egap does not load such a field from Word's file: its paragraphs load as text. |
| `\e ", "` | What goes between an entry and its first page number, and before a cross-reference when there is no `\k`; a tab character gives a tab. |
| `\l ", "` | What goes between page numbers. |
| `\g "–"` | What goes between the first and last page of a range. |
| `\k ". "` | What goes before a cross-reference (`\t`); several are separated by the `\l` separator. |
| `\r` | Run-in: the sub-entries, at every level, follow on their main entry's line, after a colon, separated by semicolons. |
| `\s Chapter`, `\d "-"` | Each page number has the number of the last `SEQ Chapter` field before it in front, with the `\d` separator: `2-14`, and a range's last page its own chapter's: `1-9–2-3`. |
| `\b Name` | Only the entries inside the bookmark `Name`. |
| `\f x` | Only the entries of type `x`; without `\f`, the entries with no type or type `I`. |
| `\p "a--m"` | Only the entries whose first character sorts from `a` to `m`, so in English Æ and Å are in and É, which sorts after e, is not. |
| `\y` | Sorts by each entry's yomi, where it has one. |
| `\z "1033"` | The language to sort in, by its LCID. |

```csharp
using Egap.Documents;

Document book = new();
Body body = book.AddSection().Body;
Paragraph apples = body.AddParagraph("Apples grow on trees.");
apples.AddField(@"XE ""Fruit:Apple""");
apples.AddField(@"XE ""Apple"" \b");
body.AddParagraph().AddField(@"INDEX \h ""A""");
book.UpdateFields();
// The index: the headings A and F, "Apple, 1" with the 1 in bold, then "Fruit" with "Apple, 1" under it.
```

## Mail merge

`FillMergeFields` fills a template's MERGEFIELD fields from one record. Each field becomes plain text in its own
formatting, written with its number (`\#`), date (`\@`) and text (`\*`) formats and the text it puts before and after a
value (`\b`, `\f`); IF fields that test the values are worked out and left as text; one that also shows a
page number stays a field. `MergeData` makes records from dictionaries, rows
with column names and objects, without reflection that trimming would break. Implement `IMergeData` to read records
from anywhere else. Fields the record has no value for are removed, each with a warning.

```csharp
using Egap.Documents;

Document letter = Document.Load("letter.docx");
IReadOnlyList<ConversionWarning> missing = letter.FillMergeFields(MergeData.From(new Dictionary<string, object?>
{
    ["Name"] = "Kari Nordmann",
    ["Amount"] = 1234.5m,
    ["Due"] = new DateOnly(2026, 11, 1),
}));
letter.Save("letter-kari.docx");
```

A region repeats once per record of a sequence in the data: the rows or paragraphs from a `TableStart:Lines` merge field to
a `TableEnd:Lines` one, or a table row whose fields are all named `Lines.Something` (with a table inside a table, the
innermost such row). Regions nest, and a field a line does not have is read from the record around it. `MailMerge` makes one document per record, as the sequence is read, and
`MailMergeAll` one document of them all, each record starting on a new page (or as `Separator` says).

```csharp
using Egap.Documents;

Document template = Document.Load("invoice-template.docx");
IEnumerable<IMergeData> customers = MergeData.From(["Name", "City"], [["Ola", "Oslo"], ["Kari", "Bergen"]]);
int number = 1;
foreach (Document invoice in template.MailMerge(customers))
{
    invoice.Save($"invoice-{number++}.docx");
}

Document statements = template.MailMergeAll(customers, new MailMergeOptions { OnWarning = w => Console.WriteLine(w) });
```

## Comparing documents

`DocumentCompare.Run` compares two versions of a document and returns a new one with the differences as tracked changes,
as Word's *Compare* does, and the list of those changes. [Comparing documents](comparing-documents.md) has the details.

```csharp
using Egap.Documents;
using Egap.Documents.Comparing;

DocumentComparison comparison = DocumentCompare.Run(Document.Load("contract-v1.docx"), Document.Load("contract-v2.docx"));
comparison.Document.Save("contract-redline.docx");
```

## Page layout

`Layout` breaks the document into pages, with floats, columns, headers and footers, and footnotes. Each page draws onto any
Egami canvas. A footnote is at the foot of the page of its reference, and where the section has columns, at the foot of
the column and as wide as it. A footnote too long for its page goes on at the foot of the next one. A table goes on in the next column or page between its rows, between a row's lines when the
row is too tall for the room left, and through a vertically merged cell; a nested table's row taller than a page does the
same. A continuous section starts below the longest column before it, or on the next page when nothing of it fits.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;

Document doc = Document.Load("report.docx");
DocumentLayout pages = doc.Layout();                              // pages, lines and boxes linked to the model
pages.Pages[0].Render(dpi: 150).Save("page1.png");
```

A group of blocks (a block content control) can say how it is placed across pages: kept together on one page, started
on a new page when less than some height is left, never split, cut where the page ends, or drawn smaller to fit the room
left. HTML's `break-inside: avoid` on a box of several blocks makes such a group. A paragraph can be clamped to a number
of lines, ending in an ellipsis (HTML's `-webkit-line-clamp`); table rows marked as footer rows repeat at the bottom of
each page the table continues from; and a section can balance its last page's columns. Word keeps the content, not
these settings.

```csharp
using Egap.Documents;

Document invoice = new();
DocumentBuilder builder = new(invoice);
builder.Writeln("Lines of the invoice...");
ContentControl totals = builder.StartGroup();
totals.Paging = new GroupPaging { KeepTogether = true, EnsureSpace = 120 };
builder.Writeln("Subtotal: 1 200 NOK");
builder.Write("Total: 1 500 NOK");
builder.EndGroup();
```

Margin boxes put text in the page margins, as CSS's `@page` margin boxes do: a box in each corner and three along each
edge, on every page of the section or only the first. They hold PAGE and NUMPAGES fields for page numbers and sit beside
the headers and footers without moving the body. HTML's `@top-left`, `@bottom-center` and the other margin box rules read
into them, `counter(page)` and `counter(pages)` included, and write back the same way. An element with
`position: running(name)` leaves the body and shows in the boxes whose content is `element(name)`. DOCX has no margin boxes, so the
top and bottom ones are saved as a three-part table in the header or footer; the corner and side boxes are left out with
a warning.

```csharp
using Egap.Documents;

Document report = Document.Load("report.docx");
DocumentBuilder builder = new(report);
builder.MoveToMarginBox(MarginBoxPosition.TopLeft);
builder.Write("Quarterly report");
builder.MoveToMarginBox(MarginBoxPosition.BottomRight);
builder.Write("Page ");
builder.InsertField("PAGE");
builder.Write(" of ");
builder.InsertField("NUMPAGES");
builder.MoveToMarginBox(MarginBoxPosition.TopLeft, firstPage: true);   // an empty box: no title on the cover
```

Layout hyphenates words at line ends where the document asks for it, as Word does: `DocumentSettings.AutoHyphenation`
turns it on, `ConsecutiveHyphenLimit` limits the lines in a row that end in a hyphen, `HyphenationZone` (Word's 18
points by default) keeps short words whole when the line would leave less room than that, in justified paragraphs too,
and `HyphenateCapitals` says whether words in capitals break. A paragraph with `SuppressAutoHyphens` is not hyphenated.
Each run's language picks the dictionary from `LayoutOptions.Hyphenation`, Egami's built-in patterns for some 35
languages by default; text in a language with no dictionary is not hyphenated, and a `HyphenationDictionaryMissing`
warning names the language. In a PDF, an automatic hyphen is marked as a soft hyphen, so copied and searched text reads
the word whole. `LayoutOptions.LineFill = LineFill.Optimal` chooses the line breaks that suit each paragraph as a whole,
as TeX does, for more even spacing; the default fills each line as far as it goes, as Word does.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;

Document doc = Document.Load("report.docx");
doc.Settings.AutoHyphenation = true;
doc.Settings.ConsecutiveHyphenLimit = 2;

// Egami.Fonts.Layout's types: the built-in dictionaries plus one for a language Egami does not ship.
Egami.Fonts.Layout.HyphenationDictionaries dictionaries = new(Egami.Fonts.Layout.HyphenationDictionaries.BuiltIn);
using (FileStream patterns = File.OpenRead("hyph-sv.tex"))
{
    dictionaries.Add("sv", Egami.Fonts.Layout.Hyphenator.Load(patterns));
}

DocumentLayout pages = doc.Layout(new LayoutOptions { Hyphenation = dictionaries, LineFill = Egami.Fonts.Layout.LineFill.Optimal });
foreach (LayoutWarning warning in pages.Warnings)
{
    Console.WriteLine(warning);                                     // e.g. no dictionary for a language
}
```

A floating picture, shape or text box (`FloatingPlacement`) with square, tight or through wrap keeps text on the sides
its `WrapSide` says. With `WrapSide.Both`, the default and Word's "both sides", a line beside it fills the gap on its left
and then the gap on its right at the same height, each gap a line of its own for breaking and justification, as Word
lays it out; a gap narrower than a quarter of an inch (18 points) stays empty, and so does a gap the next word does not
fit in. `Largest`, `Left` and `Right` keep the text on one side. Top and bottom moves the text below it, and behind and in
front leave the text alone.

A float anchored in a table cell is placed against the cell, as Word lays it out: column and margin anchors are the
cell's text area, page anchors its outer edges, a paragraph anchor the paragraph in the cell, and an offset that would
take it past the cell's right edge brings it back to end there. The cell's lines wrap around it as they do in the body,
and the row grows to hold its bottom (not for one behind or in front of the text).
With `FloatingPlacement.LayoutInCell` off, Word 2010 and earlier (`CompatibilityMode` below 15) place the float on the
page as in the body; later versions ignore it.

A table with a `TableFormat.Position` floats: it sits where its anchors and alignment or offsets put it (the text, the
margins or the page), text after it wraps on both sides of it as Word wraps it (on the side with more room for a table
read from HTML or made by a report), and when it does not fit it goes on at the top of
the next page's body with its header rows repeated. The text after a table that breaks follows it on the page where it
ends, unless `WordCompatibility.AllowTextAfterFloatingTableBreak` is on; `DoNotBreakWrappedTables` keeps it on one page,
and `AllowOverlap = false` moves it down until it clears the floating tables before it. A paragraph with a
`ParagraphFormat.Frame` is an old-style Word frame: it and the paragraphs after it with the same frame are placed the same
way and never split, and a frame with a `DropCap` is a large first letter that the next paragraph wraps beside. A
floating table in a table cell floats in the cell, placed against it as a floating picture there is and kept whole, a
floating table's cell included; in every compatibility mode its position gives its edge, as Word 2013's layout places a
table. One in a header or footer floats on the page, whole: the body's text wraps around it, and in compatibility mode 15
the header's or footer's text does too, while the header does not grow to hold it. One in a note or text box, and frames in headers, footers, notes, text boxes and cells, are laid out in the text. DOCX reads and writes
both (`w:tblpPr`, `w:tblOverlap`, `w:framePr`), HTML reads `float: left` and `float: right` on a table as a floating
table and writes it back, and a report table floats with `Floating`.

```csharp
using Egap.Documents;

Document doc = new();
Body body = doc.AddSection().Body;
Table facts = body.AddTable(3, 2);
facts.Format.Position = new TablePosition
{
    HorizontalAnchor = HorizontalAnchor.Margin,
    HorizontalAlignment = FloatingAlignment.End,      // against the right margin
    VerticalAnchor = VerticalAnchor.Paragraph,         // where the text after it starts
    DistanceLeft = 9,                                   // the text keeps 9 points away
};
body.AddParagraph("This text wraps beside the table on the left.");

Paragraph cap = body.AddParagraph("O");
cap.Format.Frame = new FramePosition { DropCap = DropCap.Drop, DropCapLines = 3 };
body.AddParagraph("nce upon a time, the first letter of this paragraph sat three lines tall.");
```

`InsertTableOfContents` writes a TOC field and builds its entries from the headings, each linked to its heading. Layout
fills in the page numbers, as it does for every PAGEREF field. HTML's `<nav data-toc>` is read as such a field.

An entry of a numbered heading starts with its number. A TOC field without `\o`, `\u`, `\t` or `\c` lists the headings of
every level, and one with `\c "Figure"` (Word's table of figures) the captions that `SEQ Figure` fields number. `\b` lists
only what a bookmark covers, `\n 1-2` leaves the page numbers off those levels, and `\p " - "` puts that text before the
page number instead of a dotted tab. A TOC field whose entries only `\a`, `\f` or `\l` choose keeps its result.

```csharp
using Egap.Documents;

Document handbook = Document.Load("handbook.docx");
DocumentBuilder builder = new(handbook);
builder.MoveToDocumentStart();
builder.InsertTableOfContents();
builder.InsertParagraph();
```

With `Strict`, layout throws a `LayoutException` naming the node and the page instead of degrading: a word too long for
its column, a table or picture past the page, a character no font has, or a font with no stand-in. `FontSettings.Portable`
uses only the document's embedded fonts and the bundled substitutes, never the system's, so a document prints the same
on every machine; with a deterministic save the PDF bytes are the same too. Both suit documents your own code builds;
for converting other people's files, leave them off and read the warnings.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;

Document report = Document.Load("report.docx");
try
{
    DocumentLayout pages = report.Layout(new LayoutOptions { Strict = true, Fonts = FontSettings.Portable });
}
catch (LayoutException e)
{
    Console.WriteLine($"{e.Problem} on page {e.PageIndex + 1}: {e.Message}");
}
```

A layout's `Warnings` list what it laid out differently from what the document asks for, each with the node and its
page. A floating table floats in a section's body, headers and footers and their table cells, a framed paragraph only
in the body. A floating table in a note or text box is laid out in the text where it sits, as Word lays it out, with no
warning. One inside another floating table, and a framed paragraph in a note, text box, header, footer or cell, is laid
out in the text there with a `FloatLaidOutInline` warning. A SmartArt diagram draws from the drawing
Word stores beside it, shapes, text and all; a file that stores none (Word 2007 wrote none) draws the diagram's text as a
stack of blocks in the theme's accent colours, with a `SmartArtDrawnAsList` warning. Saving as PDF keeps no layout, so give
`LayoutOptions.OnWarning` to hear of them; `egap convert` prints them as warnings.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;

Document letter = Document.Load("letter.docx");
foreach (LayoutWarning warning in letter.Layout().Warnings)
{
    Console.WriteLine(warning);
}

letter.SaveAsPdf("letter.pdf", new PdfExportOptions
{
    Layout = new LayoutOptions { OnWarning = warning => Console.WriteLine($"{warning.Kind} on page {warning.PageIndex + 1}") },
});
```

### Page colour

`Document.PageColor` is the colour of every page, as Word's Design > Page Color sets it: a fixed colour or a theme colour
with its tint or shade. Page images and PDF exports draw it under everything else on each page; null (the default) leaves
the pages white. A Word file's fill effects (a gradient, texture, pattern or picture as the background) draw too, and are
saved back as they were read until you set the colour. DOCX, ODT and RTF keep the colour, and an HTML export makes it the
body's background colour.

Fill effects repeat as Word's PDFs draw them, from each page's top left corner and the same on any page size. A gradient
is a wave that repeats every 122.88 by 92.16 point box (a slanted one every two boxes), a radial gradient is a tile of 123
by 92.28 points, and a frame picture is a small tile of every third pixel, at 0.12 points a picture pixel. A pattern is
drawn as Word shows it on screen, where Word's PDF often reduces it to a single colour. A multi-colour gradient is
stretched over the page. Word draws a fill effect only when the background has a page colour of its own, and so does Egap.

`LayoutOptions.DrawPageColor` and `PdfExportOptions.DrawPageColor` set to `false` leave the pages white. Word itself puts
the page colour in its PDFs and prints only when File > Options > Display > "Print background colors and images" is on,
which it is not by default; that option is Word's own and is not stored in the file.

## Flex and grid layout

A `FlexContainer` lays its items out in a row or a column, as CSS flexbox does: each item starts from its basis or its
content's width, takes a share of the space left by its grow factor or gives some up by its shrink factor, and lines up
along and across its line by the container's `JustifyContent` and `AlignItems`. With `Wrap`, items that do not fit go on
the next line. A `GridContainer` places its items in columns and rows of tracks, as CSS grid does: tracks in points, per
cent, fractions of what is left (`fr`) or sized to their content, items placed by line, span or named area, and the rest
filled in by automatic placement. Pages break between a flex container's lines and between a grid's rows, and inside a
line or row too tall for the room left; rows an item spans stay together, unless they are taller than a page.

```csharp
using Egap.Documents;

Document invoice = new();
Body body = invoice.AddSection().Body;

FlexContainer header = new(invoice) { Layout = new FlexLayout { JustifyContent = LayoutAlignment.SpaceBetween, ColumnGap = 12 } };
header.AddItem("Acme Ltd");
header.AddItem("Invoice 2026-118").Box = new BoxStyle { PaddingLeft = 6, Width = TableWidth.Points(160) };
body.Blocks.Add(header);

GridContainer lines = new(invoice)
{
    Layout = new GridLayout { Columns = [GridTrack.Fraction(1), GridTrack.Points(60), GridTrack.Points(80)], ColumnGap = 6, RowGap = 2 },
};
foreach (string cell in (string[])["Item", "Qty", "Price", "Paper", "2", "40 NOK"])
{
    lines.AddItem(cell);
}

GridItem total = lines.AddItem("Total: 80 NOK");
total.Column = 2;
total.ColumnSpan = 2;
body.Blocks.Add(lines);
```

A `BoxStyle` draws a box around a container, an item or a group of blocks: margins, padding, borders, a background,
rounded corners and a shadow, with a width and a least height. A group with a box breaks across pages like any other
blocks; its box is drawn open where it breaks. Rounded corners and shadows draw on every Egami canvas; in a PDF a blurred
shadow is drawn as an image.

```csharp
using Egap.Documents;

Document letter = new();
ContentControl card = new(letter)
{
    Box = BoxStyle.Padded(10).WithBorder(new Border(BorderStyle.Single, 1, DocumentColor.FromHex("336699"))) with
    {
        Background = DocumentColor.FromHex("F4F8FC"),
        CornerRadius = BoxCorners.All(6),
        Shadow = new BoxShadow(0, 2, 6) { Opacity = 0.3 },
        MarginTop = 12,
    },
};
card.AddParagraph("Paid in full on 21 October.");
letter.AddSection().Body.Blocks.Add(card);
```

HTML's `display: flex` and `display: grid` read into these containers, with the properties listed on the
[HTML](../formats/html.md#css-layout) page; a box with `border-radius` or `box-shadow` becomes a group with a box. DOCX has
no such containers, so a container is saved as a borderless table with its items in the cells, and a boxed group as a
one-cell table; Word keeps the content and the cells' backgrounds, borders and padding, not the corners or the shadow.

A text box can fit its text (`FitToText`), have its own insets (`TextInsets`), rounded corners (`CornerRadius`) and a
shadow (`Shadow`). HTML's absolutely positioned and fixed boxes read as such text boxes, floating in front of the text.

For PDF output, see [PDF export and conversion](pdf-export-and-conversion.md).

## Recipes

Short answers to common tasks in this area.

### Cancel a slow load or layout

Loading, layout and PDF export take a `CancellationToken`, so a server can give up on a file that takes too long. There
is no timeout setting: a token from a `CancellationTokenSource` with a delay is one. A cancelled call throws
`OperationCanceledException`. The token is checked before each block or paragraph is read, before each paragraph is laid
out, and before each page and picture is drawn, so a call stops soon after it is cancelled.

```csharp
using Egap.Documents;
using Egap.Documents.Layout;

using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
try
{
    Document document = await Document.LoadAsync("upload.docx", cancellationToken: timeout.Token);
    DocumentLayout layout = document.Layout(null, timeout.Token);
    Console.WriteLine($"{layout.Pages.Count} pages");
}
catch (OperationCanceledException)
{
    Console.WriteLine("The file took longer than 30 seconds.");
}
```

`Document.LoadAsync`, `DocxFormat.LoadAsync`, `HtmlFormat.LoadAsync`, `EpubFormat.LoadAsync` and `EmailFormat.LoadAsync`
read the file asynchronously, then parse it on the calling thread with the token; nothing runs on another thread behind
your back. The other format classes (`RtfFormat`, `OdtFormat`, `MarkdownFormat`) take a token in their `Load` overloads.
A call without a token works as before.

### Place a page of a PDF file

A drawing, a scanned form or a page of another report goes in as a picture. Give one side to keep the page's proportions;
give neither for the page's own size. Read the file once and pass the same bytes for each page, so its fonts are written
once.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

byte[] drawing = File.ReadAllBytes("site-plan.pdf");

Document document = new();
Paragraph paragraph = document.AddSection().Body.AddParagraph();
paragraph.AddPdfPage(drawing, pageNumber: 2, width: 400).Description = "Site plan, ground floor";

// The finished page without its printer's marks.
paragraph.AddPdfPage(drawing, pageNumber: 3, width: 400, box: PdfPageBox.TrimBox);

document.SaveAsPdf("report.pdf", new PdfExportOptions { Tagged = true });
```

### Keep PDF pages in other formats

A PDF picture keeps its PDF in DOCX and ODT files, so a document saved and read back still exports the page as vectors.

- DOCX shows a PNG of the page, which Word and other readers display, and keeps the PDF file beside it. Egap reads the
  PDF back; Word keeps it when it saves the file again.
- ODT stores the page as a one-page PDF with a PNG replacement in the same frame, as LibreOffice does. LibreOffice shows
  the page and exports it to PDF as vectors.
- HTML and Markdown write a PNG of the page.

Reading works the other way too. HTML's `img`, `object`, `embed` and `iframe` elements that show a PDF file, and
Markdown image links to a PDF file, become PDF pictures. A `#page=N` fragment picks the page; without one, it is page 1.
Pictures in DOCX and ODT files that hold a PDF read as PDF pictures, with the PNG they show in `Picture.Fallback`.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

byte[] drawing = File.ReadAllBytes("site-plan.pdf");

Document document = new();
document.AddSection().Body.AddParagraph().AddPdfPage(drawing, pageNumber: 2, width: 400);
document.SaveAsDocx("plan.docx");

// Read back, the picture is still page 2 of the PDF, so the export draws it as vectors.
Document read = Document.Load("plan.docx");
read.SaveAsPdf("plan.pdf");
```

### Give the pages a colour

```csharp
using Egap.Documents;
using Egap.Documents.Layout;

Document document = new();
document.AddSection().Body.AddParagraph("On a light blue page.");

// Accent 1, lighter 80 %, as Word's colour picker offers it.
document.PageColor = DocumentColor.FromTheme(ThemeColor.Accent1, tint: 0.8);
document.SaveAsPdf("blue.pdf");
document.SaveAsDocx("blue.docx");

// The same pages on white, for a printer.
using var page = document.Layout(new LayoutOptions { DrawPageColor = false }).Pages[0].Render(96);
```

### Put a letterhead behind the text

A letterhead is a page of a PDF file, as big as the page, behind the text. It sits in the section's headers, so it is on
every page, and what the headers hold stays in front of it. Give a second page for the pages after the first: the section
then gets a different first page. Set the page size first, since the letterhead takes the page's size.

```csharp
using Egap.Documents;

byte[] paper = File.ReadAllBytes("company-paper.pdf");

Document document = new();
Section section = document.AddSection();
section.PageSetup.PageWidth = 595.28;
section.PageSetup.PageHeight = 841.89;
section.Body.AddParagraph("Dear customer,");

// Page 1 of the file on the first page, page 2 on the rest.
section.SetLetterhead(PdfLetterhead.From(paper, firstPage: 1, otherPages: 2));

document.SaveAsPdf("letter.pdf");
```

A PDF export draws the letterhead with its text and vectors. DOCX and ODT keep it as a PDF picture in the header, so it
is still vectors when the file is read back. A report takes one too, with `PageDescriptor.Letterhead`, and `egap convert`
with `--letterhead`.

### Append a fillable form

`DocumentBuilder.AppendPdf` adds the pages of a PDF file after the document. Each page gets a section of its own size and
orientation, with no margins. A PDF export keeps the form fields fillable and the links working. A link to a page that is
not appended is left out.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

Document document = new();
document.AddSection().Body.AddParagraph("Please fill in the form on the next page.");

DocumentBuilder builder = new(document);
builder.AppendPdf("application.pdf", new PdfAppendOptions
{
    Pages = PdfPageRange.Parse("1-2"),
    Description = "Application form, page {0}",
});

document.SaveAsPdf("pack.pdf");
```

A field whose name the document already uses gets a new name, such as `name_2`, with a
`LayoutWarningKind.PdfPictureFieldsRenamed` warning. When the same page is appended twice, only the first copy keeps its
fields; the others show them as drawn. `KeepFormFields = false` draws the fields as they look and keeps none of them, and
`KeepLinks = false` leaves the links out. `egap convert` does the same with `--append-pdf form.pdf#1-2`.
