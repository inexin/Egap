# Word 4 and 5 for the Macintosh

Egap.Documents reads documents that Word 4.0 and Word 5.x wrote on the Macintosh. It needs no add-on package. Egap does not
write this format: save a document read from one as DOCX or in any other format Egap writes.

These files have no extension Word forces on them. They are `.mcw`, `.doc` or have no extension at all, and they often
travel in a MacBinary, AppleSingle or AppleDouble wrapper. Egap finds them by their bytes.

## Reading

`Document.Load` reads the file and `Document.Identify` reports it as `DocumentFormatKind.MacWord`. A file is one when its data
fork starts with the signature `$FE37` and a version of `$1C` (Word 4) or `$23` (Word 5), bare or inside a wrapper, whatever
the file is called.

```csharp
using Egap.Documents;

Document letter = Document.Load("letter.mcw", out IReadOnlyList<ConversionWarning> warnings);
DocumentFormatKind kind = Document.Identify("letter.mcw");        // MacWord
letter.SaveAsDocx("letter.docx");
```

The reader takes these wrappers apart and reads the data fork, which is where Word keeps the whole document:

- A bare data fork.
- MacBinary I, II and III.
- AppleSingle.
- AppleDouble, which has no data fork of its own: the reader refuses its header file and says to open the file beside it.

It reads:

- The text in Mac OS Roman, with tabs, line breaks, hyphens and page breaks. Text saved with Fast Save is read through the
  piece table.
- The style sheet with its names, character and paragraph formats, and the based-on and next-style links.
- Character formats: bold, italic, underline in any kind, strike-through, outline, shadow, small capitals, capitals, hidden
  text, the font by name, the size, the eight colours, raised and lowered text and character spacing.
- Paragraph formats: alignment, indents, space before and after, line spacing, tab stops, borders, keep with next and page
  break before.
- Tables, with their cell widths, borders and shading.
- Footnotes, numbered by Word or marked by hand.
- The page: size, margins, gutter and orientation, with one section for each section break; each section's start (continuous,
  new column or new page), columns with their spacing, a different first page, and the distance of headers and footers
  from the page edge.
- Headers and footers: the odd, even and first page's, with the page number in them as a PAGE field, and automatic page
  numbers at the place a section gives for them.
- Pictures in the line: the Macintosh PICT is kept as it is, with its frame as the picture's size.
- The summary: title, subject, author and keywords.

Each file's text, formats, table and footnote read as the RTF they were made from reads. Egap's tests check that on 10 documents
that Word 4.0 and Word 5.1a wrote from RTF files.

## Page layout

Word 4 and 5 keep the page in three zones, which Egap reads as follows. All of it is fitted to real files and not checked
against Word (see the list of what each rule rests on below).

- **Page setup** (zone 15, the document properties): eight big-endian words, the page's height and width, its top, left,
  bottom and right margins, the gutter and the distance of the default tab stops, all in twips. Every section starts from
  them. A page wider than it is high is landscape. A top margin is signed, and a negative one fixes it as in Word 97.
  The byte at 16 with its top bit set means facing pages.
- **Sections** (zone 4): the section ends as character positions, then a six-byte entry for each section that places its
  properties. A section's properties are a size byte and a list of sprms, a code byte and a fixed-size operand each.

  | Code | Operand | Meaning |
  | ---- | ------- | ------- |
  | `$75` | 1 byte | The section's start: 0 continuous, 1 new column, 2 new page, 3 even page, 4 odd page |
  | `$76` | 1 byte | A different first page |
  | `$77` | word | The number of columns, less one |
  | `$78` | word | The space between columns, in twips |
  | `$79` | 1 byte | Automatic page numbers |
  | `$7B`, `$7C` | word each | The automatic page number's distance from the page's top and from its left edge |
  | `$80` | 1 byte | Which headers and footers the section has (below) |
  | `$83`, `$84` | word each | The distance of the header from the top and of the footer from the bottom of the page |

  The codes `$7A`, `$7D`, `$7E`, `$7F`, `$81` and `$82` come in files with the operand sizes in the table's order; their
  meaning is not known, and Egap skips them. A section ends with its section mark, the character `$0C`; a `$0C` that
  ends no section is a page break.
- **Headers and footers** (zone 8): the header text comes after the main text and the footnotes' text. The zone lists its
  stories as character positions relative to the start of that text. A section's flags (`$80`) name which stories it has:
  `$01` the even pages' header, `$02` the odd pages' header, `$04` the even pages' footer, `$08` the odd pages' footer, `$10`
  the first page's header and `$20` the first page's footer. The zone holds a story for each bit set, section after section,
  and one more at the end that no section uses. Each story ends with a paragraph mark that is not part of it. A story with
  nothing but paragraph marks is left out. A page number is the character `$02`.

Egap shows the document's even and odd headers apart when any section has a flag for an even header or footer, or the
facing-pages bit is set.

If the zone 8 count does not fit the sections' flags, the headers and footers are left out and a `FormattingDropped` warning
says so. A page size or margin that is zero or beyond 22 inches gives a warning and the default setup (Letter with 1.25 inch
side margins). A section property with an unknown code ends that section's list, and a warning says so.

What these rest on: 215 documents Word 4 and 5 wrote (Microsoft's own stationery and demonstration files and others), of which
77 have the default Letter setup and the others A4, envelopes, landscape pages, label sheets and a wide-carriage page. Every
section's property list reads to its end with the operand sizes above. The flags and the story count agree in 28 of the 29
files that have headers; the other has an extra story of four paragraph marks, and Egap leaves its headers out. The section
marks sit after a `$0C` in 1,344 of 1,344 cases. Label sheets with two or three columns have a section for each column, with
start 1 (new column) in all but the first; that supports the meaning of `$75`. The `$75` values seen are 0 (in 2,433 of the 2,465 sections that are not the last, usually beside a column count) and 1, and
a section without it starts a page; Egap takes the values as Word 6 numbers them, so a section with 0 is continuous. The
page number's character `$02` comes 18 times in the header text of the files, mostly at the end of a story, and on opposite sides in the one
document that has even and odd headers. The automatic page number's place (distance from the top 10.25 inches, from the left 4.44 inches) is within the Letter
page's bottom margin; Egap puts the number into the footer (or, above the page's middle, the header) with an indent for
the left distance. It does not place it to the point.

Not known, and not read: the date and time in a header (the files with headers have none), the footnotes' options and the
page number's format and restart, line numbers and the bits of the properties zone after the facing-pages bit. No test document made by Word has a header or a non-default page, so
Egap's own tests build those files in code.

## Pictures

A PICT picture is kept as the `image/x-pict` bytes with its size, and a `ConversionWarning` of kind `PictureDropped` says it is
not drawn: Egap does not draw PICT yet, so a laid-out or exported page shows the picture's frame empty.

## What is read from a Fast Save file

Word's Fast Save writes changes at the end of the file instead of rewriting it. The reader reads the text through the piece
table. A piece can carry a property word, and Egap applies the property changes it names, to the characters of the piece and
to the paragraph its last character ends. A change it cannot read leaves the text with the formatting it replaced and gives a
`FormattingDropped` warning.

How the changes are stored is fitted to real files, not specified, and not checked against Word:

- A property word with its top bit set (`$8000` and up) names the property block with that number, counting the blocks in the
  order they come in the piece table's zone (`$8000` is the first). A word without the top bit is one change: the sprm code in
  the high byte and its operand in the low byte (`$4501` is underline kind 1; `$4500` takes underline off).
- A block is a list of sprms, a code byte and its operand each, ending at the block's size. The codes the files show are
  `$3C` bold (one byte; `$81` toggles against the style as in Word 97), `$44` the font (a big-endian family ID), `$45`
  underline (one byte), `$4A` the size (one byte, in half points), `$4F` (three bytes: `02 00` and the size again; Egap skips
  it) and `$10`, the paragraph's right indent as in a paragraph block. Other paragraph codes are read as in a paragraph block
  (§1.6). An unknown code or a cut operand ends the list and gives the warning.
- A change replaces the property the file's own formatting gave the piece.

What these rest on: eight real Word 5.0 documents from a software collection, saved with Fast Save, hold 19 property blocks
and 7 one-change words. Every block reads as a sprm list that ends exactly at its end. Where the file's own formatting of the
same text is known, the changes agree with it: the underline words add underline to text that had none and take it off a
paragraph mark that had it, the sizes and fonts equal or replace the file's, and a right-indent change replaces the one in the
file's paragraph block. The numbers of the character codes follow Word 6's with a shift of 25. It is not known what `$4F` is
for, whether `$3C` has other operands than the `$81` seen once, or whether sprms other than these come in blocks. Eight more
Fast Save files hold no property words, so they say nothing.

The one other real Fast Save file Egap has been tried on (a Word 5 document from a CD-ROM, saved twice) has 46 pieces over its
25,562 characters and a single property block of two bytes (`80 00`), pointed at by the last piece only. A block of two bytes is
taken to change nothing and gives no warning. The test files Word wrote in an emulator were full saves.

The tests build small Fast Save files in code for each kind of change: a block, a one-change word, a paragraph sprm, a block
that is cut short or has an unknown code, a word that names a block the file does not have.

## What the format's rules rest on

Egap reads these rules from files Word wrote and from ClassicMac's own readers, not from a specification, because Microsoft
never published one. These are fitted to the test files and not yet checked on other Word versions or settings:

- A character format with a style: the bold, italic and other toggles are taken against the style's, as in Word 97.
- The unit of raised and lowered text (half points, as in Word 97; the values seen are 2 to 10) and of character spacing
  (sixteenths of a point: 16, 32, 48, 64, 80 and 96 are whole points of expansion, in 5/4 twips each).
- Strike-through is the flag bit that comes next to the other toggles; no file in the corpus has it set.
- Line spacing: a negative value means "exactly", a positive one a multiple of a line (240 is one line).
- Tab stops and paragraph borders are laid out as in Word 6.
- Heading 1 is the style number `$FF`; the other headings are taken as the numbers below it.

## Word 6 and Word 98

Word 6 and Word 98 for the Macintosh write the same compound file as Word on Windows, with a MacBinary or AppleSingle wrapper
around it. `Document.Load` takes the wrapper off and reads them as [DOC](doc.md), and `Document.Identify` reports them as
`Doc`. A Word 6 picture in the file's PICT form is not read, as in any Word 6 file.

## From the command line

`egap convert` reads these files like any other input; the file is named by `.mcw` in a folder or batch, and by its bytes
when it is named explicitly.

```sh
egap convert letter.mcw -o letter.pdf
egap convert letter -o letter.docx --to docx
```

## Known limits

- Word 1 and Word 3 for the Macintosh (signatures `$FE32` and `$FE34`) are recognised and refused with a
  `DocumentException` that says to save the file again from Word 5.
- The date and time in a header or footer, footnote options, page number formats and restarts and line numbers are not read
  (see Page layout).
- Pictures are kept but not drawn (see above).
- A Fast Save property change with a sprm outside the few that Word 5 files show is not applied (see above).
- `DocumentLoadOptions.Limits` applies as for [DOC](doc.md#limits). A damaged or cut file ends in a warning or a
  `DocumentException`.
