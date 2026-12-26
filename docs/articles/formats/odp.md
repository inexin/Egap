# OpenDocument Presentation

Egap.Presentations reads and writes OpenDocument presentations, the format LibreOffice Impress and OpenOffice write and
PowerPoint opens: ODP decks, OTP templates and flat FODP files, from ODF 1.2 to 1.4, encrypted ones too. A deck read from
ODP is a `Presentation` like one read from PPTX: it draws, exports to PDF and pictures, becomes a document, can be edited
and is saved as PPTX or as ODP again; a deck read from PPTX or made in code saves as ODP.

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
  labels, markers and number formats. Series of different types (bar, line and area) combine in one chart, and series on
  a second value axis keep it; a stock chart's own three or four series share one. Any other embedded object shows the picture the file holds for it.
- Formulas: a MathML object becomes an equation.
- Notes pages: the notes text of each page.
- The meta part's title, author, subject, keywords, dates and custom properties, and the show settings.

`Document.Identify` tells an OpenDocument presentation by its mimetype or root element as `DocumentFormatKind.Odp`, and
`Document.Load` reads one once `PresentationDocument.Register()` has run.

## Writing

`Save` writes ODP, OTP or FODP when the path's extension or `PresentationSaveOptions.Format` names one. With
`PresentationSaveOptions.Password`, an ODP or OTP package is encrypted as ODF 1.2 encrypts one (AES-256-CBC, the key from
PBKDF2), which LibreOffice and Egap open; a flat FODP file cannot be encrypted, so a password with `Fodp` throws
`ArgumentException`.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("talk.pptx");
deck.Save("talk.odp");                                             // ODP, by the extension
deck.Save("talk.fodp");                                            // one XML file, pictures inline

using FileStream stream = File.Create("board.odp");
deck.Save(stream, new PresentationSaveOptions { Format = PresentationFormat.Odp, Password = "open sesame" });
```

The writer follows the OpenDocument 1.3 specification and writes the deck as PowerPoint does when it saves one as ODP, so
that PowerPoint, LibreOffice and Egap read it back alike:

- Each slide master becomes a master page, and each layout a master page of its own named as PowerPoint names them
  (`Master1-Layout2-obj-Title-and-Content`), with the master's decoration and the layout's shapes; Egap's reader turns
  them back into masters and layouts. The slide and notes sizes become page layouts.
- Slides become pages with their names, hidden flag, background (colours, gradients and pictures), transition and their
  layout's master page; notes pages become `presentation:notes` with the slide image and the notes text.
- Every style is written out in full, as PowerPoint writes them: each shape, paragraph and run carries its own fill,
  outline, font, size, colour and spacing, worked out from the placeholder, layout, master and theme it inherits from.
- Shapes become custom shapes with their geometry as an enhanced path at their size, flips and rotation; placeholders
  and text boxes become frames with `presentation:class`; pictures keep their crop, flips, transparency, grey scale,
  brightness and contrast; groups keep their shapes, placed on the page.
- Fills: solid colours with transparency, two-colour linear and radial gradients as ODF gradients, other gradients and
  every pattern as a picture the fill stretches or tiles, and picture fills stretched or tiled. Outlines with their
  width, colour, dashes, joins, caps and arrow heads; outer shadows.
- Text: paragraph alignment, indents, spacing, line height and tab stops; bullets, numbers and picture bullets as a list
  of their own a paragraph (numbers carry their place in the list); run fonts, sizes, colours, bold, italics,
  underlines, strikes, capitals, raised and lowered text, spacing, highlighting, links, and slide number and date fields.
  Text box insets, anchoring, wrapping, autofit and vertical text.
- Tables with their columns, row heights, merged cells, each cell's fill, borders, padding and text as its table style
  and own settings give them, and the style's id as the template name.
- Charts as ODF chart objects (in an ODP or OTP an `Object N` part with its data table, and a picture of the chart in
  `ObjectReplacements`; in an FODP inline): their type and grouping, data, titles, legend, axes, data labels, series and
  plot area looks.
- The meta part's title, author, subject, keywords, dates and custom properties, and the show settings.

## Limits

- Charts become ODF chart objects that PowerPoint and LibreOffice can edit, written as PowerPoint writes them, each with
  a picture of itself. ODF has no form for some of a chart's settings, so they take the closest one: a gradient fill
  keeps its first and last stops, a pattern fill its foreground colour, a title over the plot area becomes a title and
  plot area placed where PowerPoint places them, a 3-D chart's camera is PowerPoint's for its rotation, and category
  labels in levels are joined into one label a point ("2023 Q1"). PowerPoint draws a 3-D area chart's depth differently
  from the source.
- A picture cut to a shape other than a rectangle that is also cropped, transparent, grey or brightened is written as a
  picture of itself, so that it looks the same.
- A file with more master pages than `DocumentLimits.MaxEntries` (10,000), or whose charts hold more points and cells
  than 400 times that (4,000,000), throws `DocumentLimitException`. So does saving a deck whose charts need more data
  cells than 200 times that (2,000,000). Table column widths and row heights read from a file are at most 56 inches.
- What ODF has no form for is written as a picture of itself drawn by Egap's renderer, with its alternative text:
  the newer chart types (waterfall, funnel, histogram, treemap, sunburst, box and whisker, map), SmartArt, WordArt bent along a path, ink, embedded objects, pictures with colour changes other than
  transparency, grey scale, brightness and contrast (duotone, recolouring, artistic effects), and tiled pictures. Such a
  shape reads back as a picture.
- Animations are not written; transitions are.
- PowerPoint reads no cell fills from an ODP table: it draws the table style the template name gives in its own default
  theme instead, so a table with a style of a theme other than PowerPoint's own, or with fills of its own, shows other
  colours there. LibreOffice and Egap read each cell's fill as written.
- PowerPoint does not apply a picture's crop (`fo:clip`) or a shape's text columns from an ODP; LibreOffice and Egap do.
- Equations are written as their text.
- Animations (`anim:` elements) are not read; transitions are.
- Gradients are drawn with PowerPoint's gradients, so a radial or square ODF gradient's falloff and a tiled fill picture
  can look a little different from LibreOffice's.
- 3D scenes (`dr3d:`), forms controls, sounds and media are left out.
