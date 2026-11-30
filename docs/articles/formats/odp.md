# OpenDocument Presentation

Egap.Presentations reads OpenDocument presentations, the format LibreOffice Impress and OpenOffice write and PowerPoint
opens: ODP decks, OTP templates and flat FODP files, from ODF 1.2 to 1.4, encrypted ones too. A deck read from ODP is a
`Presentation` like one read from PPTX: it draws, exports to PDF and pictures, becomes a document, can be edited and is
saved as PPTX. Writing ODP is not supported yet.

## Reading

`Presentation.Load` knows an OpenDocument presentation by the `mimetype` entry its package starts with, by its parts when
that entry is missing, and a flat file by its root element, so a file is found whatever its extension.
`Presentation.Format` says which kind it was: `PresentationFormat.Odp`, `Otp` or `Fodp`. An encrypted package opens with
`PresentationLoadOptions.Password`, by ODF 1.2's AES-256-CBC or ODF 1.4's AES-256-GCM with Argon2id; a missing or wrong
password throws `DocumentPasswordException`.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("talk.odp");
Console.WriteLine($"{deck.Format}: {deck.Slides.Count} slides");
deck.Save("talk.pptx");                                            // saved as PPTX; Save to a stream needs a Format

Presentation locked = Presentation.Load("board.odp", new PresentationLoadOptions { Password = "open sesame" });
locked.Save("board.pptx", new PresentationSaveOptions { Format = PresentationFormat.Pptx });
```

The reader follows the OpenDocument 1.3 specification. It turns the deck into the PowerPoint model, as PowerPoint does
when it opens one:

- Master pages become slide masters. A master page named as PowerPoint names the layouts it writes
  (`Master1-Layout2-obj-Title-and-Content`) becomes a layout of its master, with its layout type; every other master page
  is a master with a layout of its own. The page size comes from the master's page layout.
- Pages become slides, with their names, hidden flag, background (colours, gradients, hatches and pictures) and
  transition (the SMIL type, subtype and direction, the speed or duration, and advancing after a time). Footer, date and
  page number frames come from the master page when the page shows them, with the page's footer and date declarations.
- Placeholders by their `presentation:class`: titles, subtitles, outlines, notes, dates, footers, page numbers, headers,
  pictures, charts, tables and objects.
- Shapes: frames with text, pictures (cropped, with their colour mode, brightness, contrast and transparency), custom
  shapes with their enhanced geometry, rectangles with rounded corners, ellipses, circles and their arcs, sections and
  segments, lines and connectors, polylines, polygons, paths, regular polygons, groups and linked shapes. Rotations,
  skews and flips come from `draw:transform`; names, titles, descriptions and hidden flags too.
- Fills, outlines and effects from graphic styles: solid colours, gradients, hatches and pictures, transparency, dashes,
  arrow heads, widths and shadows. Text box insets, anchoring, autofit, wrapping and vertical text.
- Text with the style inheritance resolved: paragraph alignment, indents, spacing, line height and tab stops; lists
  with their bullets, numbers and levels; run fonts, sizes, colours, bold, italics, underlines, strikes, capitals,
  raised and lowered text, spacing, highlighting and links; page number, date and footer fields.
- Tables with their columns, row heights, merged cells, cell fills, borders, padding, anchoring and the template's
  banding flags.
- Charts: an embedded chart object becomes a chart with its type (bar, column, line, area, pie, ring, scatter, bubble,
  radar, stock and their stacked and 3D kinds), series and categories from its own table, titles, legend, axes, data
  labels, markers and number formats. Any other embedded object shows the picture the file holds for it.
- Formulas: a MathML object becomes an equation.
- Notes pages: the notes text of each page.
- The meta part's title, author, subject, keywords, dates and custom properties, and the show settings.

`Document.Identify` tells an OpenDocument presentation by its mimetype or root element as `DocumentFormatKind.Odp`, and
`Document.Load` reads one once `PresentationDocument.Register()` has run.

## Limits

- Writing ODP, OTP and FODP is not supported: `Save` throws `NotSupportedException` for those kinds. Save as PPTX.
- Animations (`anim:` elements) are not read; transitions are.
- Gradients are drawn with PowerPoint's gradients, so a radial or square ODF gradient's falloff and a tiled fill picture
  can look a little different from LibreOffice's.
- 3D scenes (`dr3d:`), forms controls, sounds and media are left out.
