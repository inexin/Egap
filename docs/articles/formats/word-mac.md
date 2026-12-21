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
table. A piece can carry a property word that points at a block of property changes. Egap does not apply those changes: when
a piece has one and the file holds a property block longer than two bytes, a `FormattingDropped` warning says some text has
the formatting of the text it replaced.

The one real Fast Save file Egap has been tried on (a Word 5 document from a CD-ROM, saved twice) has 46 pieces over its
25,562 characters and a single property block of two bytes, pointed at by the last piece only. That block is too small to
hold a property, so the file reads without the warning. It does not show what a property block that does hold changes looks
like: the format of those blocks is still not fitted, and it needs a file whose blocks hold properties. The test files Word
wrote in an emulator were full saves.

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
- Property changes that Fast Save recorded in blocks longer than two bytes are not applied.
- `DocumentLoadOptions.Limits` applies as for [DOC](doc.md#limits). A damaged or cut file ends in a warning or a
  `DocumentException`.
