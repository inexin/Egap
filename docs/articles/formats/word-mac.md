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
- Pictures in the line: the Macintosh PICT is kept as it is, with its frame as the picture's size.
- The summary: title, subject, author and keywords.

Each file's text, formats, table and footnote read as the RTF they were made from reads. Egap's tests check that on 10 documents
that Word 4.0 and Word 5.1a wrote from RTF files.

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
- The units of raised text and character spacing (half points).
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
- Headers, footers, sections, page margins and columns are not read yet: the document is one section with the default page
  setup.
- Pictures are kept but not drawn (see above).
- A Fast Save property change with a sprm outside the few that Word 5 files show is not applied (see above).
- `DocumentLoadOptions.Limits` applies as for [DOC](doc.md#limits). A damaged or cut file ends in a warning or a
  `DocumentException`.
