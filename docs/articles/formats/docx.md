# DOCX

Egap.Documents reads and writes Word's files: documents (`.docx`), templates (`.dotx`) and their macro-enabled forms
(`.docm`, `.dotm`), strict and transitional. It needs no add-on package.

## Reading

A Word file reads into the model with Word's style model, lists numbered as Word numbers them, tables, fields, comments
and tracked changes; the [flow documents guide](../guides/flow-documents.md) shows what you can do with them. What the model
does not name travels along in each node's extension data. Macros are kept and never run. `DocxFormat.Load` refuses an
old binary Word file (`.doc`) with an error that says so, and `Document.Load` reads it (see [DOC](doc.md)). A file
encrypted with a password opens with its password (see [Passwords](#passwords)). `DocxLoadOptions.Limits` keeps untrusted files in bounds (see
[Limits](index.md#limits)). `DocxFormat.Load` takes a `CancellationToken`, checked before each block, and
`DocxFormat.LoadAsync` reads the file asynchronously (see
[Cancel a slow load or layout](../guides/flow-documents.md#cancel-a-slow-load-or-layout)).

```csharp
using Egap.Documents;

Document report = Document.LoadDocx("report.docx", out IReadOnlyList<ConversionWarning> warnings);
DocxKind? kind = DocxFormat.KindOf(report);                       // Document, Template or a macro-enabled kind
report.SaveAsDocx("report-copy.docx");                            // what the model does not name is kept
DocxFormat.Save(report, "report.dotx", new DocxSaveOptions { Kind = DocxKind.Template });
```

Phonetic guides (`w:ruby`) read as `Ruby` inlines with their `w:rubyPr` settings and the guide text's format, and are
written back; Word's emphasis marks (`w:em`) are `RunFormat.Emphasis`, and horizontal in vertical
(`w:eastAsianLayout w:vert`) is `RunFormat.CombineUpright` (see
[Ruby and emphasis marks](../guides/flow-documents.md#ruby-and-emphasis-marks)). The rest of `w:eastAsianLayout`, such as
two lines in one, is kept as it is.

The settings part's automatic hyphenation (`w:autoHyphenation`, `w:consecutiveHyphenLimit`, `w:hyphenationZone` and
`w:doNotHyphenateCaps`) reads into `DocumentSettings` and is saved from there. A missing zone is Word's 0.25 inch. A
paragraph's `w:wordWrap` off, which lets Latin words break anywhere in East Asian text, is `ParagraphFormat.WordBreak`
`BreakAll`, and lines with Chinese, Japanese or Korean text break by the rules of the run's East Asian language.

Word's East Asian typography reads and writes too, and lays out in paragraphs with Chinese, Japanese or Korean text. A
paragraph's `w:kinsoku` is `ParagraphFormat.Kinsoku`: on, closing punctuation and small kana keep off a line's start and
opening punctuation off its end, by the settings' custom lists (`w:noLineBreaksBefore` and `w:noLineBreaksAfter`, as
`DocumentSettings.NoLineBreaksBefore`, `NoLineBreaksAfter` and `NoLineBreaksLanguage`) or the strict rules
(`w:strictFirstAndLastChars`, `StrictFirstAndLastCharacters`); off, any character may start or end a line.
`OverflowPunctuation` (`w:overflowPunct`) lets ideographic commas, full stops and closing corner brackets hang past the end
of justified lines, `TopLinePunctuation` (`w:topLinePunct`) trims opening punctuation at a line's start, and
`AutoSpaceEastAsianText` and `AutoSpaceEastAsianDigits` (`w:autoSpaceDE`, `w:autoSpaceDN`) put a quarter em between East
Asian characters and Latin letters or digits. All but `TopLinePunctuation` are on unless a paragraph turns them off, as in
Word. `DocumentSettings.PunctuationCompression` (`w:characterSpacingControl`) lets the ideographic and fullwidth commas and
full stops of a justified line give up to half their width so one more character fits, as Word 2013 and later compress them;
files in older compatibility modes lay out uncompressed, and the kana part of `PunctuationAndJapaneseKana` is not laid out.

Equations (Office Math, `m:oMath` and `m:oMathPara`) are islands that keep their markup, and they lay out and draw as
Word sets them, with the OpenType MATH table of Cambria Math or, where it is missing, the bundled STIX Two Math:
fractions, scripts, radicals, n-ary operators, delimiters, accents, matrices, equation arrays and the other Office Math
objects. Display equations sit on lines of their own, justified as the document's math settings (`m:mathPr`) say. A
display equation wider than its line breaks at its operators as those settings say, and a manual break (`m:brk`) starts
a new line. Math inside a tracked insertion or move, a hyperlink, a smart tag or a content control is part of its
equation; deleted math is not shown. An equation's `Island.Text` is its linear form (UnicodeMath, such as `(a+b)/2`),
which text output and search use. It keeps what is nested in what with parentheses, as in `x^(1/2)` or `(x^2)^3`.

The page colour (`w:background`) reads into `Document.PageColor`, with its theme colour, tint and shade. Its fill effects
(VML gradients, textures, patterns and pictures) draw over the page, repeated as Word's PDFs repeat them, and are written
back as they were read until the page colour is set; a page colour set in the model is written as a plain `w:background`
with `w:displayBackgroundShape` in the settings. See [Page colour](../guides/flow-documents.md#page-colour).

A table row's `w:gridBefore` and `w:gridAfter`, the grid columns it leaves empty before its first cell and after its
last, read and write as `RowFormat.GridBefore` and `GridAfter`. Layout starts such a row after the skipped columns, by
their widths in the table's grid, and grid columns that every row skips fall away, as in Word; `w:wBefore` and `w:wAfter`
are kept as they are and do not move the row, which Word also ignores.

A document's comments and tracked changes print to PDF as Word prints markup: changes marked in the text or in balloons
beside the page, comments in the same pane or as PDF annotations. See
[Print markup as Word does](../guides/pdf-export-and-conversion.md#print-markup-as-word-does).

`Document.Revisions` lists inserted, deleted and moved content, rows and paragraph marks, and changes of run and paragraph
formatting. Changes of a table's, row's, cell's or section's properties, of column widths, of a paragraph mark's formatting,
and cells inserted, deleted or merged are not listed: they are kept in the file, and loading warns with
`ConversionWarningKind.TrackedChangesKept`. `Revisions.AcceptAll()` accepts them too: cells tracked as deleted go, and the
rest of their markup is left out when the document is saved as DOCX. `RejectAll()` leaves them as they are.

## Passwords

A Word file saved with a password to open it is encrypted: its package sits, encrypted, in a compound file.
`Document.Identify` calls it `Docx` and `Document.IsEncrypted` says it is encrypted, so a program can ask for the password before it loads the file. Give the password
in `DocxLoadOptions.Password`, or in `DocumentLoadOptions.Password` for `Document.Load`; `PasswordCallback` is asked when
the password is missing or wrong, with the attempt's number, until it gives the right one or null. Without the right
password, loading throws `DocumentPasswordException`, whose `WrongPassword` says whether a password was given.

Egap reads the encryption Word 2010 and later write (agile encryption, AES with SHA-1 to SHA-512, its integrity check
included) and Word 2007's (standard encryption, AES with SHA-1), which LibreOffice also writes. `DocxSaveOptions.Password`
encrypts the file as Word 2013 and later do: AES-256 with SHA-512 and 100,000 key spins. Files protected with rights
management (IRM), which needs a rights server, or encrypted for a certificate are refused with an error that says so.

An agile-encrypted file may hold no integrity record. It opens, and the load warnings hold
`ConversionWarningKind.IntegrityNotChecked`: refuse the file when its content has to be checked. A record that is there is
always checked, and loading fails when the content does not match it. Standard encryption (Word 2007) has no such record.

```csharp
using Egap.Documents;

if (Document.IsEncrypted("contract.docx"))
{
    Document contract = Document.Load("contract.docx", new DocumentLoadOptions
    {
        PasswordCallback = attempt => attempt <= 3 ? AskUser($"Password for contract.docx (try {attempt} of 3)") : null,
    });
    contract.SaveAsDocx("contract-copy.docx", new DocxSaveOptions { Password = "new password" });
}

static string? AskUser(string prompt) => null;                    // your program's own password prompt
```

A password protects the file, not the document: a document loaded with a password saves without one unless
`DocxSaveOptions.Password` is set again.

## Editing restrictions

Word's *Restrict Editing* keeps a document read only, or lets readers only add comments, only make tracked changes or
only fill in forms. `Document.Protection` holds the restriction: its `Kind`, whether it `IsEnforced`, and the hash of the
password that lifts it. `Protect(kind, password)` sets one, hashed as Word hashes it (SHA-512 with a random salt and
100,000 spins), `Unprotect()` removes it, and `Verify(password)` says whether a password lifts it. Without a password,
anyone may switch the restriction off.

Editable ranges are the exceptions: an `EditableRangeStart` and an `EditableRangeEnd` with the same `Id` mark text that
stays editable, for everyone or a group (`EditorGroup`), or for one person (`Editor`, such as `DOMAIN\user` or an e-mail
address). `DocumentBuilder.StartEditableRange` and `EndEditableRange` write them.

```csharp
using Egap.Documents;

Document form = new();
DocumentBuilder builder = new(form);
builder.Writeln("Terms and conditions, not to be changed.");
builder.Write("Your name: ");
EditableRangeStart answer = builder.StartEditableRange(EditorGroup.Everyone);
builder.Write("(type here)");
builder.EndEditableRange(answer);
form.Protection.Protect(ProtectionKind.ReadOnly, "owner password");
form.SaveAsDocx("form.docx");

Document loaded = Document.Load("form.docx");
bool canLift = loaded.Protection.Verify("owner password");      // true
```

Egap does not enforce the restriction: code can change any part of a protected document. It reads it, writes it back
and keeps it through conversion between DOCX and RTF, so that Word enforces it when the file is opened. The hash is read
from Word's attributes and from ECMA-376's newer ones (`algorithmName`, `hashValue`), and written back as it came.

## Document grid

East Asian templates often set a document grid on their sections (Word's `w:docGrid`): `PageSetup.DocumentGrid` says
which kind (`None`, `Lines`, `LinesAndCharacters` or `SnapToCharacters`), `GridLinePitch` the distance between its lines
in points and `GridCharacterSpace` the character pitch as Word stores it. DOCX reads and writes all three, DOC reads
them, and RTF reads and writes the kind and the pitch (`\sectlinegrid`).

On a grid with lines, each line of a paragraph that snaps to the grid (`ParagraphFormat.SnapToGrid`, on unless the
paragraph turns it off) takes a whole number of steps, with the extra space half above and half below the text, as Word
centres text in its rows. The step is the pitch times the line spacing for multiple spacing, so single spacing takes one
pitch and 1.5 lines one and a half, and the pitch for at-least spacing; exact spacing does not snap. Lines in table cells
snap only under `WordCompatibility.AdjustLineHeightInTable` (Word's `adjustLineHeightInTable`). Lines in footnotes, endnotes
and text boxes snap to the grid of the section they are anchored in, as Word snaps them; lines in headers and footers keep
their own height.

Characters follow the grid in the same paragraphs. A grid of lines and characters (`LinesAndCharacters`) adds
`GridCharacterSpace` (in 4096ths of a point) after every character, Latin text included. A grid that snaps characters
(`SnapToCharacters`) divides the text width into whole cells of the default font size plus that space, as Word does, and
gives each East Asian character, and each run of other text, whole cells with the text centred in them.

```csharp
using Egap.Documents;

Document document = new();
Section section = document.AddSection();
section.PageSetup.DocumentGrid = DocumentGridType.Lines;
section.PageSetup.GridLinePitch = 18;          // every single-spaced line is 18 points high
section.Body.AddParagraph("On the grid");
```

## Word compatibility

Word lays a file out by the rules of the Word version that made it: `DocumentSettings.CompatibilityMode` says which (15
for Word 2013 and later, 14 for 2010, 12 for 2007, 11 and below for older files), and the settings part's compatibility
options switch single layout rules on or off. Egap reads both and lays the document out by the same rules.

`DocumentSettings.WordCompatibility` names each option Egap acts on. A flag is what the file or your code set, else the
default for the compatibility mode, so changing the mode changes every flag nobody set:

| Flag | When on |
| --- | --- |
| `AllowSpaceOfSameStyleInTable` | Contextual spacing is ignored in table cells. |
| `DoNotUseIndentAsNumberingTabStop` | The tab after a list label skips the hanging indent and goes to the next tab stop. |
| `SplitPageBreakAndParagraphMark` | After a page break that ends a paragraph, the paragraph mark takes a line on the next page. |
| `OverrideTableStyleFontSizeAndJustification` | A table style's font size and alignment win over an 11 or 12 point, left-aligned default paragraph style. |
| `EnableOpenTypeFeatures` | Runs' ligatures, contextual alternates, stylistic sets and number forms are used. |
| `DoNotBreakWrappedTables` | A floating table stays on one page. |
| `AllowTextAfterFloatingTableBreak` | Text may follow a floating table on the page where it breaks. |
| `TableIndentFromCellText` | A table's indent is measured to its first cell's text, and a right-aligned table moves right by its first cell's left margin; a floating table's position places it by its cells' text, its indent inside, and a percentage width counts the cell margins; tables in cells do not move. Off (Word 2013), a left-aligned table moves right by half its left border (Word before 2013; not saved to DOCX). |
| `DoNotExpandShiftReturn` | In a justified paragraph, the line before a manual line break (Shift+Enter) or a display equation stays at the start, like a last line, instead of stretching to the margins. |
| `ShrinkJustifiedSpaces` | A justified line takes one more word when its spaces can shrink by up to a quarter to fit it (Word 2013 and later; not saved to DOCX). |
| `DoNotUseHtmlParagraphAutoSpacing` | Space after and space before add up, and automatic spacing is a fixed 5 points before and 10 after. |
| `DoNotVerticallyAlignInTextBox` | Text boxes lay their text out from the top, whatever their `Shape.TextVerticalAlignment` says. |
| `UnderlineTabInNumberedList` | The tab after an underlined list label is underlined too; without it only the label's text is. |
| `AdjustLineHeightInTable` | Lines in table cells snap to the section's document grid as the body's lines do. |
| `UnderlineTrailingSpaces` | An underline runs on over the spaces at the end of a line; without it the underline ends at the line's last character. |
| `DoNotFlipMirrorIndents` | Mirrored indents (`ParagraphFormat.MirrorIndents`) swap on even pages, as in Word 2013 and later; without it, in modes 14 and below, they swap on odd pages. New documents have it on. |
| `AllowHyphenationAtTrackBottom` | The last line on a page or column may end in an automatic hyphen. |
| `UseWord2013TrackBottomHyphenation` | Without `AllowHyphenationAtTrackBottom`, a last line that ends in an automatic hyphen moves to the next page; off, the line breaks again before the hyphenated word. Mode 15 only; in older modes any last line may end in a hyphen. |

Justified lines before breaks follow Word: without `DoNotExpandShiftReturn`, which new documents lack, the line before a
manual line break or a display equation stretches like any wrapped line. Page and column breaks do not follow the flag:
in compatibility mode 15 the line before them stays at the start, in modes 14 and below it stretches. A manual line break
that ends a paragraph leaves an empty line after it, as in Word. Distributed paragraphs stretch every line, and no-break
spaces keep their width on justified lines. DOC and RTF files store the flag the other way round (`fExpShRtn`,
`\expshrtn`); Egap reads and writes it as Word does, so an RTF file without `\expshrtn` has `DoNotExpandShiftReturn` on.
Documents read from ODT, HTML, EPUB and Markdown keep their applications' rule: lines before a break stay at the start.

Space between paragraphs follows Word too. Without `DoNotUseHtmlParagraphAutoSpacing`, which new documents lack, the space
between two paragraphs is the larger of the first one's space after and the second one's space before, not the two added
up. Automatic spacing (`ParagraphFormat.SpaceBeforeAuto` and `SpaceAfterAuto`, Word's "Auto" in the paragraph dialog)
follows HTML: 14 points, none between items of lists that share one definition, none before the first paragraph of the
document, a header, a note or a text box, and none at the top and bottom of a table cell; the stated value beside it is
ignored. With the flag, spacing adds up and automatic spacing is 5 points before and 10 after. DOC files keep Word's
default; RTF stores the flag the other way round (`\htmautsp`), so an RTF file without `\htmautsp` adds spacing up.
Documents read from ODT, HTML, EPUB and Markdown add spacing up, as their applications do.

Underlines leave out the spaces at the end of a line, as Word does without `UnderlineTrailingSpaces` (its `ulTrailSpace`):
the underline stops at the line's last character. A no-break space at the end stays underlined, and
strikethrough-only runs keep their trailing spaces struck. Documents read from ODT, HTML, EPUB and Markdown underline trailing spaces, as their applications
do.

A new document has Word 2013's options, and saving it writes them. A file's options go back as they were read; a flag
you set is written, and the options Egap does not act on stay in the file and are listed in `OtherSettings`.

```csharp
using Egap.Documents;

Document old = Document.LoadDocx("word-2007.docx");
WordCompatibility compat = old.Settings.WordCompatibility;
bool legacyTables = !compat.OverrideTableStyleFontSizeAndJustification;
string? useFELayout = compat.OtherSettings.GetValueOrDefault("useFELayout");   // "1" when the file has it

compat.EnableOpenTypeFeatures = true;          // shape with the runs' ligatures and number forms
old.Settings.CompatibilityMode = 15;           // the flags nobody set follow Word 2013's rules
compat.ResetToModeDefaults();                  // forget the file's values too
```

## Writing

DOCX to DOCX is lossless: parts and paragraphs you did not edit are written as they were read. Saving to a path takes the
kind from the extension, so `report.dotx` is a template; saving to a stream keeps the kind the document was read as (a new
document is a `.docx`). `DocxSaveOptions.Kind` overrides both. A kind that holds no macros drops the macros a `.docm` or
`.dotm` had. Saving to a path (DOCX, ODT and RTF) writes a new file beside the old one and replaces it once it is whole,
so a save that fails leaves the old file as it was.

What you remove from a loaded document leaves the saved file: a picture, chart, embedded object, link or header that
nothing shows any more goes with its part.

A number format the model does not have (a custom one, or an East Asian count) reads as 1, 2, 3 with a warning, and stays
as it was in the saved file. Footnotes and endnotes that start again in each section, or have a format or first number per
section, are numbered that way; numbering that starts again on each page runs on through the document, with a warning.

A document read from another format saves as DOCX with what Word can hold. Some things the model has Word does not:

- Word has no floating drawings, shapes or text boxes in footnotes, endnotes and comments. A floating picture there is
  saved in the line, a text box as its text, and another shape as a simple rectangle, rounded rectangle or oval.
- Word has no word spacing or overline; it keeps the OpenType features it knows (ligatures, number forms and spacing,
  stylistic sets, contextual alternates). See [Text options](../guides/flow-documents.md#text-options).
- Paging settings on groups of blocks, clamped lines and balanced columns are not saved; the content is. See
  [Page layout](../guides/flow-documents.md#page-layout).
- Margin boxes at the top and bottom of the page are saved as a three-part table in the header or footer; those in the
  corners and at the sides are left out with a warning.
- Flex and grid containers are saved as borderless tables with their items in the cells, and a group with a box as a
  one-cell table; the cells keep the items' backgrounds, borders and padding, not rounded corners or shadows. See
  [Flex and grid layout](../guides/flow-documents.md#flex-and-grid-layout).
- An SVG picture is saved with the PNG stand-in in `Picture.Fallback`, as Word stores SVG pictures, so older readers show
  it too. [Barcodes](../guides/flow-documents.md#barcodes) get one at 300 pixels per inch.
- A PDF picture is saved as a PNG of the page (`Picture.Fallback` when set), which Word shows. The PDF file is kept beside
  it, in an extension of the picture that Word keeps when it saves the file again, and Egap reads it back as the PDF
  picture. A picture whose part is a PDF file, as other producers may write, reads as a PDF picture of its first page.
