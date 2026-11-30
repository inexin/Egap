# PowerPoint 97-2003 (PPT)

Egap.Presentations reads the binary decks PowerPoint 97 to 2003 write, and that later PowerPoint still saves as
"PowerPoint 97-2003 Presentation": PPT decks, PPS shows and POT templates. A deck read from PPT is a `Presentation` like
one read from PPTX: it draws, exports to PDF and pictures, becomes a document, can be edited and is saved as PPTX or ODP.
Egap does not write PPT.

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
  text), the text rulers, automatic numbering from PowerPoint 2000's extension, slide number and date fields and links.
- Shapes drawn with OfficeArt records: the preset shapes by their type, freeforms from their vertices and segments,
  text boxes, pictures (from the Pictures stream, EMF and WMF too, with crops, colour modes, brightness, contrast and a
  transparent colour), lines and connectors with their dashes and arrow heads, groups, rotations and flips. Fills
  (solid, the preset patterns, gradients, textures and pictures), outlines and shadows.
- Placeholders by their type, with the master's and layout's positions and styles they follow; title masters become a
  title layout of their master.
- Hyperlinks to web addresses and to slides, hidden slides, transitions, notes pages and the summary information
  (title, subject, author, keywords, comments, dates).

PowerPoint 2007 and later keep part of a deck twice when they save PPT: the binary records an older PowerPoint reads, and
beside them the PresentationML of what those records cannot hold (themes, layouts, SmartArt, tables, WordArt and the newer
effects). Egap reads that copy where it is there, so such a deck keeps its theme fonts and effects, its layouts, its tables
and its diagrams as PowerPoint shows them, and falls back to the binary records where it is not.

Not read yet: decks encrypted with a password (`DocumentException`), embedded OLE objects and charts beyond the picture
PowerPoint keeps of them, sounds, movies and animations.

`Document.Identify` tells a PPT file by its `PowerPoint Document` stream as `DocumentFormatKind.Ppt`, and `Document.Load`
reads one once `PresentationDocument.Register()` has run. The command line's `convert`, `render`, `info` and `text` read
PPT decks too.

## Checked against PowerPoint

The gate saved 32 decks (246 slides of text, shapes, fills, pictures, tables, charts, SmartArt, WordArt, notes and slide
sizes) as PPT from PowerPoint, and compared Egap's render of each PPT slide with PowerPoint's render of the same PPT:
241 slides (98.0 %) are within 5 % of pixels, mean 1.1 %. Reading only the binary records, without the PresentationML
copy, 97.2 % are. The words of each slide match PowerPoint's PDF of it on 232 of 246 slides; most of the rest is WordArt,
which Egap's PDF draws as outlines rather than text.
