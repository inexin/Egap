# PowerPoint 97-2003 (PPT)

Egap.Presentations reads the binary decks PowerPoint 97 to 2003 write, and that later PowerPoint still saves as
"PowerPoint 97-2003 Presentation": PPT decks, PPS shows and POT templates. A deck read from PPT is a `Presentation` like
one read from PPTX: it draws, exports to PDF and pictures, becomes a document, can be edited and is saved as PPTX or ODP.
Egap does not write PPT: saving to a `.ppt`, `.pps` or `.pot` path throws an `ArgumentException` that says to save as
PPTX or ODP instead.

## Reading

`Presentation.Load` knows a PPT file by its content: a compound file with a `PowerPoint Document` stream, whatever its
extension. The deck is translated into PresentationML parts as it loads, so `Presentation.Format` is
`PresentationFormat.Pptx` and `Save` writes PPTX unless a path or `PresentationSaveOptions.Format` names ODP.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("budget.ppt");
Console.WriteLine($"{deck.Slides.Count} slides, {deck.SlideSize.WidthPoints} x {deck.SlideSize.HeightPoints} pt");
deck.Save("budget.pptx");                                          // PPTX: Egap does not write PPT
```

The reader follows the [MS-PPT] and [MS-ODRAW] specifications:

- The file: the Current User stream, the chain of user edits and their persist directories (a file saved with fast save
  reads with its newest edits), the document, slides, masters, title masters and notes.
- The slide size, the colour schemes of masters and slides, and the masters' text styles for each text type and level.
- Text: the characters, paragraph runs (alignment, indents, spacing, bullets with their character, font, colour and
  size, tab stops) and character runs (fonts, sizes, colours, bold, italics, underlines, shadows, raised and lowered
  text), the text rulers with their tab stops, automatic numbering from PowerPoint 2000's extension (in outline text
  too), slide number and date fields and links.
- The footer, date and slide number that the headers and footers settings show: each slide gets placeholders like the
  master's (a footer as text, DrawingML having no footer field).
- Shapes drawn with OfficeArt records: the preset shapes by their type, with the adjust values of callouts, arrows,
  stars and the shapes one length adjusts (others take their preset's defaults), freeforms from their vertices and
  segments, their arcs, ellipses and curves too,
  text boxes, pictures (from the Pictures stream, EMF and WMF too, with crops, colour modes, brightness, contrast and a
  transparent colour), lines and connectors with their dashes and arrow heads, groups, rotations and flips. Fills
  (solid, the preset patterns, gradients, textures and pictures), outlines and shadows, colours computed from the shape's
  own (darkened, lightened and the like) included. A pattern starts at its shape's
  corner and turns with the shape, as PowerPoint draws a deck of this format; the six line hatches stay on the slide's
  grid.
- Placeholders by their type, with the master's and layout's positions and styles they follow; title masters become a
  title layout of their master.
- Hyperlinks to web addresses and to slides, hidden slides, transitions, notes pages and the summary information
  (title, subject, author, keywords, comments, dates).
- Tables PowerPoint 97-2003 stores as a group of cells and border lines (the group's `fIsTable` flag): each becomes a
  DrawingML table, its grid from the cells' edges, with merged cells, each cell's text, fill, margins and anchor, and the
  lines along its sides as its borders.
- Movies and sounds: a shape that plays one gets its `a:videoFile` or `a:audioFile`, a link to the movie's or linked
  sound's file, or an embedded sound as a part of the deck. Charts and other OLE objects, movies and sounds draw as the
  picture PowerPoint keeps of them.
- Animations as PowerPoint 2002 and later store them (the time node tree and build list in each slide's `___PPT10`
  tag): the main and interactive sequences, the effects with their preset class, id and direction, triggers and delays,
  and the behaviours (set, effect, animate, motion path, rotation, scale, colour, command and media), become the slide's
  `p:timing`, so `Slide.Timing` lists them and a saved PPTX plays them.
- Decks encrypted with a password (RC4 CryptoAPI, [MS-PPT] 2.3.7 and [MS-OFFCRYPTO]): give it with
  `PresentationLoadOptions.Password`. Without a password, or with a wrong one, `Load` throws `DocumentPasswordException`;
  `Document.IsEncrypted` tells such a file without reading it.

PowerPoint 2007 and later keep part of a deck twice when they save PPT: the binary records an older PowerPoint reads, and
beside them the PresentationML of what those records cannot hold (themes, layouts, SmartArt, tables, WordArt and the newer
effects). Egap reads that copy where it is there, so such a deck keeps its theme fonts and effects, its layouts, its tables
and its diagrams as PowerPoint shows them, and falls back to the binary records where it is not.

`PresentationLoadOptions.Limits` caps what reading a deck may make. Slides, shapes, paragraphs, runs, line breaks,
table cells and each 256 characters of a shape's text count as elements, at most `MaxEntries` times 64; past that, `Load`
throws `DocumentLimitException`. The PresentationML copies of a deck together unpack to at most `MaxTotalSize` bytes; a
copy past that, or whose XML nests more than four times `MaxDepth` deep, is left out and the binary records are read
instead. A slide or master the file lists twice is read once. A table group whose grid has more than 16 places for each
cell, and 256 to spare, stays a group of shapes.

Not read yet: the data of embedded OLE objects and charts beyond the picture PowerPoint keeps of them, and the animations
of PowerPoint 97 and 2000 (the shapes' AnimationInfo records), which later versions also keep as time nodes.

`Document.Identify` tells a PPT file by its `PowerPoint Document` stream as `DocumentFormatKind.Ppt`, and `Document.Load`
reads one once `PresentationDocument.Register()` has run. The command line's `convert`, `render`, `info` and `text` read
PPT decks too.

## Checked against PowerPoint

The gate saved 32 decks (246 slides of text, shapes, fills, pictures, tables, charts, SmartArt, WordArt, notes and slide
sizes) as PPT from PowerPoint, and compared Egap's render of each PPT slide with PowerPoint's render of the same PPT:
241 slides (98.0 %) are within 5 % of pixels, mean 1.1 %. Reading only the binary records, without the PresentationML
copy, 97.2 % are. The words of each slide match PowerPoint's PDF of it on 232 of 246 slides; most of the rest is WordArt,
which Egap's PDF draws as outlines rather than text.
