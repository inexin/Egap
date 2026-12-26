# DOC

Egap.Documents reads Word's binary documents and templates, the DOC and DOT files of Word 97 to 2003, and those of Word 6
and Word 95. It needs no add-on package. Egap does not write DOC: save a document read from one as DOCX, or in any other
format Egap writes (RTF, which Word opens as readily, writes SVG pictures, charts and shapes as EMF vectors).

## Reading

`Document.Load` reads a DOC file, and `Document.Identify` reports it as `DocumentFormatKind.Doc`. Both go by the file's
bytes: a compound file ([MS-CFB]) with a `WordDocument` stream is a binary Word file, whatever its extension. A Word 6
or Word 98 file from a Macintosh, wrapped in MacBinary or AppleSingle, is read too. Word 4 and 5 for the Macintosh are a
format of their own: see [Word 4 and 5 for the Macintosh](word-mac.md).

```csharp
using Egap.Documents;

Document letter = Document.Load("letter.doc", out IReadOnlyList<ConversionWarning> warnings);
DocumentFormatKind kind = Document.Identify("letter.doc");        // Doc, or Encrypted for a password-protected one
letter.SaveAsDocx("letter.docx");
```

The reader follows [MS-DOC] and what Word writes. It reads:

- The text through the piece table, fast-saved files included, in Unicode or in the file's code page. Word 6 and Word 95
  text is in the code page of its font, else of the document's language.
- Character and paragraph formatting, the style sheet (with the conditional formats of table styles), fonts, tab stops,
  borders and shading.
- Lists from the list and list override tables, and the paragraph numbering of Word 6 and Word 95.
- Tables, nested tables and merged cells; a row that starts right of the table's leftmost edge, or ends left of its
  rightmost, skips the grid columns there (`RowFormat.GridBefore` and `GridAfter`).
- Sections with their page setup and columns, and their headers and footers.
- Footnotes and endnotes, comments with their ranges, authors and initials, fields, bookmarks, and tracked insertions and
  deletions with their authors and dates.
- The document settings Word keeps in the file (the DOP), such as the default tab stop, track changes, mirrored margins,
  note numbering and automatic hyphenation with its zone, line limit and capitals switch.
- The document's properties, such as title, author, subject, keywords and dates.
- Pictures in the line (PNG, JPEG, EMF, WMF, Macintosh PICT, device-independent bitmaps and TIFF) with their size, scale
  and cropping.
- Floating pictures, text boxes, rectangles, ellipses and other simple shapes from the file's drawings ([MS-ODRAW]),
  placed as Word places them, and the members of shape groups.

What the reader cannot place is left out with a `ConversionWarning`: drawing shapes Egap has no kind for (WordArt, for
one), pictures in a format it does not read, and the headers, footers and drawings of Word 6 and Word 95 files.

## Passwords

A DOC file protected with a password to open it is `Doc` to `Document.Identify` and encrypted to `Document.IsEncrypted`, and loads with its password.
`DocumentLoadOptions` takes the password, or a callback that asks for one; a missing or wrong password throws a
`DocumentPasswordException`. The reader opens the three kinds of protection Word 97 and later write: RC4 CryptoAPI
encryption (the default from Word 2002 on), RC4 encryption ("Office 97/2000 compatible") and XOR obfuscation ("weak
encryption").

```csharp
using Egap.Documents;

Document report = Document.Load("report.doc", new DocumentLoadOptions { Password = "secret" });
Document asked = Document.Load("report.doc", new DocumentLoadOptions
{
    PasswordCallback = attempt => attempt <= 3 ? Console.ReadLine() : null,    // null gives up
});
```

Password-protected Word 6 and Word 95 files are refused with a `DocumentException`.

## From the command line

`egap convert` reads DOC files like any other input: to PDF, DOCX, ODT, RTF, HTML, Markdown or text. `--password` opens a
password-protected one.

```sh
egap convert letter.doc -o letter.pdf
egap convert old/*.doc -o converted/ --to docx
egap convert report.doc -o report.docx --password-env REPORT_PASSWORD
```

## Known limits

- Word 2 and earlier are not read. Word 4 and 5 for the Macintosh have [their own reader](word-mac.md); Word 6 and Word 98
  for the Macintosh are read here, with their MacBinary or AppleSingle wrapper taken off.
- Formatting revisions (a tracked change of formatting) are not read; insertions and deletions are.
- OLE objects come in as the picture the file keeps for them; their data is not read.
- Theme colours and fonts are what Word saved for them: a binary file keeps the colour, not the theme slot.
- Headers, footers and drawings of Word 6 and Word 95 files are left out with a warning, and so are their comment ranges.
  A few of their formatting properties are not read either, with one warning for the document.

## Limits

`DocumentLoadOptions.Limits` keeps an untrusted file in bounds: `MaxPartSize` caps each stream of the compound file and
the text, `MaxEntries` caps tables such as sections, notes, comments, fonts and lists (the text's length bounds the
paragraphs), and `MaxDepth` caps how deep tables nest. A file also may not give far more than its own size holds: text
past four times its stream, properties applied again and again past a bound that grows with the file, or pictures that inflate past
`MaxCompressionRatio` times the file's size (at least 1 MiB, at most `MaxTotalSize`). A file past a limit throws a `DocumentLimitException`; a damaged file throws a
`DocumentException`.

```csharp
using Egap.Documents;

DocumentLoadOptions options = new() { Limits = new DocumentLimits { MaxPartSize = 16 * 1024 * 1024 } };
Document upload = Document.Load("upload.doc", options);
```
