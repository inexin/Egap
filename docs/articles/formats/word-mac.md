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
- Paragraph formats: alignment, indents, space before and after, line spacing, tab stops, borders and shading, keep with next
  and page break before.
- Tables, with their cell widths, borders and shading.
- Footnotes, numbered by Word or marked by hand.
- The page: size, margins, gutter and orientation, with one section for each section break; each section's start (continuous,
  new column, new page, even or odd page), columns with their spacing, a different first page, the page numbers' format and
  restart, and the distance of headers and footers from the page edge. The first footnote's number.
- Headers and footers: the odd, even and first page's, with the page number, the date and the time in them as fields, and
  automatic page numbers at the place a section gives for them.
- Pictures in the line: the Macintosh PICT is kept as it is, with its frame as the picture's size.
- The summary: title, subject, author and keywords.

Each file's text, formats, table and footnote read as the RTF they were made from reads. Egap's tests check that on 10 documents
that Word 4.0 and Word 5.1a wrote from RTF files, and the page layout, headers and footers, tabs, borders and character
formats on 17 more that each wrote (see below).

## Page layout

Word 4 and 5 keep the page in three zones, which Egap reads as follows. A rule marked **verified** was checked against the
documents Word 4.0 and Word 5.1a wrote from RTF files (`tests/files/macword/layout`, named in brackets, with the numbers Word's
own dialogs and Print Preview gave for each). A rule marked **fitted** comes from 215 older files only.

- **Page setup** (zone 15, the document properties): eight big-endian words, the page's height and width, its top, left,
  bottom and right margins, the gutter and the distance of the default tab stops, all in twips. Every section starts from
  them. A page wider than it is high is landscape. **Verified** (`m-margins`, `m-a4`, `m-landscape`): the order of the words,
  the units and the gutter. The bytes after them: in the byte at 16, `$80` is Even/Odd Headers (`h-facing`), `$01` a landscape page
  (`m-landscape`) and `$02` footnotes at the bottom of the page (`n-footnotes`); the byte at 19 is the first footnote's number
  (`n-footnotes`). The other bits are not read. A negative top margin fixes it, as in Word 97 (**fitted**; Word 4.0 and 5.1a
  write the margins the RTF gave as positive, which their dialogs call At Least).
  Word keeps the page size, orientation and margins for the whole document: a section cannot have its own, and Word 4.0
  and 5.1a drop what an RTF asks for a section (**verified**, `s-margins`).
- **Sections** (zone 4): the section ends as character positions, then a six-byte entry for each section that places its
  properties. A section's properties are a size byte and a list of sprms, a code byte and a fixed-size operand each.

  | Code | Operand | Meaning | Checked |
  | ---- | ------- | ------- | ------- |
  | `$75` | 1 byte | The section's start: 0 continuous (No Break), 1 new column, 3 even page, 4 odd page; none is a new page | Verified: `s-breaks`, `s-breaks-oddeven` |
  | `$76` | 1 byte | A different first page | Verified: `h-first-page` |
  | `$77` | word | The number of columns, less one | Verified: `s-columns` |
  | `$78` | word | The space between columns in twips; 0.5 inch when it is not there | Verified: `s-columns` |
  | `$79` | 1 byte | Automatic page numbers (Margin Page Numbers) | Verified: `p-autonum`, `p-numfmt` |
  | `$7A` | 1 byte | The page numbers' format: 0 is 1 2 3 and 2 is i ii iii; other values as Word 97 numbers its formats | Verified for 0 and 2: `p-numfmt` |
  | `$7B`, `$7C` | word each | The automatic page number's distance from the page's top and from its **right** edge | Verified: `p-autonum` |
  | `$7D` | 1 byte | Restart the page numbers at 1 (there is no start-at number in Word 4 and 5) | Verified: `p-numfmt` |
  | `$80` | 1 byte | Which headers and footers the section has (below) | Verified: `h-header-footer`, `h-first-page`, `h-facing` |
  | `$83`, `$84` | word each | The distance of the header from the top and of the footer from the bottom of the page; 0.5 inch when they are not there | Verified: `s-margins` (both 360 there, so which is which is fitted) |

  The codes `$7E`, `$7F`, `$81` and `$82` come in files with the operand sizes in the table's order; their meaning is not
  known, and Egap skips them (Word wrote `$7E` 0 and `$82` 360 in every section). A section ends with its section mark, the
  character `$0C`; a `$0C` that ends no section is a page break.
- **Headers and footers** (zone 8): the header text comes after the main text and the footnotes' text. The zone lists its
  stories as character positions relative to the start of that text. A section's flags (`$80`) name which stories it has:
  `$01` the even pages' header, `$02` the odd pages' header, `$04` the even pages' footer, `$08` the odd pages' footer, `$10`
  the first page's header and `$20` the first page's footer. The zone holds a story for each bit set, section after section,
  and one more at the end that no section uses. Each story ends with a paragraph mark that is not part of it. A story with
  nothing but paragraph marks is left out. All of it is **verified** (`h-header-footer`, `h-first-page`, `h-facing`, `h-date`).
  In a story `$02` is the page number, `$03` the date as 12/22/26 (Word 4.0), `$1D` the date as December 22, 2026 (Word 5.1a)
  and `$04` the time as 9:31 AM (`h-date`); Egap makes them PAGE, DATE and TIME fields. A section without headers of its own
  has those of the section before it (`p-numfmt`).

Egap shows the document's even and odd headers apart when the facing-pages bit is set or any section has a flag for an even
header or footer.

An automatic page number is a paragraph in the footer when the distance from the top is more than half the page's height,
else in the header, put before the story's own text. It is right-aligned with its right edge the given distance from the page's
right edge, and when the story holds nothing else it has the space before or after that puts its top at the given distance
from the page's top (for a line of 14 points). Word's Print Preview drew the number's right edge 290.2 points from the page's left edge and
Egap puts it at 292.5 (`p-autonum`; the dialog said 4.44 inches from the right: 292.5). **Verified** to the 1.2 points a
preview pixel is.

If the zone 8 count does not fit the sections' flags, the headers and footers are left out and a `FormattingDropped` warning
says so. A page size or margin that is zero or beyond 22 inches gives a warning and the default setup (Letter with 1.25 inch
side margins). A section property with an unknown code ends that section's list, and a warning says so.

What the **fitted** rules rest on: 215 documents Word 4 and 5 wrote (Microsoft's own stationery and demonstration files and
others), of which 77 have the default Letter setup and the others A4, envelopes, landscape pages, label sheets and a wide-carriage
page. Every section's property list reads to its end with the operand sizes above. The flags and the story count agree in 28 of
the 29 files that have headers; the other has an extra story of four paragraph marks, and Egap leaves its headers out. The
section marks sit after a `$0C` in 1,344 of 1,344 cases. Label sheets with two or three columns have a section for each
column, with `$75` 1 in all but the first. Of the 2,465 sections that are not the last, 2,433 have `$75` 0 (what Word writes for
No Break) and a section without it starts a page. In 2,236 of 2,245 sections with automatic page numbers the distances are 14,760 and 6,390
twips (10.25 and 4.44 inches), Word's own default.

How Word 4.0 and 5.1a differ from the RTF they were given (all in `tests/files/macword/layout/notes`): neither keeps the line
between columns (the last section's columns are not balanced either), a footnote number to start from together with
restarting on each page, double strike-through, plain superscript and subscript (only the raised and lowered kind), a start-at
page number, or per-section page sizes; Word 4.0 has no paragraph shading; neither's printer driver offers A4.

Not read: line numbers (`$7E`, `$7F`, `$81` and `$82` may hold their settings), the footnotes' position other than the bottom of the
page (Egap lays them out there) and Word's other page number formats (`$7A` with other values follows Word 97's numbers
and is not seen in a file), and the bits of the properties zone after those named above.

## Pictures

A PICT picture is kept as the `image/x-pict` bytes with its size, and a `ConversionWarning` of kind `PictureDropped` says it is
not drawn: Egap does not draw PICT yet, so a laid-out or exported page shows the picture's frame empty.

## What is read from a Fast Save file

Word's Fast Save writes changes at the end of the file instead of rewriting it. The reader reads the text through the piece
table. A piece can carry a property word, and Egap applies the property changes it names, to the characters of the piece and
to the paragraph its last character ends. A change it cannot read leaves the text with the formatting it replaced and gives a
`FormattingDropped` warning.

Fast Save files Word 4.0 and Word 5.1a wrote (`m-margins-fast`, an edit and two or three saves under the document's own name;
Word 4.0 does it by default and Word 5.1a with Allow Fast Saves on, its default) show what is **verified**:

- The header's byte at `$0A` counts the Fast Saves in its bits 4 to 7 (`$20` after two in Word 4.0, `$24` in Word 5.1a, whose
  full saves have `$04`), and zone 18 holds the piece table. A full save has an empty zone 18.
- A property word with its top bit clear is one change: the sprm code in the high byte and its operand in the low byte.
  `$3C81` is bold (sprm `$3C` with the toggle operand `$81`), and it is on exactly the pieces that are bold (the first line in
  Word 4.0, where the bold piece goes two characters past it, and the word Body in Word 5.1a).
- A piece's flags word is not "text added by a Fast Save": Word 5.1a flags `$8002` the pieces from before the first edit,
  Word 4.0 flags them `$0002`. Egap does not read the flags.

How the rest is stored is **fitted** to real Word 5.0 files, not specified, and not checked against Word:

- A property word with its top bit set (`$8000` and up) names the property block with that number, counting the blocks in the
  order they come in the piece table's zone (`$8000` is the first). No Word 4.0 or 5.1a file has a block.
- A block is a list of sprms, a code byte and its operand each, ending at the block's size. The codes the files show are
  `$3C` bold, `$44` the font (a big-endian family ID), `$45` underline (one byte), `$4A` the size (one byte, in half points),
  `$4F` (three bytes: `02 00` and the size again; Egap skips it) and `$10`, the paragraph's right indent as in a paragraph
  block. Other paragraph codes are read as in a paragraph block (§1.6). An unknown code or a cut operand ends the list and
  gives the warning.
- A change replaces the property the file's own formatting gave the piece.

What the fitted rules rest on: eight real Word 5.0 documents from a software collection, saved with Fast Save, hold 19 property
blocks and 7 one-change words. Every block reads as a sprm list that ends exactly at its end. Where the file's own formatting of
the same text is known, the changes agree with it: the underline words add underline to text that had none and take it off a
paragraph mark that had it, the sizes and fonts equal or replace the file's, and a right-indent change replaces the one in the
file's paragraph block. The numbers of the character codes follow Word 6's with a shift of 25. It is not known what `$4F` is
for, whether `$3C` has other operands than the `$81` seen, what makes Word write a block rather than a one-change word (the
blocks are 3 to 9 bytes, probably paragraph or several properties), or whether sprms other than these come in blocks. Eight
more Fast Save files hold no property words, so they say nothing.

The one other real Fast Save file Egap has been tried on (a Word 5 document from a CD-ROM, saved twice) has 46 pieces over its
25,562 characters and a single property block of two bytes (`80 00`), pointed at by the last piece only. A block of two bytes is
taken to change nothing and gives no warning. The first test files Word wrote (the `-fast` files beside the others) were full
saves; the `m-margins-fast` files are real Fast Saves.

The tests build small Fast Save files in code for each kind of change: a block, a one-change word, a paragraph sprm, a block
that is cut short or has an unknown code, a word that names a block the file does not have.

## What the format's rules rest on

Egap reads these rules from files Word wrote and from ClassicMac's own readers, not from a specification, because Microsoft
never published one. **Verified** against the Word 4.0 and 5.1a files in `tests/files/macword/layout` (named in brackets):

- Raised and lowered text is in half points (12 and -8 for 6 and 4 points; `c-strike-raised`), character spacing in sixteenths of
  a point, which is 5/4 twips (48 and -24 for 3 and 1.5 points).
- Strike-through is bit `$20` of the character flags (`c-strike-raised`).
- Line spacing is a signed word of twips: 0 is Auto, positive is At Least, negative is Exactly. Word 4 and 5 have no multiples
  of a line: an RTF's single, double and one and a half lines are At Least 12, 24 and 18 points (`b-spacing-borders`). A
  paragraph of a Word 5.0 file with -240 reads as exactly 12 points.
- A tab stop's descriptor holds its alignment in bits 5 to 7 (left, centre, right, decimal, bar) and its leader in bits 2 to 4
  (none, dot, hyphen, underscore), the other way round from Word 6 (`t-tabs`; the 1,862 tab stops of the older files show the
  same values: 0, 32, 64, 96, 128 and, for a right tab with an underscore leader, 76).
- A paragraph border is a word: the line in bits 0 to 8 (`$40` single, `$80` thick, `$49` double) and the space to the text in
  points in bits 9 to 13 (`b-spacing-borders`). The older files also have `$1C0` and other lines, which are read as a thin
  single line. A paragraph's shading is sprm `$38` with the pattern in hundredths of a percent (`$07D0` is 20%; Word 5.1a
  only).

These are fitted to the older files and not yet checked on other Word versions or settings:

- A character format with a style: the bold, italic and other toggles are taken against the style's, as in Word 97.
- Heading 1 is the style number `$FF`; the other headings are taken as the numbers below it.
- A style sheet slot with no name and no formats is not a style.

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
- Line numbers, the footnotes' position (they are laid out at the bottom of the page) and page number formats other than
  1 2 3 and i ii iii are not read (see Page layout).
- Pictures are kept but not drawn (see above).
- A Fast Save property change with a sprm outside the few that Word 5 files show is not applied (see above).
- `DocumentLoadOptions.Limits` applies as for [DOC](doc.md#limits). A damaged or cut file ends in a warning or a
  `DocumentException`.
