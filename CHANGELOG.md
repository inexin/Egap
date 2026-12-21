# Changelog

What each Egap package adds, newest first. From 2.1.0 all Egap packages share one version and release together; a preview
may go out ahead of the others on its own tag, as Egap.Documents, Egap.Spreadsheets and Egap.Cli 2.3.0-preview.1 did. Nothing before the first release below was published; those versions were
internal milestones whose public API was frozen and reviewed, and they are listed so the version numbers make sense.

> From the first pull request after 21 December 2026 this file is no longer edited. The notes of a release are the GitHub
> release notes, generated from the titles of the merged pull requests. What is listed here stays as history.

## Egap.Presentations 2.4.0 (unreleased)

- A new package for PowerPoint files. `Presentation.Load` reads PPTX, PPTM, POTX, POTM, PPSX and PPSM files, transitional
  or Strict, and `Save` writes them back with every part, element and attribute the model does not hold kept as it was: a
  part the model did not change keeps its bytes, and a Strict file stays Strict.
- The model has the slide masters with their themes (`PresentationTheme`), colour maps and layouts, and the slides with
  their layout, id, hidden flag and notes part. Each has its shapes as a tree: `AutoShape` (preset geometry and text in
  paragraphs, runs and fields), `PictureShape` (its image part), `GroupShape`, `ConnectorShape` and `GraphicFrame` (tables,
  charts, SmartArt and embedded objects, kept as they are), with id, name, alternative text, placeholder type and index,
  and position, size, rotation and flips in EMUs and points.
- Shape names, alternative text, positions, run text and the slide size can be changed.
- `Presentation.Create()` makes a new 16:9 presentation with one master, Egap's own theme and the eleven standard layouts.
  `Slides.Add`, `Insert`, `Remove`, `RemoveAt` and `Move` add, remove and reorder slides, a new slide taking its layout's
  placeholders; a removed slide's notes, comments and pictures only it used go with it. `SlideMaster.GetLayout` finds a
  layout by type.
- Shapes are added from code: `AddShape` (preset geometry and text), `AddTextBox`, `AddPicture` (PNG, JPEG, GIF, BMP or
  TIFF, its kind found with Egami's `Raster.Probe`), `AddGroup`, `AddConnector` (with settable `Start` and `End`) and
  `AddTable`, each with an id unique on its slide; `Shapes.Remove` takes one away. `TextBody.Text` can be set.
- Placeholder inheritance: `SlideShape.InheritedPlaceholder` finds the layout's or master's placeholder a placeholder
  follows, by index and type, and `EffectiveTransform` the position it is drawn at.
- Tables: `GraphicFrame.Table` with columns, rows and cells, merges (`ColumnSpan`, `RowSpan`, `Merge`, `Split`), cell text,
  rows and columns added and removed, and the table style id.
- Notes: `Slide.NotesText` and `Slide.Notes`, with a notes master made when there is none.
- Comments, modern threaded ones and the older kind: `Presentation.CommentAuthors`, `Slide.Comments`, `SlideComment.Reply`
  and removal.
- Sections: `Presentation.Sections`, added, renamed, removed and with slides moved between them, kept in step when slides
  are added, moved or removed.
- Encrypted presentations: `PresentationLoadOptions.Password` opens agile and standard encryption, a missing or wrong
  password throwing `DocumentPasswordException`; `PresentationSaveOptions.Password` saves with agile encryption. The
  password to modify (`p:modifyVerifier`) is kept, and `SetModifyPassword`, `HasModifyPassword` and
  `VerifyModifyPassword` set, clear and check it.
- File kinds: `Save(path, options)` writes the kind its extension names and `Save(stream, options)` the settable
  `Presentation.Format`, or `PresentationSaveOptions.Format`; the main part's content type changes with the kind, and a deck
  with macros saved as a kind without them leaves its VBA project out of the file.
- Transitions: `Slide.Transition` reads and sets the effect (those of PowerPoint 2007, 2010 and 2013, and Morph), speed or
  duration, direction, advance on click and after a time, and keeps its sound; null removes it.
- Animations: `Slide.Timing` lists the effects (shape, preset class, id and subtype, trigger, delay, duration) from the
  timing tree, which is kept whole; `RemoveAnimations()` and `RemoveAnimations(shape)` remove them, and removing a shape
  removes its animations.
- `Presentation.Properties`: core, application (company, manager) and custom properties, written in place;
  `Presentation.SlideShow`: show type (speaker, window, kiosk), loop, timings, narration and animations.
- A fuzz target (`tests/Egap.Presentations.Fuzz`: `pptx`, `pptxedit`, `pptxcrypt`) and benchmarks
  (`benchmarks/Egap.Presentations.Benchmarks`).
- Drawing slides: `Render` draws a slide, layout, master or notes page as a `Raster<Rgba8>` and `Draw` onto any Egami
  canvas, with `SlideRenderOptions` for the resolution or width, the fonts and the date fields show. It draws the
  background, the master's and layout's shapes, shapes with their geometry, fills, outlines and effects, groups and
  pictures (cropped, stretched or tiled), and text with its full inheritance from layout, master and text styles: body
  insets, anchoring, columns, vertical text and the stored autofit scale; paragraph alignment, indents, spacing, tab stops
  and right-to-left text; character, numbered and picture bullets; run fonts, sizes, styles, underlines, capitals,
  spacing, fills, outlines, highlights and hyperlink colours; and slide number and date fields. Lines are spaced and placed
  as PowerPoint places them. Embedded objects (OLE) are left out for now.
- Drawing slides, fills and effects: the 54 preset patterns as PowerPoint's own bitmaps, laid on the page; gradient paths
  (circle, rectangle and shape) from their focus, scaled linear gradients and tile rectangles; group fills spanning the
  group; picture fills tiled with scale, offset, alignment and mirroring; outer shadows with their alignment, scale and
  skew, the 20 preset shadows, inner shadows, glow, reflection, soft edges, blur and the theme's effect styles; top bevels
  lit by the light rig, with their material; compound lines, dashes with round and square caps as PowerPoint shortens them,
  and gradient and pattern outlines. Pictures (`p:pic`) take their outline, effects and bevel as shapes do, and their
  colour changes: grayscale, black and white, duotone, colour change and replace, brightness and contrast, HSL, tint and
  the alpha changes. A picture with an artistic effect is drawn as PowerPoint stored it, with the effect applied.
- Pattern fills in PowerPoint 97-2003 decks (PPT) start at the shape's corner and turn with the shape, as PowerPoint draws
  them, except the six line hatches (horizontal, vertical, cross and the diagonals), which stay on the slide's grid. The
  diagonal hatches have PowerPoint's soft edge in every format, and in PDF a pattern's bits stay sharp.
- Drawing slides, frames and text: tables with their cell fills, borders, margins and text, merged cells, and table styles,
  the deck's own and 70 of PowerPoint's 74 built-in ones (whole table, header and total rows, first and last columns, banded
  rows and columns); charts with Egap.Documents' chart renderer; SmartArt from the drawing PowerPoint stores with it;
  equations (`a14:m`, Office Math) in text; ink (`p:contentPart`, InkML traces with their brushes' colour, width, tip,
  transparency and highlighter); video and audio as their poster pictures; fonts embedded in the deck
  (`p:embeddedFontLst`); and WordArt, text fitted to the 40 preset text warps of ECMA-376 (`a:prstTxWarp`). A new
  `InkShape` holds an ink part in the shape tree.
- Drawing slides, closer to PowerPoint: dashes on closed outlines start where PowerPoint starts them, an HSL picture change
  with no saturation draws black, linear gradients mirror past their tile rectangle, and circle and rectangle gradient
  paths with a tile rectangle are tiled.
- Output: `SaveAsImage` writes a slide, layout or master as PNG, JPEG or any raster format Egami writes, by extension, or
  as SVG (`.svg`), and `SaveAsSvg` writes SVG to a stream. `Slide.DrawNotesPage` and `RenderNotesPage` draw the slide's
  notes page as PowerPoint prints it, from its own notes page or the notes master; `Presentation.DrawHandoutPage`,
  `RenderHandoutPage` and `GetHandoutPageCount` draw handouts with 1, 2, 3, 4, 6 or 9 slides to a page (`HandoutOptions`),
  laid out by the handout master (`Presentation.HandoutMaster`, or PowerPoint's standard one when the file has none).
- `Presentation.SaveAsPdf` writes the slides, notes pages or handouts to PDF through Egap.Pdf (`PresentationPdfOptions`):
  text stays text with embedded font subsets, links on runs and shapes become link annotations (web addresses, slide jumps
  and first, last, next and previous slide), the slide titles become bookmarks named as PowerPoint names them, and the
  document's title, author, subject and keywords come from the presentation's properties. A tagged PDF, PDF/UA-1 and
  PDF/A are options: a section per slide, its title a heading, text shapes paragraphs, pictures, tables, charts and slide
  pictures figures with their alternative text, and backgrounds, master shapes, headers and footers artifacts.
- Hidden slides are left out of PDFs and handouts unless `IncludeHiddenSlides` asks for them; `Slide.Hidden` can be set.
- `PresentationSaveOptions.Thumbnail` writes `docProps/thumbnail.jpeg`, the first slide 256 pixels wide, replacing the
  file's thumbnail.
- WordArt on a poured button (`textButtonPour`) fills its middle band with the middle line and sets the first and last
  lines on its arcs at their own size, as PowerPoint does.
- Slide editing: `Slides.Duplicate` copies a slide just after itself (or at an index), with its own notes page,
  comments, charts, diagrams and embedded objects and its pictures and media shared. `Slides.Import` and `ImportRange`
  copy slides from another presentation with everything they use; `SlideImportOptions.Formatting` either gives them this
  deck's layout matched by type and name (`UseDestination`, as PowerPoint's Reuse Slides) or brings their layout and
  master with its theme (`KeepSource`), reusing one already here when it is the same, and `IncludeNotes` and
  `IncludeComments` leave those behind. Pictures and media already in the deck are reused, comment authors are added, and
  links between imported slides follow them while links to slides left behind are taken out.
- `Presentation.SetSlideSize(size, SlideScaling)` changes the slide size and scales the content as PowerPoint does:
  `Fit` (Ensure Fit, measured against PowerPoint 16), `Fill` (Maximize) or `Stretch`; positions, sizes, text sizes,
  indents, spacing and table grids follow, and layouts and masters are stretched to the new size.
- Setting a duration on a transition whose effect element is in no namespace (a damaged file) no longer throws.
- Content editing: `Slide.FindPlaceholder` finds a placeholder by type and index (a title also finding a centred title, a
  body a content placeholder), restoring an empty one from the layout when the slide has none; `SetPlaceholderText` sets
  its text, and `FillPlaceholder` puts a picture (cropped to fill a picture placeholder, fitted inside any other), a table
  or a chart in its place, keeping its id, name and inherited position.
- Find and replace: `Presentation.Find` and `Replace`, and the same on each slide, search slides and notes pages, their
  groups, table cells and SmartArt text, by text with `FindOptions` (match case, whole words) or by a `Regex`, with a
  replacement or a function of the match. A match across runs takes the first run's formatting; fields are left whole.
- Pictures: `PictureShape.ReplaceImage` changes the image and keeps position, size, crop and effects, as Change Picture
  does, dropping the old part when nothing else shows it; `SlideShape.Decorative` marks a shape as decorative.
- Tables: changing a column's width or a row's height, and adding or removing rows, keeps the frame's size in step.
- Charts: `GraphicFrame.Chart` gives a chart frame's chart in Egap.Documents' chart model, changed in place, and
  `Shapes.AddChart` adds one. On save the chart's values go into its embedded workbook, so PowerPoint's Edit Data shows
  them: series without cells get them in PowerPoint's layout, references are cut or grown to their values, and a table
  over the data grows with it.
- Autofit: `TextBody.Autofit` reads (through the placeholders) and sets shrink on overflow or resize shape, and `Fit`,
  `SlideBase.FitText` and `Presentation.FitText` fit the text as PowerPoint does when it changes: the font scale
  (`FontScale`, in PowerPoint's 7.5 % steps down to 25 %) and line spacing cut (`LineSpacingReduction`) that make it fit,
  measured as it is drawn, or the shape's height. Text changed through the model is fitted on save.
- Drawing slides: shrunk text (a stored autofit font scale) is drawn at whole points, as PowerPoint draws it.
- Decks as documents: `presentation.ToDocument(PresentationDocumentOptions)` makes an Egap.Documents `Document` with a
  section per slide: the title as a Heading 1, then the text in reading order (placeholders by type, other shapes top
  to bottom, groups taken apart) with its lists, bold, italic, underline and links, equations as text, tables with their
  merged cells and header row, pictures with their alternative text, charts as their title (the automatic one too) and a data table, SmartArt as
  a list of its text, and the notes under a Notes heading (`IncludeNotes`, on by default; `IncludeHiddenSlides`). OLE
  objects and media are reported as conversion warnings. `PresentationDocument.Register()` lets `Document.Load` read
  decks, encrypted ones too. Checked against PowerPoint's own PDF text: 244 of 246 slides match (99.2 %).
- `Fonts.GetFontNames()` and `EmbeddedFontNames` list the typefaces a deck uses and embeds.
- OpenDocument presentations: `Presentation.Load` reads ODP, OTP and flat FODP files (ODF 1.2 to 1.4), found by their
  content, encrypted ones too (AES-256-CBC, and AES-256-GCM with Argon2id) with `PresentationLoadOptions.Password`, as
  `PresentationFormat.Odp`, `Otp` and `Fodp`. Master pages become masters and layouts (PowerPoint's
  `Master1-Layout2-obj-…` pages as layouts of their master), pages become slides with their backgrounds, transitions,
  footer, date and page number fields and notes, and shapes come with their placeholders, geometry, transforms, fills,
  outlines, shadows, text formatting, lists, tables, pictures (cropped and with their colour effects), charts (converted
  from the chart object and its own table), equations and links. Such a deck draws, exports, converts to a document,
  edits and saves as PPTX or ODP. Animations are not read. Checked
  against PowerPoint's render of the same files: 242 of 247 slides within 5 % of pixels; PowerPoint's PDF text matches
  on 237 of 246 slides (96.3 %), the rest being rotated and vertical text PowerPoint's PDF leaves out, equations and
  text order. Egap's text of each ODP matches its text of the PPTX PowerPoint saved it from on 233 of 246
  slides; the rest are SmartArt, which an ODP holds only as drawn shapes (the same words in another order), and the newer
  chart types, which PowerPoint saves to ODP as pictures. `PresentationDocument.Register()` lets `Document.Load` read
  them too. A fuzz target `odp`.
- OpenDocument presentations are written too: `Save` writes ODP, OTP and flat FODP (by the path's extension or
  `PresentationSaveOptions.Format`), from a deck read from PPTX or ODP or made in code, and `Password` encrypts an ODP or
  OTP with ODF's AES-256-CBC (a password for FODP throws `ArgumentException`). The writer follows ODF 1.3 and writes as
  PowerPoint does: masters and layouts as master pages named as PowerPoint names them, slides as pages with their
  backgrounds, transitions and notes, and every style written out in full (fills with transparency, two-colour gradients
  as ODF gradients and others and patterns as pictures, outlines with dashes and arrow heads, shadows, custom shapes with
  their geometry, flips and rotation, pictures with crop and colour adjustments, groups, tables with each cell's look,
  paragraphs, bullets and numbers, runs, links and fields). Charts are written as editable ODF chart objects (FODP holds
  them inline), in the form PowerPoint writes and reads: bar, column, line, area, pie, doughnut, scatter, bubble, radar
  and stock, stacked and percent-stacked, 3-D with their camera, with titles, legend, axes (titles, number formats,
  scaling, gridlines), data labels, series fills, lines and markers, and the plot area's look, each with a picture of
  itself for readers that do not draw charts; Egap reads them back as charts. What ODF has no form for (the newer chart
  types, SmartArt, WordArt warps, ink, embedded objects, recoloured pictures) is written as a picture drawn by Egap's
  renderer. Checked in PowerPoint: the 22 slides of the chart gate deck written as ODP are all within 5 % of pixels of
  PowerPoint's render of the source (mean 0.65 %), and 16 generated chart slides average 4.4 %, as PowerPoint's own ODP
  export of them does (on the 15 it exports), against 10.0 % as pictures. Checked in PowerPoint:
  each of the 32 gate decks written as ODP opens without a repair prompt, and 238 of 247 slides (96.4 %) are within 5 %
  of pixels of PowerPoint's render of the source PPTX, where PowerPoint's own ODP export of the same decks reaches 222
  (89.9 %); a PPTX or ODP deck written as ODP and read back draws within 2 % of pixels of the original. A fuzz target
  `odpwrite`.
- PowerPoint 97-2003 decks: `Presentation.Load` reads PPT, PPS and POT files ([MS-PPT], [MS-ODRAW]), found by their
  `PowerPoint Document` stream, into PresentationML parts, so the deck draws, exports, converts and edits as a PPTX deck
  does and saves as PPTX or ODP (Egap does not write PPT). The reader follows the user edits and persist directories of a
  fast-saved file, and reads the document, masters and title masters (as title layouts), slides, notes, slide size,
  colour schemes and master text styles; text with its paragraph and character runs, rulers, bullets, PowerPoint 2000's
  automatic numbering, fields and links; OfficeArt shapes (preset and freeform geometry, text boxes, lines and connectors,
  groups, rotation and flips) with their fills (solid, preset patterns, gradients, textures, pictures), outlines and
  shadows; pictures from the Pictures stream, EMF and WMF too, with crops and colour effects; placeholders, hyperlinks,
  hidden slides, transitions and the summary information. Where PowerPoint 2007 and later kept a PresentationML copy
  beside the records (themes, layouts, newer effects, tables, SmartArt and WordArt), that copy is used. Tables stored as
  groups of cells and lines become DrawingML tables; movies and sounds become the shapes' media links (an embedded sound
  a part of the deck); animations (the time node tree and build list of PowerPoint 2002 and later) become the slides'
  `p:timing`, so `Slide.Timing` lists them. Decks encrypted with RC4 CryptoAPI open with
  `PresentationLoadOptions.Password` (`DocumentPasswordException` without it or with a wrong one). Saving to a `.ppt`,
  `.pps` or `.pot` path throws an `ArgumentException` that says to save as PPTX or ODP. Checked in PowerPoint: of 246
  slides in 32 decks PowerPoint saved as PPT, 241 (98.0 %) of Egap's renders are within 5 % of pixels of PowerPoint's
  render of the same PPT, mean 1.1 % (97.2 % from the binary records alone), and the words of 232 match PowerPoint's PDF
  text. Loading a PPT takes 1.5 times as long as loading the same deck as PPTX (2.4 to 2.7 ms for six and seven slides,
  `PptBenchmarks`). Fuzz targets `ppt` and `pptcrypt`.
- `Presentation.FromPdf` makes a deck of a PDF's pages (`PdfToPresentationOptions`: pages, layout analysis, figure
  resolution and warnings): a slide per page at the first page's size, its rotation applied, other sizes scaled to fit.
  Text is in text boxes, one per block, table cell and stray line, with its lines broken and spaced as in the PDF, its runs'
  fonts (names mapped as PDF to Word maps them), sizes, bold, italic, colours, underline, strikethrough, raised and lowered
  text, character spacing to the PDF's widths and tabs for wide gaps; list markers become bullets and numbering, turned
  text keeps its angle, and links become hyperlinks or jumps to slides. Stored images are pictures with their bytes kept
  (JPEG stays JPEG) and their soft masks, turned and cropped as drawn; paths are preset or freeform shapes; the page's
  colour and a full-page image are the background; figures are pictures of the page without their text. Charts are not
  rebuilt as PowerPoint's own.
- Drawings in a deck from a PDF are editable shapes: a figure is a group of its paths, shadings and images when it has no
  more than `PdfToPresentationOptions.MaxFigureShapes` parts (1000 by default), and above that one picture in SVG with a
  PNG beside it. Outlines keep their dashes, caps and joins, fills and outlines their alpha and colours through the PDF's
  colour spaces; axial shadings and centred radial ones are gradient fills, tiling patterns that are PowerPoint's own
  preset patterns are those presets, and shapes cut by a rectangular clip are cut. A drawing shapes cannot hold (blend
  modes, soft masks, other clips and patterns, nonzero fills PowerPoint would fill otherwise) is a PNG picture of its
  box, and a slide holds no more than 2,000 shapes: past that, its largest figures and then its drawings are pictures.
- Tables in a deck from a PDF are PowerPoint tables (`PdfToPresentationOptions.Tables`, on by default) when the page draws
  them with rules or cell shading: the grid set on the page's rules and fills, merged cells, each cell's lines as
  paragraphs where they stood, the rules as borders and the shading as fills. Text that only lines up in a grid stays in
  text boxes. Checked against PowerPoint's render of the P1 set: no slide looks worse than with text boxes.
- `Presentation.FromPdfAsync` reads a PDF's scanned pages with OCR first (`PdfToPresentationOptions.OcrEngine` and `Ocr`):
  their text is in text boxes over the scan, invisible, so it can be found and edited.
- `PdfToPresentationOptions.EmbedFonts` embeds the TrueType and OpenType fonts of a PDF's text in the deck, as
  PowerPoint's Embed fonts does (Embedded OpenType parts listed in `p:embeddedFontLst`); off by default.
- Each paragraph is laid out once, with the first line's start and the later lines' start as Egami's text indent (the
  paragraph's `indent` and `marL`), instead of a first line laid out alone and the rest as a second paragraph. Lines break and
  draw as before (the 156 slides of the generated decks render pixel for pixel as they did); carets and selections now run
  across the whole paragraph.

## Egap.Cli 2.4.0 (unreleased)

- `convert map.tif -o map.pdf` keeps a GeoTIFF's map coordinates, so map viewers show latitude and longitude; `--no-geo`
  leaves them out. The MCP `convert` tool takes `no_geo`.
- `convert` reads XSL-FO (`.fo`, `.xslfo`, `.fob`) and lays it out as it does any other document; the MCP server's
  `egap://formats` lists it.
- `convert data.xml -o data.pdf --xsl style.xsl --param name=value` turns XML into PDF through an XSLT 1.0 style sheet,
  its includes read from its own folder; XML that names its style sheet in an `xml-stylesheet` instruction converts
  without `--xsl`. The MCP `convert` tool takes `xsl` and `param`.
- `info` lists a PDF's maps (geospatial viewports): page, name, EPSG code, box and the latitude and longitude of its
  corners, also as `maps` in `--json` and in the MCP `info` tool. `render map.pdf -o map-{page}.tif` writes a GeoTIFF for
  a page with one map.
- `convert` turns PostScript and EPS (`.ps`, `.eps`, `.epsf`, `.epsi`, globs too) into PDF, with `--pages`, the stamp
  options, `--optimize` and `--pdfa`. `--limit` and `EGAP_LIMITS` take `steps` and `memory` for the program's work and
  memory. The MCP `convert` tool and `egap://formats` do the same.
- `convert` takes DjVu books (`.djvu`, `.djv`) and writes them as layered, searchable PDFs.
- `convert --letterhead first.pdf[,others.pdf]` puts page 1 of a PDF file behind the text of every page, or one file's on
  the first page and the other's on the rest. `convert --append-pdf form.pdf[#pages]` adds a PDF file's pages after the
  document, each at its own size, with its form fields fillable and its links working; give it once per file. The MCP
  `convert` tool takes `letterhead` and `append_pdf`.
- `convert x.pdf -o x.pptx` makes a deck of a PDF's pages, a slide each, as `Presentation.FromPdf` makes it; `--pages`
  chooses the pages. `-o x.odp` (and `.otp`, `.fodp`) writes the deck as OpenDocument. The MCP `convert` tool does the
  same.
- `convert` puts a PDF's pages on sheets when it writes XLSX, and now ODS too: a sheet per page with all its text and
  tables, as `Workbook.FromPdf` makes it. `--tables-only` writes only the tables, a sheet each, as before, and `--pages`
  chooses the pages read, each once. CSV from a PDF stays a file per table, now with `--pages` too. The MCP `convert` tool takes `tables_only` and `pages` the same way.
- `convert --attachments list,draw,embed` for e-mail messages: draws the attachments as pages after the body and embeds them
  in a PDF. The Sent date is written in US English, as Outlook writes it.
- `convert`, `text` and `info` read e-mail messages (`.eml`, `.emlx`, `.msg`): a message converts to PDF or any document format
  with a header block like Outlook's printed memo, `text` writes the header rows and the body, and `info` shows the
  sender, recipients, date, subject, body kind and attachments. The MCP tools read them too.
- `form export` writes the values of form fields as FDF, XFDF, XML or tab-delimited text, the format from `--format` or
  the extension of `-o`; `--field` limits it to some fields. `form import` and the `form-import` step fill a form from any
  of the four, skipping names the form does not have with a warning; `--skip-read-only` leaves read-only fields alone and
  `--record` picks a line of tab-delimited text.
- `comments export` writes the comments of PDFs as XFDF or FDF, from `--format` or the extension of `-o`, for the pages
  of `--pages`; `comments import` and the `comments-import` step add the comments of an FDF or XFDF file to their pages,
  leaving out those already there by name and warning about those for pages the file does not have.

- `convert` writes a deck (PPTX, ODP or PowerPoint 97-2003) as another deck by the output's extension: PPTX, ODP, OTP or
  FODP, and `--save-password` encrypts a PPTX, ODP or OTP output.

- `convert` to PDF: `--pages` writes some pages of a document or workbook, `--blank-pages omit` leaves out the blank
  pages before odd or even page sections, and the stamp options of `egap stamp` (`--watermark`, `--text`,
  `--page-numbers`, `--image`, `--barcode`, `--bates`, with `--anchor`, `--opacity` and the rest) stamp the new PDF.
  `egap stamp` and `convert` share the one definition of these options.
- `convert --optimize lossless|print|ebook|screen` makes a document's or workbook's PDF smaller as it is written, with
  `--image-dpi` and `--jpeg-quality`; the options are `optimize`'s own, which also takes `--image-dpi` as another name for
  `--image-resolution`.
- `--tile <gap>` for `egap stamp`, its `stamp` step and `convert` (shared with the other stamp options): repeat the stamp
  in a grid over each page, such as `--tile 200` or `--tile 25mm,20mm` (across, up).
- Built on Egami.Cli.Host 1.6.0-preview.1 and Egami 1.6.0-preview.1.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.
- `egap mcp` serves MCP resources and prompts, through Egami.Cli.Host's new support for them: the resources
  `egap://schema/workflow` (the workflow schema), `egap://formats` (what `convert` reads and writes, with each format's
  `--set` settings) and `egap://guide` (the agent guide), and the prompts `convert_folder`, `mail_merge`,
  `compare_documents`, `redact_pdf` and `shrink_pdf`, each one message naming the tools to call.
- Decks: `convert`, `render`, `info` and `text` read PowerPoint files (PPTX, PPTM, PPSX, PPSM, POTX, POTM). `convert`
  writes a deck as PDF (`--print slides|notes|handouts`, `--handout-slides`), pictures or SVG per slide, and DOCX, HTML,
  Markdown, text and the other document formats (`--no-notes`); `--slides` and `--hidden` choose slides. `info` lists
  slides, size, layouts, masters, hidden slides and fonts (JSON in `egap-info-1.json`); `text` writes each slide's text,
  with `--notes`. They read OpenDocument presentations (ODP, OTP, FODP) and PowerPoint 97-2003 decks (PPT, PPS, POT) too.
- `convert --balloons inline|formatting|revisions` prints tracked changes in balloons beside the page, with
  `--revisions markup`, as Word's Print Markup does; `--revisions simple` prints the final text with change bars. The MCP
  `convert` tool takes both.
- `portfolio create` and the `portfolio` step make a PDF portfolio of the input as cover and the files given, in folders
  with `--file folder/sub=path`, with `--view`, `--field` columns, `--sort` and `--initial`; `portfolio list` shows a
  portfolio's view, columns, folders and files, and `portfolio extract` writes its files out in their folders.

## Egap.Documents 2.4.0 (unreleased)

- Word 4.0 and 5.x documents for the Macintosh are read: `Document.Load` and `Document.Identify` find them by their bytes
  (`DocumentFormatKind.MacWord`), bare or in MacBinary, AppleSingle or AppleDouble, whatever the file is named. Text in Mac
  OS Roman (Fast Save files through the piece table), the style sheet, character and paragraph formats, tables, footnotes,
  pictures (PICT, kept and not drawn yet) and the summary are read. Word 1 and 3 files are recognised and refused. Headers,
  footers and page setup are not read yet. See [Word 4 and 5 for the Macintosh](docs/articles/formats/word-mac.md).
- Word 6 and Word 98 files from a Macintosh, wrapped in MacBinary or AppleSingle, load as DOC files.
- Palette pictures and PNGs in an exported PDF are smaller: they keep their palette indices (`/Indexed`) or their stored PNG
  data instead of being expanded to RGB and compressed again (see Egap.Pdf).
- Reports and other documents lay out and export to PDF with a third less allocation (a 560-row, 17-page invoice: 28.6 MB
  to save instead of 42.6 MB): the cells of a table share their table style levels, runs and paragraphs that resolve to the
  same formatting share one effective format, and a table's border lines are made once. The output is unchanged.
- Fixed: a floating table in a cell of another floating table, at any depth, was laid out in the text with a
  `FloatLaidOutInline` warning. It now floats in that cell as Word places it: against the cell like a floating table in a
  body table's cell (a page anchor counts from the cell's top), with the cell's text wrapping around it and the row
  growing to hold it. A floating table in any cell is now placed, in every compatibility mode, half its left border right
  of where its position puts its edge when aligned left or by an offset, as Word 2013's layout places a table.
- `RowFormat.GridBefore` and `RowFormat.GridAfter`: the grid columns a table row leaves empty before its first cell and
  after its last. They read and write as DOCX's `w:gridBefore` and `w:gridAfter`, and a DOC row that starts right of its
  table's leftmost edge, or ends left of its rightmost, reads with them. Layout starts such a row after the skipped columns,
  by the grid's widths, and columns that every row skips fall away, as Word lays them out; until now each row started at
  the table's edge. RTF and ODT do not keep them yet.
- More of Word's layout options: mirrored indents swap on the pages Word swaps them on (even pages, or odd pages in files
  from Word 2010 and older, with the new `WordCompatibility.DoNotFlipMirrorIndents`); in compatibility mode 15 the last
  line on a page no longer ends in an automatic hyphen unless `WordCompatibility.AllowHyphenationAtTrackBottom` says it may,
  and `UseWord2013TrackBottomHyphenation` chooses between moving the line to the next page and breaking it before the
  word; lines in footnotes, endnotes and text boxes snap to the document grid; DOCX's `w:wordWrap` reads and writes as
  `ParagraphFormat.WordBreak`; and lines with Chinese, Japanese or Korean text break by the rules of their East Asian
  language.
- Word's East Asian typography (needs Egami.Fonts 1.7.0): `ParagraphFormat.Kinsoku`, `OverflowPunctuation`,
  `TopLinePunctuation`, `AutoSpaceEastAsianText` and `AutoSpaceEastAsianDigits`, and `DocumentSettings.NoLineBreaksBefore`,
  `NoLineBreaksAfter`, `NoLineBreaksLanguage` and `StrictFirstAndLastCharacters`, read from and written to DOCX and laid out
  in paragraphs with Chinese, Japanese or Korean text: kinsoku on or off and custom kinsoku lists, punctuation hanging past
  justified lines, opening punctuation trimmed at a line's start and a quarter em between East Asian and Latin text.
- `DocumentSettings.PunctuationCompression` (`PunctuationCompression`) reads and writes Word's `w:characterSpacingControl`
  and, in files from Word 2013 and later, compresses commas and full stops to fit justified East Asian lines.
- The character grid lays out: a section's `LinesAndCharacters` grid spaces every character by `GridCharacterSpace`, and a
  `SnapToCharacters` grid sets East Asian characters and runs of other text in whole cells, as Word does.
- `PdfConvert` keeps a GeoTIFF's map coordinates in the PDF, as `PdfDocument.FromImages` does;
  `PdfConvertOptions.KeepGeoReference = false` leaves them out.
- A GeoTIFF picture in a document (from DOCX, ODT, HTML, Markdown or built in code) keeps its map coordinates in the PDF
  export: a geospatial viewport over the picture as drawn, following its crop, scaling, and a drawing's turn and mirror; two
  maps on a page give two viewports. `PdfExportOptions.KeepGeoReference = false` leaves them out, and a coordinate reference
  system Egap cannot register gives a `GeoReferenceNotKept` warning. RTF has no TIFF pictures, so a map saved as RTF loses
  its coordinates.
- XSL-FO input: `XslFoFormat.Load` and `XslFoFormat.Parse` read XSL 1.1 formatting objects into the document model, which
  Egap's layout engine lays out: page masters with first, odd and even pages, static content as headers and footers,
  blocks and inlines with the full property engine (inheritance, shorthands, expressions, percentages), lists, tables,
  footnotes, floats, leaders, graphics (bitmaps, SVG, PDF) and SVG and MathML in the file, links, ids, page numbers and
  citations, and the bookmark tree as the PDF outline. `Document.Load` and `Document.Identify` find XSL-FO by its root
  element (`DocumentFormatKind.XslFo`); `PdfConvert.FromFile` lays a `.fo` file out with its graphics from the file's
  folder. What the model cannot show as XSL-FO asks is reported as a `ConversionWarning`. See
  [XSL-FO](docs/articles/formats/xsl-fo.md).
- The layout draws tab leaders (dots, hyphens, underscores, heavy and middle dots) as Word draws them, on a grid from the
  page's edge, so DOCX tables of contents show their dots in PDF output.
- Last-page and blank-page headers and footers (`HeaderFooterKind.HeaderLast`, `FooterLast`, `HeaderBlank`, `FooterBlank`)
  and `PageSetup.ForcePageCount` (`ForcedPageCount`), which adds a blank page at a section's end to make its count even or
  odd. XSL-FO's last, only and blank page masters and `force-page-count` map onto them; the Word formats leave them out.
- XSL-FO: footnote separators from `xsl-footnote-separator` (none without one), `page-number-citation-last`,
  `leader-pattern="use-content"`, change bars, keeps within a line and `wrap-option="no-wrap"`, `clear`, side regions at
  their place with `display-align` and `precedence`, border, padding and space `conditionality` at page breaks,
  `table-omit-header-at-break` and `table-omit-footer-at-break`, block containers turned by `reference-orientation` and
  aligned by `display-align`, absolute containers placed by `right` and `bottom`, and page masters turned by
  `reference-orientation` (shown turned back with the PDF page's `/Rotate`).
- XML through XSLT 1.0 style sheets into XSL-FO: `XslFoStylesheet` compiles one (`Load`, `Parse`) with .NET's
  `XslCompiledTransform`, and `XslFoLoadOptions.Stylesheet` and `StylesheetParameters` run it before reading;
  `ApplyStylesheetInstruction` follows an `xml-stylesheet` instruction. `document()`, scripts and DTDs are off, includes
  are read only through a resolver (`XslFoStylesheet.FolderResolver`), the output is held to `Limits.MaxPartSize`, and
  XSLT 2.0 and 3.0 style sheets are refused. `PdfConvertOptions.Stylesheet` and `StylesheetParameters` convert XML to PDF,
  and `PdfConvert.FromFile` follows the instruction in `.xml` files.
- XSL-FO: Apache FOP's `fox:destination`, `fox:alt-text` and `fox:external-document` (the pages of a PDF or an image as
  pages), and `role` on blocks and tables as the standard PDF structure type it names in tagged PDF; other `fox:`
  extensions warn.
- Long documents with many page references lay out much faster: a field's parts and a citation's bookmark are no longer
  found by walking the whole document each time (a 480-page manual from 45 s to under 10 s). The XSL-FO reader shares one
  style's format among the paragraphs and runs that take it until one changes, so it allocates less.
- XSL-FO lines sit where FOP puts them: a line's baseline comes from the font's typographic ascender and descender
  (OS/2) rather than Word's line metrics, so the first line no longer sits about 2 pt low; a block's margin is kept at
  the top of a page (XSL 1.1 gives a margin's space conditionality retain); and a block with a background and no
  border or padding resolves its space and its first and last block's space into one (XSL 1.1, 4.3.1) instead of
  adding them.
- XSL-FO justified lines shrink their spaces to fit one more word, as FOP does (a quarter of a space for word-spacing
  normal, `word-spacing.minimum` where given), and table borders take room from the cell text: a cell's whole border in
  the separate model, half the winning border in the collapsing one, and a table's own border sits outside its content.
- XSL-FO markers are retrieved per page: `fo:retrieve-marker` with its `retrieve-position` and `retrieve-boundary`, and
  `fo:retrieve-table-marker` in table headers and footers, show on each page the marker the layout finds there, as
  running headers in dictionaries and subtotals in long tables use them.
- `PdfConvert.FromFile` converts DjVu books (`.djvu`, `.djv`, or a file that starts like one) through
  `PdfDocument.FromDjVu`, so `egap convert book.djvu -o book.pdf` and the MCP server's convert tool take them too.
- Cancellation: `Document.Load`, `DocxFormat.Load`, `RtfFormat.Load`, `OdtFormat.Load`, `Document.Layout`, `ToPdf` and
  `SaveAsPdf` have overloads that take a `CancellationToken`, which throw `OperationCanceledException` once it is
  cancelled. The token is checked before each block or paragraph is read, before each paragraph is laid out and before
  each page and picture is drawn; a PDF read by `Document.Load` stops between pages. The overloads without a token work as
  before.
- `Document.LoadAsync`, `DocxFormat.LoadAsync` and `SaveAsPdfAsync` (a path or a stream) read and write the file
  asynchronously and parse, lay out and draw on the calling thread with the token. `SaveAsPdfAsync` to a file deletes the
  file it started when it is cancelled.
- `Document.Load` with `DocumentLoadOptions` hands their `Limits` to the HTML, MHTML, EPUB and Markdown readers too.
- Page colour: `Document.PageColor` (Word's Design > Page Color), a fixed or theme colour with tint and shade, read and
  written in DOCX (`w:background`, with `w:displayBackgroundShape`), ODT (the page layout's `fo:background-color`) and RTF
  (the `\background` shape). A DOCX background's VML fill effects (two-colour and multi-colour gradients, radial
  gradients, textures, patterns and pictures) draw too and are saved back as read until the colour is set.
- **Behaviour change:** page images (`PageLayout.Render`, `PageLayout.Draw`, `ShowPreview`) and PDF exports now draw the
  page colour on every page, under everything else and as an artifact in tagged PDFs; until now they left the pages white.
  Set `PdfExportOptions.DrawPageColor` or `LayoutOptions.DrawPageColor` to `false` for the white pages, as Word's PDFs
  have unless its "Print background colors and images" option is on.
- A DOCX page's fill effect repeats as Word's PDF draws it, from the page's top left corner, the same on every page size: a
  two-colour gradient is a wave across 122.88 by 92.16 point boxes (two boxes a period when slanted, with Word's blend and
  its rules for negative angles and focus), a radial gradient a 123 by 92.28 point tile, and a frame picture a small tile
  of every third pixel at 0.12 points a pixel; until now each was stretched over the whole page. A background with no
  colour of its own draws no fill effect, as in Word. Patterns, textures, solid and multi-colour fills are drawn as before,
  so a pattern still shows as Word shows it on screen, where Word's PDF often reduces it to one colour.
- `Document.Attachments` (`DocumentAttachment`: name, data, media type, date and description): files that PDF export
  embeds as file attachments, where the conformance level allows them (plain PDF, PDF/A-3, PDF/A-4f), else a
  `LayoutWarningKind.AttachmentNotEmbedded` warning.
- A `Picture` may hold a PDF page (`application/pdf; page=N`): PDF export draws it as the page itself, vector content and
  text kept; other canvases draw it as a raster, and the RTF, HTML and Markdown writers write it as a PNG.
- PDF pages as pictures: `ImageData.FromPdf(pdf, pageNumber, box)` makes one, showing the crop box or the trim, bleed, art
  or media box (`application/pdf; box=trim; page=N`). `DocumentBuilder.InsertPdfPage` (a path or bytes),
  `Paragraph.AddPdfPage` and the report `Container.PdfPage` place a page at its own size in points, after its rotation and
  user unit, or at a given size, one side alone keeping its proportions. `Picture.IsPdfPage` and `Picture.PdfPageNumber`
  read it back. `Container.Image` sizes a PDF picture by its page instead of at 72 points.
- PDF export places each page once as a form, however often it is drawn; pages of one file share the fonts and images they
  copy. `PdfExportOptions.PdfPictures` (`PdfPictureMode.Raster`, at `PdfPictureDpi`) draws them as images instead. In a
  PDF/A export a page goes in converted to the export's part; one Egap's PDF/A conversion cannot fix (transparency in
  PDF/A-1, say) is drawn at 300 dots per inch with a new `LayoutWarningKind.PdfPictureRasterized` warning. In a tagged
  PDF the page is one Figure with the picture's alternative text: its own marked content keeps no MCIDs or artifacts.
- Letterheads: `Section.SetLetterhead(PdfLetterhead)` puts a picture as big as the page behind the text, in the section's
  headers. `PdfLetterhead.From` and `FromFile` take pages of a PDF file, `FromFiles` two files, and the constructor any
  `ImageData`. A second picture for the pages after the first gives the section a different first page, its first-page
  header and footer copied from the others. Headers a section shows from an earlier section become its own copies, so
  their text stays. Reports take one with `PageDescriptor.Letterhead`, and `PdfConvertOptions.Letterhead` puts one on a
  converted document. DOCX and ODT keep it as a header PDF picture.
- Appended PDF forms: `DocumentBuilder.AppendPdf` (a path or bytes, with `PdfAppendOptions`: `Pages`, `KeepFormFields`,
  `KeepLinks`, `Description`) adds each page of a PDF file as a section at the page's size and orientation, with no
  margins and empty headers and footers. A PDF export keeps the form fields fillable, joined to the output's form, and
  the links working, moved to where each page is placed; a link to a page not appended is left out. A field whose name
  is taken is renamed, with a new `LayoutWarningKind.PdfPictureFieldsRenamed` warning. In tagged output the fields are
  Form elements and the links Link elements. `PdfConvertOptions.AppendPdfs` (`PdfAppendFile`) appends files to a
  converted document.
- DOCX and ODT keep PDF pictures, so a document saved and read back still exports the page as vectors. DOCX shows a PNG
  of the page and keeps the PDF file beside it, in an extension of the picture's blip that Word keeps when it saves the
  file. ODT stores the page as a one-page PDF with a PNG replacement in the same frame, as LibreOffice stores PDF images;
  LibreOffice shows it and exports it as vectors. Both write `Picture.Fallback` as the PNG when it is set.
- The DOCX and ODT readers read a picture that is a PDF file as a PDF picture, with the PNG the file shows in
  `Picture.Fallback`: Egap's own DOCX extension keeps the page, a PDF part other producers point the picture at reads as
  page 1, and so does a PDF image in an ODT frame, as LibreOffice stores it.
- `PdfConvert.FromDocument` writes a loaded `Document` as `PdfConvert.ToPdf` writes a file.
- `ConversionWarningKind.AttachmentNotShown` and `EncryptedContentDropped`.
- `DocumentFormatKind.Eml`: `Document.Identify` tells an e-mail message (EML, or Apple Mail's EMLX) by its header lines or
  its extension, and `Document.Load` reads one once Egap.Documents.Email's `EmailFormat.Register()` has run.
- `DocumentFormatKind.Msg`: `Document.Identify` tells an Outlook item (MSG) by the `__properties_version1.0` stream at its
  compound file's root, or by its extension, and `Document.Load` reads one once `EmailFormat.Register()` has run.
- `DocumentFormatKind.Ppt`: `Document.Identify` tells a PowerPoint 97-2003 deck (PPT, PPS or POT) by its
  `PowerPoint Document` stream, or by its extension, and `Document.Load` reads one once Egap.Presentations'
  `PresentationDocument.Register()` has run (it says so otherwise). `Document.IsEncrypted` and `Identify` tell a PPT
  encrypted with a password by its EncryptedSummary stream or its Current User token.
- `DocumentFormatKind.Odp`: `Document.Identify` tells an OpenDocument presentation (ODP, OTP or flat FODP) by its
  mimetype or root element, and `Document.Load` reads one once Egap.Presentations' `PresentationDocument.Register()` has
  run (it says so otherwise).
- Fixed: cropped pictures are drawn cropped. A picture's crop (DOCX `a:srcRect`, and the crops DOC, RTF and ODT carry)
  was read and written but not drawn, so PDF export and page rendering showed the whole image squeezed into the box. Now
  the shown part fills the box: the whole image is embedded as stored, placed larger and clipped, and a negative crop
  leaves space. Raster, SVG, EMF and WMF pictures all crop.
- Fixed: an autofit table whose cells give no width (no `w:tcW`, or `auto`) is fitted to its content, as Word does when it
  opens the file, instead of taking the widths of its grid (`Table.Grid`), which is then only what the content measured
  when the file was saved, or an even split a program wrote. Without a table width (`TableFormat.Width`) the table is as
  narrow as its content allows; with one it spans that width. Egap's own DOCX files have such tables, so a long cell next
  to a short one no longer wraps in half the width, and the table is no longer taller than in Word, moving everything
  after it. A fixed layout, or a width on any cell, keeps the grid as before; tables without a grid still span the text
  width.
- Fixed: horizontal table borders take room, as in Word. The border between two rows adds its width to the lower row
  (three widths for a double border), with the text below it; the table's top border moves its first row down, and its
  bottom border moves down what follows the table. Rows had come out short by their border, so a table with 0.5 pt rules
  crept up 0.5 pt a row against Word. Rows of exact height keep their height. This holds in every compatibility mode.
- Fixed: where tables sit in documents from Word 2010 and older (`WordCompatibility.TableIndentFromCellText`), as Word
  places them. A table in a cell no longer moves left by its cell margin, and a right-aligned table moves right by its last
  cell's right margin, so that cell's text ends at the right edge. Both had come out 5.4 pt from Word with Word's
  default margins.
- Fixed: where floating tables sit in documents from Word 2010 and older (`WordCompatibility.TableIndentFromCellText`),
  as Word places them. The position places the table from its first cell's text to the end of its last cell's text, with
  the table's indent inside: a centred table moves by (indent − left margin + right margin) / 2, one at the right edge
  moves right by its last cell's right margin, and one at the left or by an offset moves right by its indent. Centred and
  right-aligned floating tables had come out 5 to 18 pt to the left. A percentage table width is a share of the text
  width and the first and last cells' margins, and a right-aligned table in the flow moves right by its first cell's
  left margin (not its last cell's right margin).
- Fixed: Word 2013's layout (compatibility mode 15) moves a left-aligned table right by half its first cell's left
  border, and so does every mode for a table in a cell; tables had come out a quarter point to the left with 0.5 pt
  borders, more at each level of nesting. A floating table aligned inside or outside changes sides on even pages, as in
  Word.
- Fixed: a table read from DOCX whose file sets no cell margins (no `w:tblCellMar`, and no table style with one) has
  none, as in Word, instead of 5.4 pt on each side; HTML and ODT export write the same. Tables made in code keep
  5.4 pt.
- PDF export: `PdfExportOptions.Pages` writes only the pages a `PdfPageRange` chooses (`"1-3,z"`), counted as laid out;
  `PdfExportOptions.BlankPages = BlankPageMode.Omit` leaves out the blank pages the layout adds so a section starts on an
  odd or even page; and `PdfExportOptions.Stamps` draws `PdfStamp`s (a watermark, page numbers, Bates numbers, images) on
  the new PDF, counting its own pages. Pages left out keep their printed numbers as page labels; links, named destinations,
  outline entries, comments and form fields on them are dropped, and so are the structure elements of a tagged PDF that
  showed only them. In PDF/A and PDF/UA a text stamp without a font takes the document's default font; in PDF/A-1 a
  see-through stamp is drawn opaque in a lighter colour, with a `StampDrawnOpaque` layout warning. The defaults write the
  same file as before.
- Layout: `PageLayout.IsInserted` tells a blank page the layout added for an odd or even page section start.
- Layout: text goes on both sides of a float, as Word lays it out. A line beside a picture, shape or text box with
  `WrapSide.Both` (Word's `wrapText="bothSides"`, ODT's parallel wrap, RTF and DOC shapes) and beside a floating table read
  from Word fills the gap on the left of it and then the gap on the right at the same height, each gap a line of its own
  for breaking and justification. As in Word, a gap narrower than 18 points stays empty, and so does a gap the next word
  does not fit in. Before, the text took only the side with more room. `WrapSide.Largest`, `Left` and `Right` are
  unchanged, and floating tables read from HTML or made by a report's `Floating` still wrap on one side.
- Layout: floats in table cells, as Word lays them out. A picture, shape, text box or floating table anchored in a cell
  is placed against the cell (column, margin and text anchors are its text area, page anchors its outer edges, a
  paragraph anchor the paragraph in the cell) and kept within its width; the cell's lines wrap around it, on both sides
  as in the body; the row grows to hold the float's bottom unless it is behind or in front of the text. A floating table
  in a cell is kept whole. Before, a float in a cell was placed against the
  page and wrapped the body's text, and a floating table in a cell was laid out in the text with a `FloatLaidOutInline`
  warning, which now only one inside another floating table, header, footer, note or text box gets.
  `FloatingPlacement.LayoutInCell` off places the float on the page in compatibility mode 14 and below, as Word 2010 does.
- Layout: floating tables in headers and footers, as Word lays them out. A header's or footer's floating table is placed
  on the page, whole, by its anchors (column and text anchors are the header's text area, a text anchor's top the
  paragraph after it), and the body's text wraps around it as around one of its own, on every page that shows the
  header; in compatibility mode 15 the header's or footer's own text wraps around it too, and a footer whose text wraps
  grows upwards. The header does not grow to hold it. Before, it was laid out in the header's text with a
  `FloatLaidOutInline` warning, which now only a floating table inside another floating table, a note or a text box
  gets. Text that flows around floats keeps widow and orphan control (a first row with lines on both sides of a float
  counts as one line), and a paragraph that goes on onto a page with a header's floating table flows around it.
- Layout: a floating table in a footnote, endnote or text box no longer gets a `FloatLaidOutInline` warning. Word lays
  these out in the text too, where a table without a position would be, its offsets and text wrapping not used; Egap
  already laid them out that way. A floating table inside another floating table still gets the warning.
- Layout: a line too wide for the last gap beside floats with text on both sides goes to the next row, as Word sets it,
  unless nothing is in its row yet.
- `PdfExportOptions.Optimize` makes the PDF smaller with a `PdfOptimizeOptions` preset as it is written: each picture is
  encoded once, after the last page is drawn, at the size its largest placement needs, by `PdfDocument.Optimize`'s rules
  (downsampled above 1.5 times the target, photos as JPEG, the rest as Flate or CCITT G4, a JPEG at or under the target
  and quality kept), cropped parts of pictures cut away, then the other optimize passes run. `ToPdf` returns a document
  whose `LastOptimizeReport` says what was done. Null, the default, writes the same file as before.
- Tracked changes, as Word's PDF export with markup prints them:
  - `RevisionBalloons` on `LayoutOptions` and `PdfExportOptions` (the export's wins unless it is `Inline`): with
    `Revisions`, `RevisionView.Markup` takes deleted and moved-away text out of the lines, which break as in the final
    text, and marks where it was with a small triangle in the change's colour; with `Formatting`, formatting changes get the
    triangle instead of their dotted underline.
  - The balloons print in a pane beside the page, the one `PdfCommentMode.Margin` uses, in one stack with the comments in
    the order of their lines, as Word lays them out: "Deleted:", "Formatted:" with Word's words for the change ("Font:
    Bold", "Centered"), "Moved up [n]:" and "Moved (insertion) [n]", each in its author's colour,
    with a dotted line to its line (an arrow for a paragraph's formatting). A deleted paragraph or table row takes no room;
    its balloon shows its text, a row's first cell with a "..." button. Only pages with balloons shrink. When a page's
    balloons do not all fit, the first beside each line stays, as Word keeps it, and the rest go to the list at the end,
    then called "Comments and Changes", with their page numbers. In tagged output change balloons are artifacts,
    so PDF/UA-1 and PDF/A-2 hold.
  - Newly numbered paragraphs show their number as an insertion. A change bar covers the paragraph's space before beside
    its first line and its space after beside its last, and an inserted or deleted table row from its top to 7.2 points
    below its bottom (a row left out for its balloon, the 12 points above where it was), as Word draws them. A change's
    balloon is as many lines high as its changed text's font makes them, as in Word, not its bold label's.
  - `RevisionView.Simple`: the final text with change bars (Word's Simple Markup). HTML, EPUB and Markdown write it as
    `Final`.
  - `DocumentSettings.MarkupVisibility` (`MarkupVisibility`), read from and written to DOCX `w:revisionView`: the markup
    view leaves out formatting marks, or insertion and deletion marks (deleted text then leaves the page), as the document
    asks, and bars only the changes it shows.
  - Marks follow Word: the first two authors are Word's red (#D13438) and blue (#0078D4), in pages, PDFs and HTML (the
    other six colours are as before); moved text is green (#2C6234) with a double underline or strike; change bars are
    black, 0.72 points wide and 36 points out from the text (half the margin when that is narrower), where they were
    1 point wide and 9 points out.
- `PdfCommentMode.Margin` prints the page smaller by Word's rule (the page width over the width up to the right margin
  plus a 266.45-point pane: 75.4 % on A4 with 1-inch margins) where it was a fixed 76 %, only on pages with balloons, and
  draws the comment balloons as Word does: a grey pane, "Commented [initials n]:" balloons, replies under their comment,
  and dotted lines.
- `DocumentFormatKind.Pptx`: `Document.Identify` tells a PowerPoint deck by its `ppt/` parts or its extension, and
  `Document.Load` reads one once Egap.Presentations' `PresentationDocument.Register()` has run (it says so otherwise).
- Charts: `ChartPlot.ChangeType` changes a plot's type within its family (column, bar, line, area and radar; pie and
  doughnut), keeping its series, values, labels and axes.
- Charts: an exploded 3D pie shows the cut faces of its slices that face the eye.
- DrawingML shapes in Word documents and spreadsheets: dashes on closed outlines start where PowerPoint starts them, an HSL
  picture change with no saturation draws black, and circle and rectangle gradient paths with a tile rectangle are tiled
  as PowerPoint tiles them (shared with Egap.Presentations).
- DrawingML shapes in Word documents draw with Egap.Presentations' new fills and effects (the shared shape painter):
  pattern fills are drawn as their bitmaps instead of their two inks blended, path gradients run from their focus, and
  outer shadows, glows, soft edges, reflections, inner shadows, preset shadows, blur and top bevels are drawn. Colour
  changes follow PowerPoint: `inv` inverts in linear light, `gray` takes Rec. 709's weights, `satMod` past 100 % reaches
  the pure hue, and `hslClr`, `scrgbClr` and every preset and system colour name are read.
- Pattern fills on DrawingML shapes in Word documents start at the page's corner, as Word draws them, instead of the
  shape's, and the diagonal hatches have Word's soft edge.
- Document variables: `Document.Variables` (a `DocumentVariableCollection`, names compared without regard to case, as
  Word does) and DOCVARIABLE fields (`FieldKind.DocVariable`), which show a variable's value or Word's
  `Error! No document variable supplied.` (`Error! Document Variable not defined.` without a name). DOCX `w:docVars` and RTF `\docvar` groups are read and written (an untouched
  `w:docVars` is kept as it was), DOC files' variables (StwUser) are read, and saving as ODT leaves them out with a
  warning. `Clone`, mail merge and compare copy them. Checked against Word's own results and files.
- Space between paragraphs is laid out as Word lays it out: the larger of the first paragraph's space after and the next
  one's space before, where Egap used to add them up. Automatic spacing (`SpaceBeforeAuto`, `SpaceAfterAuto`, Word's
  beforeAutospacing and afterAutospacing), which was laid out as no space, is now Word's HTML spacing: 14 points, none
  between items of one list, before the first paragraph of a story or at the top and bottom of a table cell. The new
  `WordCompatibility.DoNotUseHtmlParagraphAutoSpacing` reads and writes Word's `doNotUseHTMLParagraphAutoSpacing` (it used
  to be listed in `OtherSettings`): with it, spacing adds up and automatic spacing is 5 points before and 10 after. RTF
  keeps it as `\htmautsp`, the other way round, so RTF files without `\htmautsp` add spacing up as before. This moves
  paragraphs, and so page breaks, in Word documents whose paragraphs set both space after and space before, or automatic
  spacing. Documents read from ODT, HTML, EPUB and Markdown keep adding spacing up.
- Thai, Lao, Khmer and Myanmar text, written without spaces between words, breaks into lines between dictionary words,
  where before a line broke only at a space or overflowed. `Find` and `Replace` with `WholeWord` and `Compare` use the
  same word boundaries: a whole Thai word is found inside a run of letters, and a changed word is a change of that word,
  not of the whole run.
- Justified lines before breaks are laid out as Word lays them out. The line before a manual line break (Shift+Enter) or
  a display equation now stretches to the margins, unless the document has Word's `doNotExpandShiftReturn`, which the new
  `WordCompatibility.DoNotExpandShiftReturn` reads and writes (it used to be listed in `OtherSettings`). The line before a
  page or column break stretches in compatibility modes 14 and below and stays at the start in mode 15. A manual line
  break that ends a paragraph now leaves an empty line after it, and a manual line break on either side of a display
  equation, as Word writes them, no longer adds an empty line. No-break spaces keep their width on justified lines, and only
  spaces after a line's last tab stretch. DOC (`fExpShRtn`) and RTF (`\expshrtn`) files keep the setting too, stored the
  other way round as Word does, so RTF files without `\expshrtn`, from Word's own or other applications, lay those lines
  out like last lines. Documents read from ODT keep the old rule.
- Justified and distributed paragraphs now break lines as Word 2013 and later do: a line takes one more word when its
  spaces can shrink to fit it, by up to a quarter of their width in all and each by no more than half of what it would
  stretch had the line ended a word earlier. This changes line breaks, and so page breaks, in justified text from Word
  documents in compatibility mode 15 (DOCX from Word 2013 and later, RTF and documents made in code): it often takes fewer
  lines, as it does in Word. Automatic hyphenation of such lines no longer keeps to `DocumentSettings.HyphenationZone`,
  which Word ignores there too. The new `WordCompatibility.ShrinkJustifiedSpaces` turns it off. It is off below mode 15 (Word
  2010 and older, DOC files) and for ODT documents, and it is not saved to DOCX, since Word has no setting for it.
- Needs Egami.Fonts 1.6.0 (`ParagraphStyle.JustifyLineBreaks`, `StretchNoBreakSpaces` and `SpaceShrink`).
- Built on Egami 1.6.0-preview.1, Egami.Metafiles 1.1.0-preview.1 and Egami.Barcodes 1.1.0-preview.1;
  Egami.Fonts.Substitutes stays at 1.1.0.
- EPS pictures: layout, rendering and PDF export run an Encapsulated PostScript picture's program and draw what it draws as
  vectors, its text staying text in a PDF. It runs without files or network and within 50 million steps, 256 MB and 30
  seconds. One that fails, passes a limit or draws nothing is drawn by its preview, with the new
  `LayoutWarningKind.EpsPictureFallback` warning: Photoshop's image, else the TIFF preview, else the metafile preview as
  vectors, else the EPSI bitmap, through Egami's `EpsFile`. One that draws nothing or passes a limit and has no preview is an empty box with
  the new `LayoutWarningKind.PictureNotDrawn` warning. Slides draw EPS pictures the same way. `ImageData.FromBytes`
  recognises EPS as `application/postscript`, DOCX and ODT keep EPS parts with an `.eps` name, RTF writes the picture as an
  EMF of its vectors with a PNG beside it (a PNG alone when the EMF would pass 4 MB), and HTML, EPUB and Markdown write it
  as a PNG. Egap loads pictures with Egami.Metafiles' format registered, so a metafile preview loads wherever Egami
  decodes a picture.
- `PdfConvert.FromFile` takes PostScript and EPS files (`.ps`, `.eps`, `.epsf`, `.epsi`, or told by content), with the new
  `PdfConvertOptions.PostScript` for pages, limits and fonts; stamps, optimizing and PDF/A apply to them.
- The RTF writer writes page margins a document leaves unset as the inch layout gives them, so readers no longer take
  RTF's default of 1.25 inches left and right; a later section without margins no longer takes the first section's.
- Word's barcode fields: `FieldKind.DisplayBarcode` and `FieldKind.MergeBarcode`. Layout, PDF export and rendering draw a
  DISPLAYBARCODE field's symbol in vectors in place of its result (QR, CODE128, CODE39, NW7, EAN13/JAN13, EAN8/JAN8, UPCA,
  UPCE, ITF14/CASE and JPPOST, with the `\s`, `\h`, `\r`, `\f`, `\b`, `\t`, `\q`, `\p` and `\x` switches), DOCX, RTF
  and DOC keep the fields, and a mail merge makes each MERGEBARCODE field the DISPLAYBARCODE field of its value.
- Formula fields: `FieldKind.Formula` (`= expression`), which `UpdateFields` and `Field.Update` now compute as Word does:
  `+ - * / % ^`, comparisons, parentheses, Word's eighteen functions (`SUM`, `AVERAGE`, `IF`, `ROUND` and the rest),
  bookmarks and nested fields, and in a table cell A1 and RnCn references, ranges and `LEFT`, `RIGHT`, `ABOVE` and
  `BELOW`, with a row's cells counted in order as Word counts them and cell numbers with digit grouping, signs, percent
  signs and currency symbols set apart by a space (and, before the first number `LEFT` or `ABOVE` meets, the numbers in
  text such as `Item 7`). The DOCX reader takes the document's decimal symbol and list separator
  for them. Errors show Word's texts, such as `!Zero Divide`. Checked field by field against Word's own results.
- `\#` numeric pictures follow Word's rules for every field, a mail merge's included: `#` shows a space for a missing
  digit, `x` drops digits, `-` and `+` show the sign, text in apostrophes, and positive, negative and zero sections.
  Before, the picture went to .NET's number formatting, which dropped missing digits and read sections and quotes its own
  way.
- INCLUDETEXT fields include another document's text, or a bookmark's, when `UpdateFields(FieldUpdateOptions)` or
  `Field.Update(FieldUpdateOptions)` is given an `IncludeResolver`; without one no file is read and the fields keep their
  results. `FieldIncludes.FromFolder` makes a resolver that loads documents from under one folder only, refusing `..`,
  rooted paths, links and junctions, UNC paths, addresses and other file kinds. Included paragraphs and tables are
  spliced in as Word does, styles matched by name (missing ones copied) and lists kept; fields in them are updated in
  the including document unless `\!` keeps their results; nesting stops twenty levels deep, as in
  Word, and one update includes at most 1,000 documents.
  `FieldUpdateOptions.Now` sets the time DATE and TIME show.
- INDEX and XE fields (`FieldKind.Index`, `FieldKind.IndexEntry`): updating an INDEX field lays the document out, as Word
  does, and lists the body's XE entries with the pages they are on, as plain numbers, in the new built-in styles Index 1
  to Index 9 and Index Heading (`BuiltInStyle.Index1` to `Index9`, `IndexHeading`). XE takes sub-entries (`Fruit:Apple`),
  `\b`, `\i`, `\r` page ranges, `\t` cross-references, `\f` types and `\y` yomi; INDEX takes `\b`, `\c`, `\d`, `\e`,
  `\f`, `\g`, `\h`, `\k`, `\l`, `\p`, `\r`, `\s`, `\y` and `\z`. Entries sort in the document's language, or `\z`'s.
  Layout runs again while the index moves entries to other pages, at most three times; updates without an INDEX field lay
  nothing out.
  Checked against Word line by line, headings and bold and italic page numbers included. Word puts an index with columns
  in a section of its own, and Egap's model cannot hold that field, so it loads from Word's file as plain paragraphs.
- A tab in a field code is part of `Field.Code`, as Word reads it; it was dropped before.
- IF fields compare numbers from nested fields (`IF { = SUM(ABOVE) } > 100 "Yes" "No"`), formulas and bookmarks as
  numbers, digit grouping included. A nested field's code no longer leaks into the IF's operands.
- Ruby: a `Ruby` inline holds its base's inlines and the annotation's `Text`, `TextFormat`, `Position`, `Alignment`,
  `FontSize`, `Raise`, `BaseFontSize` and `Language`. Layout sets the annotation over (or under) its base as Word
  does, without overhang, and makes room for it in the line; tagged PDF puts base and annotation in Ruby, RB and RT
  elements. DOCX reads and writes `w:ruby`, which was kept as an island before, and ODT `text:ruby` with its ruby style.
  RTF and Markdown write the base. The annotation is not part of the paragraph's text, but comparison sees a change of it.
- Emphasis marks: `RunFormat.Emphasis` (`EmphasisMark` Dot, Comma, Circle and UnderDot, Word's `w:em` and ODF's
  `style:text-emphasis`) draws its marks beside the text; tagged PDF marks them as artifacts.
- Tate-chu-yoko: `RunFormat.CombineUpright` (Word's horizontal in vertical, `w:eastAsianLayout w:vert`) reads and writes
  in DOCX; Egap lays text out horizontally, where it changes nothing. Two lines in one (`w:combine`) stays as it was.
- Text boxes place their text at the top, centred or at the bottom: `Shape.TextVerticalAlignment`, read from and written
  to DOCX (`wps:bodyPr anchor`, and VML's `v-text-anchor` on reading), RTF and DOC (`anchorText`). Text taller than the box
  starts at the top. `WordCompatibility.DoNotVerticallyAlignInTextBox` (Word's `doNotVertAlignInTxbx`, RTF's `\notvatxbx`)
  lays every text box out from the top, as Word does under it.
- The tab after an underlined list label is no longer underlined, as in Word; `WordCompatibility.UnderlineTabInNumberedList`
  (Word's `underlineTabInNumList`) underlines it again.
- Document grid: `PageSetup.DocumentGrid` (`DocumentGridType`), `GridLinePitch` and `GridCharacterSpace` hold Word's
  `w:docGrid`, read from and written to DOCX, read from DOC, and with the kind and pitch in RTF (`\sectlinegrid`). On a
  grid with lines, lines that snap to it take whole steps, the pitch times the line spacing (the pitch for at-least
  spacing, none for exact), with the text centred, as Word lays them out. Table cells snap only under
  `WordCompatibility.AdjustLineHeightInTable` (Word's `adjustLineHeightInTable`). In the 140 grid files of the Word
  corpus, line-to-line distances that match Word's PDFs within 1 point went from 102 to 2182.
- Underlines stop before the spaces at the end of a line, as in Word; `WordCompatibility.UnderlineTrailingSpaces` (Word's
  `ulTrailSpace`, which was kept in `OtherSettings` before) underlines them again. No-break spaces at a line's end stay
  underlined. Documents read from ODT, HTML, EPUB and Markdown keep underlining them.
- The RTF writer writes SVG pictures (barcodes among them), charts, shape groups, SmartArt and DrawingML shapes as EMF
  pictures (EMF+ with GDI records beside them, through Egami.Metafiles' `EmfCanvas`), so Word shows them as vectors,
  with a PNG of each in `\nonshppict` for readers without EMF. SVG pictures were PNGs, and charts, shape groups and
  SmartArt without a picture of their own were their text.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.
- The DOCX writer no longer writes an empty `w:tabs` (the schema needs at least one `w:tab`) for a paragraph whose tab
  stops are an empty list, such as one whose own tabs a tracked change took away; it leaves the element out, as Word does.
- `DocumentCompare.Run` uses less memory and runs faster: a 300-page document with 1 % of its paragraphs edited allocates
  about 4 MB instead of 76 MB, and two rewritten 1,000-page documents 152 MB instead of 592 MB. The results are the same.
- A paragraph clamped by `ParagraphFormat.MaxLines` keeps its first-line indent (it was dropped, so the first line of a
  clamped paragraph started at the left indent).
- Indents are laid out by Egami's text indent (`ParagraphStyle.TextIndent`, Egami 1.7.0): tab stops are measured from the
  paragraph's box, the left indent or the first line when it is further left, so a tab after a line break or on a wrapped
  line reaches the same stop as on the first line, and the default stops after a first-line indent count from the left
  indent, as in Word. In the Word corpus 2,679 of 2,683 files lay out as before and two lay out closer to Word's PDFs (+47
  matched lines); one document, in two copies, wraps a TOC page number Word keeps on its line (-3 matched lines of 3,482).
  `LineBox.Bounds` of an indented line now starts at the box start (the left indent, or the first line when it is further
  left) and spans the box's width, with `LineBox.Line.Left` the indent inside it. Right-to-left paragraphs keep their indents
  on the physical left, as before.
- Text after a right tab past the right indent stays on its line, as in Word (a table of contents' page numbers beside a
  right indent wrapped to a line of their own). In compatibility mode 15 a right, centred or decimal stop past the column
  is taken at the right indent; earlier modes keep it where it is. In the Word corpus 8 of 2,683 files match more of
  Word's lines (+71) and none fewer.
- A tab's leader is chosen by the stop it goes to in indented paragraphs with more than one leader stop.
- Laying out and exporting a long report allocates less, so it spends less time in garbage collection: the 560-row
  invoice of the fluent report API allocates 35.4 MB in `SaveAsPdf` instead of 42.6 MB (-17%). Runs that look alike share
  their text style, table borders reuse their stroke and paint, and the glyph text of a run, the font family cache and
  the page content buffer no longer allocate per call. The PDF files are byte for byte the same. `ReportBenchmarks` in
  `benchmarks/Egap.Documents.Benchmarks` measures the report, and an allocation budget test keeps it from growing.

## Egap.Documents.Html 2.4.0 (unreleased)

- `HtmlFormat.LoadAsync` and `ParseAsync`, `EpubFormat.LoadAsync` and `PdfConvert.FromHtmlAsync` fetch what a page links
  to through the new `ResourceResolverAsync` on `HtmlLoadOptions` and `EpubLoadOptions`: the page is read, what it asked
  for is fetched, up to six at once, and the page is read again, for up to three rounds while new addresses turn up. They
  prefer it to `ResourceResolver` when both are set. The synchronous methods refuse options with only
  `ResourceResolverAsync` set, with an `ArgumentException` that names the method to use.
- `HtmlFormat.Load` and `Parse` and `EpubFormat.Load` have overloads that take a `CancellationToken`, checked before each
  block (and each EPUB chapter).
- Style sheets' `@import` rules are followed through the resolver, against the importing sheet's address, up to eight
  levels deep; the imported rules come before the importing sheet's own, and an import for other media is skipped.
- HTML exports write the document's page colour (`Document.PageColor`) as the body's background colour.
- PDF files a page shows read as PDF pictures, which a PDF export draws as vectors: `img` with a PDF `src`, `object`
  whose `data` names a PDF or whose `type` is `application/pdf`, and `embed` and `iframe` with a PDF `src`. A `#page=N`
  fragment picks the page. The picture takes the element's width and height, or else the page's own size. Other
  `object`, `embed` and `iframe` content is still left out with a warning, and is not fetched.
- MHTML archives are read with MimeKit.Core 5.0.0 (MIT), which Egap.Documents.Email reads messages with too; the archives read as
  before. Encoded words and charsets the code pages hold (KOI8-R, ISO-2022-JP, Big5 and the like) are decoded, and the
  package registers .NET's `CodePagesEncodingProvider` once for that.
- EPUB fonts written with `EmbedFonts` are smaller, by 17 to 49 % on the fonts tried: the subset holds only the glyphs the
  text's characters are drawn with, renumbered, where before it kept every glyph id up to the last one used. Ligatures,
  contextual forms, mark positions and kerning (GSUB, GPOS, GDEF and kern) are kept for those glyphs, so the text shapes as
  with the full font, and the character map holds only the characters used.
- MHTML archives embed `Document.EmbeddedFonts` as the same subsets, where before they embedded each font whole.
- `<ruby>` reads as a `Ruby` per base, with its `<rt>` as the annotation (its `ruby-position`, `ruby-align` and format)
  and `<rp>` dropped, and writes back the same way, `<rp>` parentheses included. CSS `text-emphasis`, its longhands and
  `-webkit-` forms read as emphasis marks and `text-combine-upright` as `CombineUpright`, both written back. EPUB reads
  and writes them through the same path.
- Documents read from HTML, MHTML and EPUB lay justified lines out as browsers do: the line before a `<br>` stays at the
  start, and no-break spaces stretch, whatever `WordCompatibility.DoNotExpandShiftReturn` says.
- Documents read from HTML, MHTML and EPUB set `WordCompatibility.ShrinkJustifiedSpaces` off, so justified text breaks as
  in a browser, where lines only stretch.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.

## Egap.Documents.Email 2.4.0 (unreleased)

- `EmailFormat.LoadAsync` (a path or a stream) and `EmailLoadOptions.ResourceResolverAsync` fetch what an HTML body links
  to asynchronously, as `HtmlFormat.LoadAsync` does. `EmailFormat.Load` has overloads that take a `CancellationToken`,
  checked before each block of the body and each attachment drawn. The synchronous methods refuse options with only
  `ResourceResolverAsync` set.
- Messages are parsed with MimeKit.Core 5.0.0 (MIT), MimeKit's package without BouncyCastle, which replaced MimeKitLite
  (stopped at 4.18.1) for this package and Egap.Documents.Html; messages read as before.
- A new package for e-mail. `EmailFormat.ReadMessage` reads an EML message (RFC 5322 with MIME) or Apple Mail's EMLX into
  a read-only `EmailMessage`: every header decoded, `From`, `Sender`, `ReplyTo`, `To`, `Cc` and `Bcc` as `EmailAddress`
  records, `Date`, `Subject`, `MessageId` and `Importance`, the HTML and plain-text bodies, and the attachments with file
  name, media type, size, content id and data, an attached message read as a message of its own. Encoded words (RFC 2047)
  and RFC 2231 parameters are decoded in any charset .NET or its code pages know, Python's `eucgb2312_cn` and `big5_tw`
  among them.
- The body is the one a mail program shows: the richest alternative, HTML before plain text before enriched text; plain
  text with format=flowed (RFC 3676, DelSp included) joined into its paragraphs; text/enriched and text/richtext as HTML.
  Pictures a `multipart/related` HTML body links to by `cid:` URL or `Content-Location` are shown, not attached.
- `EmailFormat.Load`, `Document.LoadEml` and `EmailFormat.ToDocument` lay a message out as a document with a header block
  in the shape of classic Outlook's memo print: the sender's name over a thick rule, then From, Sent, To, Cc, Subject,
  Importance and Attachments rows as Outlook writes them, the Sent date as a long date in `EmailLoadOptions.Culture` and
  `TimeZone`. HTML bodies go through Egap.Documents.Html, without the conditional comments only Outlook reads. In a gate
  against classic Outlook on 41 messages in 12 languages, the header rows matched Outlook's exactly in 40 and the body
  text in 40.
- `EmailLoadOptions.Attachments` (`List` by default, or `None`) and `AttachmentSizes` choose how attachments show; nothing
  outside the message is fetched except through `ResourceResolver`, and `Limits` bounds size, parts and nesting.
- `EmailFormat.Register()` lets `Document.Load` read `.eml` and `.emlx` files.
- Outlook's MSG files ([MS-OXMSG]), Unicode and ANSI: `ReadMessage`, `Load` and `Document.LoadMsg` read them into the same
  `EmailMessage` and document. The body is the HTML one, else the compressed RTF one ([MS-OXRTFCP], CRC checked) with
  wrapped HTML or text taken back out ([MS-OXRTFEX]) and RTF of its own read by the RTF reader, else the text one.
  Recipients, attachments, attached messages, OLE objects and `cid:` pictures are read; `EmailMessage.MessageClass` names
  the item's class.
- Calendar items and meeting messages ([MS-OXOCAL]): `EmailMessage.Appointment` (`EmailAppointment`) has start, end,
  location, all-day, recurrence (`EmailRecurrence`), show-as (`EmailBusyStatus`) and meeting status
  (`EmailMeetingStatus`), and the header block has the rows Outlook prints for them. In a gate against classic Outlook on
  64 MSG files (mail, ANSI, RTF and plain bodies, appointments and meetings), the header rows matched in all 64 and the body
  text in 63.
- Attachments in the document: the `EmailAttachmentOptions` flag `Draw` adds each attachment Egap reads as pages
  after the body under a heading with its name (PDF pages, pictures, Word, ODF, RTF, HTML, Markdown and text documents,
  CSV and tab-separated tables, attached EML and MSG messages with their own attachments), while `Embed` puts the files on
  `Document.Attachments` for PDF export to embed. An attachment Egap does not read gets a
  `ConversionWarningKind.AttachmentNotShown` warning; attached messages are drawn at most eight deep. `egap convert` has
  `--attachments list,draw,embed`.
- An MSG item with an RTF body shows its attachments as Outlook does: an icon with the name under it at each attachment
  placeholder (`\objattph`), the rest at the end of the body; the icon is the metafile the item carries for it when there
  is one.
- Outlook's `winmail.dat` (TNEF, [MS-OXTNEF]) is read through MimeKit's TNEF reader: its RTF or HTML body and its
  attachments take the file's place.
- S/MIME (RFC 8551): a `multipart/signed` message and an opaque `application/pkcs7-mime` signed one (unwrapped with
  Egap.Pdf's CMS reader) show their content, and so do MSG items of class `IPM.Note.SMIME.*`; `EmailMessage.Signatures`
  (`EmailSignature`) names the signers, unchecked. Encrypted content is left out with a
  `ConversionWarningKind.EncryptedContentDropped` warning and `EmailMessage.IsEncrypted`; nothing is decrypted. In a gate
  against classic Outlook on two signed and two TNEF messages, header rows and body text matched in all four.
- With the invariant culture, as in the egap tool, the Sent date is written in US English as Outlook writes it; pages have
  half-inch margins, as Outlook's memo style.
- Fuzz targets (`eml`, `msg`, `lzfu`, `tnef`, `smime`) and benchmarks (`EmailBenchmarks`, `MsgBenchmarks`,
  `AttachmentBenchmarks`).

## Egap.Documents.Markdown 2.4.0 (unreleased)

- `MarkdownFormat.Parse` and `Load` have overloads that take a `CancellationToken`, checked before each block.
- Behaviour change: Markdown now includes the text in text boxes, by default as plain blocks right after the paragraph
  that holds the text box, with a `LayoutApproximated` warning. `MarkdownSaveOptions.TextBoxes` chooses:
  `MarkdownTextBoxes.Paragraphs` (the default), `Quote` (each text box as a block quote) or `Omit`, which restores the
  old output (text boxes left out with a `DrawingDropped` warning). Text boxes inside text boxes follow the same rule;
  text boxes in table cells go into the cell.
- A block quote right after another block quote is written as a quote of its own instead of joining the one before.
- Image links to PDF files read as PDF pictures of the page's own size, which a PDF export draws as vectors. A `#page=N`
  fragment picks the page, and `ImageResolver` gets the link without it.
- Documents read from Markdown lay justified lines out as their HTML rendering does: the line before a hard line break
  stays at the start.
- Documents read from Markdown set `WordCompatibility.ShrinkJustifiedSpaces` off, as their HTML rendering only stretches
  justified lines.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.

## Egap.Spreadsheets 2.4.0 (unreleased)

- `Workbook.FromPdf` puts a PDF's pages on sheets with all their text, not only their tables: a sheet per page named
  `Page 1`, `Page 2` and so on, every page on one sheet with a table carried over pages joined, or a sheet per table as
  `FromTables` makes them (`PdfToWorkbookOptions.Layout`). Columns come from the tables' columns and from where lines of
  text start, rows from the lines, and their widths and heights from the page; spanned table cells are merged. Cells keep
  the font, size, bold, italic, colour and alignment of their text, links carry over, and a running header and footer
  become the sheet's header and footer. Numbers, percentages, dates, times and amounts of money, with negatives in
  brackets or with a minus after them, become values with a number format that shows them as written; the separators and
  the order of day and month are guessed from the document unless `Culture`, `DecimalSeparator` or `ThousandsSeparator`
  say. `Pages` chooses the pages. It reads a `PdfDocument`, a path or a stream.
- `Workbook.FromPdf` keeps the page's look: table rules and lines between cells become cell borders as wide, dashed or
  dotted and coloured as drawn (two thin rules close together a double border), shaded boxes fill the cells they cover,
  and pictures and drawn figures go over the cells at their place and size, a stored JPEG as it is and anything drawn at
  `PdfToWorkbookOptions.FigureResolution`. A scanned page becomes a picture, reported through `OnWarning`;
  `Workbook.FromPdfAsync` with `PdfToWorkbookOptions.OcrEngine` reads its words into cells instead. Columns that no cell
  starts in are left out.
- A sheet from `Workbook.FromPdf` prints as its page stood: on the page's paper and in its orientation, with margins to
  where its text starts and its header and footer stood, and a sheet of one page scaled down only when it would not fit
  on one printed page.
- `Workbook.FromPdf` reads more of a printed sheet as values: thousands grouped with no-break spaces, dates with month
  names (in the document's culture or English) and with a time, numbers with leading zeros (shown with them), and a dash
  among numbers as zero shown as the dash; decimals keep the places they were written with. Tables boxed side by side
  share their rows, a single box around text is text, and a ruled grid keeps its narrow columns apart when the page was
  shrunk to fit. Text the layout leaves out of the page's content, such as OCR text over a scan cut into strips or text
  marked as an artifact over a picture, goes into cells as well. A table cell's text keeps its place in the cell's height
  (top, middle or bottom), and shading marked as an artifact, as Excel's own PDFs mark it, fills the cells.
- A sheet from `Workbook.FromPdf` prints closer to its page: columns are as wide and rows as high on Excel's printout as
  on the page, the running header and footer keep their font and size, empty rows of a ruled grid stay, a note printed
  beside a table's rows is kept, a table found from its text alone takes each cell's alignment from the rules drawn
  round it and a heading over several of its columns spans the columns between its rules, a row starts at its rules
  rather than at its text, a title over such a table starts where it was written, and words past the page's edge,
  clipped off it, are left out.
- `PageSetup.Header` and `Footer` and a hyperlink's web address leave out the control characters
  XML cannot hold, so a workbook given one saves and opens again instead of failing to save.
- PDF export: `SheetPdfOptions.Pages` writes only the printed pages a `PdfPageRange` chooses, with page labels giving
  each its place in the whole print, and `SheetPdfOptions.Stamps` draws `PdfStamp`s on the new PDF, as the document
  export does. The defaults write the same file as before. `SheetPdfOptions.OnWarning` hears of what the export writes
  differently from what was asked: in PDF/A-1 a see-through stamp is drawn opaque, reported as a `ConversionWarning` of
  the new kind `StampDrawnOpaque`.
- `SheetPdfOptions.Optimize` makes the PDF smaller with a `PdfOptimizeOptions` preset as a document's export does, each
  picture written once at the size its largest placement needs. `Workbook.ToPdf` and `Worksheet.ToPdf` return the PDF
  open, with the report in `LastOptimizeReport`.
- Built on Egami 1.6.0-preview.1.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.
- Printing a sheet with numbers too wide for their columns is faster and uses less memory; the output is unchanged.

## Egap.Pdf 2.4.0 (unreleased)

- Pictures stored with a palette (PNG, GIF, BMP, TIFF, TGA, ICO, CUR and PSD) are drawn over `/Indexed` with their own
  indices at 1, 2, 4 or 8 bits, instead of as RGB, which makes the file smaller. Only the colours the picture uses are written;
  black and white and gray ramps become 1 to 8 bit DeviceGray, and transparency becomes a soft mask (entries that
  differ only in alpha share one colour).
  `Optimize` does the same for such pictures it keeps whole.
- A picture of RGB or gray pixels with at most 16 colours (alpha counted) is drawn over `/Indexed` at 1, 2 or 4 bits where
  that repays the table (a picture of fewer than 1,024 pixels stays as it was), instead of as 8-bit RGB. `Optimize` (and the export options' `Optimize`) rewrites an existing 8-bit
  RGB image of up to 256 colours, or gray image of up to 16 levels, the same way when that saves the usual minimum, with every
  pixel kept.
- A palette PNG without transparency that is not interlaced and has row filters goes into the file with its pixel
  data as stored, behind the PNG predictors (deflated again where that is smaller), after one read that checks the zlib header,
  the checksum and the rows; a damaged PNG is decoded and written the usual way.
- Drawing to a `PdfCanvas` allocates less: a draw call made no longer builds a closure that is only needed for the
  fallbacks, the page content buffer comes from the array pool, and a glyph run's text is recorded without maps and
  arrays. The files written are the same.
- `Optimize` writes black and white images as JBIG2 (`/JBIG2Decode`) where that is smaller than CCITT G4, images
  already in G4 included; so do the export options' `Optimize` and `OptimizeAsDrawn`. A file that claims PDF/A keeps G4,
  and `PdfOptimizeOptions.UseJbig2 = false` turns JBIG2 off.
- Fixed: `Optimize` turned white into black in an 8-bit Indexed image of black and white whose indices are 0 and 255, by
  writing it as 1-bit; such an image is now left as it is.
- `PdfDocument.FromDjVu` refuses a book with no page with Egami's `UnsupportedFormatException`, as a damaged file, not
  with an `ArgumentException` about the page range.
- DjVu to PDF, second part (needs Egami 1.7.0): the text mask is written as JBIG2 (`/JBIG2Decode`) from the book's own
  JB2 shapes, so each shape is one symbol; a book's shared shape dictionary is written once as `/JBIG2Globals` and shared by
  its pages, and an MMR mask becomes a generic region. A JPEG or JPEG 2000 background the book stores is passed
  through as it is when the page's gamma is 2.2 (a foreground is still drawn from its pixels). The pages' links become link annotations (web and mail addresses
  and links to converted pages), the bookmarks the outline and the page titles page labels; `PdfDjVuOptions.Links` and
  `Outline` turn these off. `PdfDjVuMaskCoding.Jbig2` names the new coding, which `Auto` now picks; `Ccitt` still writes
  CCITT G4 stencils.
- PDF streams are compressed with Egami's own Deflate encoder (a port of libdeflate, from Egami 1.7.0) instead of .NET's
  zlib: content streams, object and cross-reference streams, images, and the PostScript `FlateEncode` filter. Streams are
  about 0.2% smaller at the default level and the same speed or faster; the optimizer's smallest setting (level 9) is
  about half a percent smaller and over twice as fast as before. `FlateEncode`'s `Effort` 0 to 9 is now the Deflate level
  itself. Decoding still uses .NET's zlib.
- PostScript and EPS to PDF, first part: `PdfDocument.FromPostScript` (a path, a stream or bytes, with
  `PdfPostScriptOptions`) runs a PostScript program in Egap's own interpreter (PostScript Language Reference, third
  edition) and makes a PDF page of each page it shows. Paths, fills, strokes, clips and `strokepath` stay vectors; colours
  keep their spaces (gray, RGB, CMYK, CIE-based as Lab, Indexed, Separation and DeviceN with their tint transforms as PDF
  functions) and overprint. Page sizes come from `setpagedevice` or the `%%BoundingBox` comments; an EPS file is one page
  the size of its box, and DOS EPS files with a preview work too. Marks left without `showpage` at the end make a last page,
  unless they are only white paint that clears a sheet after the last one. The program reaches no file or network, and
  `MaxSteps` and `MaxMemory` stop one that loops or eats memory; a program that stops part way keeps its finished pages,
  with a `PostScriptError` or `PostScriptLimitReached` warning. Transfer functions are applied to the
  colours, images and shadings; halftones, which a PDF has no place for, are left out with a `PostScriptFeatureIgnored`
  warning. `setpagedevice` follows chapter 6 of the Reference: `Install`, `BeginPage`, `EndPage` (several pages to a sheet),
  `Orientation`, `PageOffset` and `Policies`, and the device comes back with `grestore` and `restore`. The names older jobs
  use in `statusdict` (paper trays, duplex, `setpageparams` and the like) work. `PostScriptInfo.Read` reads a file's
  page count, bounding box, title, creator and language level from its comments without running it.
- PostScript and EPS to PDF, fonts and text: text stays text, with ToUnicode from glyph names or the CIDFont's character
  collection. Type 1 fonts (hexadecimal or binary `eexec`, any `lenIV`, seac accents, flex and hint replacement), CFF
  fonts (`StartData`), Type 42 fonts and CIDFonts (CIDFontType 0, 1 and 2, and CFF-based) are embedded, TrueType fonts
  whose glyphs a job adds as it goes (`GlyphDirectory`, as Windows' PostScript driver sends them) among them, and a font that
  only gains glyphs is embedded once; Type 3 fonts become
  PDF Type 3 fonts, their glyphs cached without colour or not as `setcachedevice` or `setcharwidth` say. Composite fonts
  (every FMapType, nested, `composefont` with predefined CMaps or the program's own, rearranged fonts),
  vertical writing, the whole `show` family,
  `stringwidth`, `glyphshow`, `charpath` and the font operators and dictionaries work as the PostScript Language
  Reference says. Fonts derived from others keep their glyphs when a program replaces the encoding, copies `CharStrings`
  to add, rename or remove glyphs, or gives a glyph as a procedure, as Acrobat does to add the euro to the standard fonts.
  Fonts whose glyphs have numbers for names, as Windows' printer drivers write them (`G41`, `c65`, `g36`), give searchable text
  when the numbers are character codes or Windows' glyph indexes, and the `GlyphNames2Unicode` map of those drivers is used.
  `PdfPostScriptOptions.FontResolver` finds fonts the program uses but does not include; Times,
  Helvetica, Courier, Symbol and ZapfDingbats are drawn with bundled substitutes that keep their widths, the other standard
  PostScript fonts with the bundled font's own widths, and other missing fonts the same way with a
  `PostScriptFontSubstituted` warning. Charstring runs and font parsing count against
  `MaxSteps` and `MaxMemory`, so a hostile font stops instead of hanging.
- PostScript and EPS to PDF, images, patterns and shadings: `image`, `imagemask` and `colorimage` in all their forms, with
  data from procedures, strings or files, 1 to 16 bits a component, `Decode` arrays, several data sources, explicit masks
  and colour-key masks; tiling patterns (coloured and uncoloured), shading patterns, `shfill` with the seven shading types
  and the three function types of PostScript, and forms (`execform`). Every filter of the PostScript Language Reference
  works both ways, decoding and encoding (ASCIIHex, ASCII85, LZW, Flate with predictors, run length, CCITT fax, DCT,
  `SubFileDecode`, `ReusableStreamDecode`, `NullEncode`), so files whose whole program is compressed, as `ps2write` makes
  them, convert too. A JPEG is passed through as it is. Binary tokens and binary object sequences, encoded user paths,
  bitmap CIDFonts (type 4), user objects, `startjob` and `exitserver` are read as well. Image sizes, filter chains and
  meshes are checked against `MaxMemory` before anything is allocated.
- Text drawn after a glyph that stood for other text keeps its ToUnicode mapping: the rest of the run was left out of the
  map and given only ActualText, which some extractors (Ghostscript's `txtwrite`) ignore, so Arial text after an empty
  line came out as glyph numbers. A glyph first drawn for a zero-width character (often the space) now maps to the real
  text drawn with it.
- A small image tile drawn with nearest sampling (a pattern fill or a picture tile) is written with exact spacing
  (`/TilingType 2`), as Office writes its tiles, so viewers no longer round each tile to whole device pixels and let the
  tiles drift across the page.
- Geospatial PDF: `PdfDocument.FromImages` keeps a GeoTIFF's coordinates. Each map page gets a geospatial viewport (ISO
  32000-2 section 12.10, a page `/VP` entry with a GEO measure dictionary) over its image, so Acrobat's geolocation tool,
  QGIS and GDAL show latitude and longitude under the cursor; `PdfImagePageOptions.KeepGeoReference = false` leaves it
  out. `PdfPage.GeoViewports` lists, adds and removes viewports, so a map drawn anywhere on a page can be registered too.
  The viewport names the coordinate reference system by its EPSG code and, for WGS 84, Web Mercator and the WGS 84 and
  ETRS89 UTM zones, its WKT; other systems take a converter to latitude and longitude, and without one the map is placed
  without coordinates and a `GeoReferenceNotKept` warning says why. Below PDF 2.0 the catalog declares Adobe's extension
  level 3, and PDF/A-2 and PDF/A-3 output stays valid. A map page larger than 200 inches, the most Acrobat opens, is made
  smaller with a `PageSizeReduced` warning.
- `PdfGeoViewportCollection.Add(PdfMatrix, ...)` registers a map drawn through any transform, turned, mirrored or sheared;
  a turned map's viewport `/Bounds` are its corners.
- Geospatial PDF reading: `PdfGeoViewport.PageToLatLong` and `LatLongToPage` convert between page positions and latitude
  and longitude for maps from Egap, GDAL, Acrobat and other map tools. They read the coordinate reference system by EPSG
  code or from the WKT's authority, the default `/Bounds`, a missing `/LPTS`, and a display system (`/DCS`), which is
  ignored; a system Egap does not convert is fitted in latitude and longitude (`UsesProjection` is false).
  `PdfGeoViewport.ToGeoReference` and `PdfPage.Render` give a render of a page with one map an Egami `GeoReference`, with
  the page's rotation, crop box and the render's region taken into account, so `RenderPagesToFiles` to `.tif` writes a
  GeoTIFF; `PdfRenderOptions.KeepGeoReference = false` leaves it out. `PdfPage.GetImageGeoViewports` reads an image's own
  GEO measure. Pages imported from another document keep their viewports and declare Adobe's extension level 3.
- `PdfDocument.FromDjVu` makes a PDF of a DjVu book (a single page, a bundled book, or an indirect one from its index's
  path), from a file, stream or bytes. Each page keeps its size, resolution and rotation and stays in layers: the
  background as a JPEG at the resolution the book stores it at (left out when white, a filled rectangle when one colour),
  the text mask as a CCITT G4 stencil in its colour (a stencil per colour for a foreground of a few, an indexed image
  through the mask for a palette of many, a small JPEG through the mask for a continuous one), and photo pages as one
  JPEG. The book's hidden text becomes invisible text, one positioned line per text object, and its title, author and
  other metadata go into the document information and XMP. `PdfDjVuOptions` sets the JPEG quality, the pages, whether
  the text comes along, and the mask coding. Egap.Pdf now references Egami.Formats.Extended.
- `PdfCanvas` writes a small image paint drawn with nearest sampling (a pattern tile of up to 16 pixels) four times
  larger and marked not to interpolate, so viewers show its pixels sharp instead of smoothing them.
- `PdfPageWriter` writes a PDF a page at a time through Egami's `PageWriter`: one PDF page per page begun, of its size, drawn
  through `PdfCanvas` in units of 1/resolution inch, so shapes stay vectors and text stays selectable text in embedded
  subsets. It writes to a stream or a file when it closes (an aborted writer writes nothing), or adds the pages to an open
  `PdfDocument`. `PdfPageWriterOptions` sets the title, author, canvas and save options. Named as a printer with
  Egami.SystemDrawing, it prints System.Drawing code to PDF; the text guide has the recipe.
- Egami 1.6.0.
- `PdfPage.ToFormXObject(target, box)` makes a form XObject that shows the page's trim, bleed, art or media box instead of
  its crop box. `ToFormXObject(target, box, drawFormFields: false)` leaves the form fields' appearances out.
- `PdfDocument.AddPlacedAnnotations` brings the form fields and links of pages drawn on this document's pages along, moved
  by each `PdfPagePlacement`'s matrix. Fields join the document's form as imported pages' do; a top-level field whose name
  is taken is renamed, each renaming in the `PdfPlacedAnnotationsResult`. A link to another page leads to where that page
  is placed first.

- Form data: `PdfFormData` reads and writes field values as FDF (ISO 32000-2, 12.7.8), XFDF (ISO 19444-1), Acrobat's XML
  form data and its tab-delimited text, the format found from the bytes when reading, without a PDF. Nested names become
  fully qualified ones, list boxes keep several values and rich text is read as plain text; tab-delimited text keeps
  every record. FDF JavaScript, page templates and embedded FDF files are skipped with a `FormDataIgnored` warning.
- `PdfForm.ImportData` fills fields from form data, bytes or a stream through the typed setters, redrawing the widgets,
  and returns a `PdfFormImportResult`: the names filled, those the form does not have (skipped), the read-only fields
  (set unless `PdfFormImportOptions.SkipReadOnly`) and the values a field could not take. `PdfForm.ExportData` gives the
  values of all fields, or of those named, as `PdfFormData` or written to a stream, with the PDF's file name in FDF and
  XFDF.
- Comments in form data: `PdfFormData.Comments` reads and writes FDF's `/Annots` (ISO 32000-2, 12.7.8.3) and XFDF's
  `<annots>` (ISO 19444-1) as `PdfFormComment`s: a markup annotation (note, free text, line, square, circle, polygon,
  polyline, text markup, caret, stamp, ink or redaction) with its page index, popup and the comment it replies to.
  `PdfDocument.ExportComments` takes them out of pages, and `PdfDocument.ImportComments` adds them, drawing appearances
  where Egap draws the subtype, keeping replies with their parents, and returning a `PdfCommentImportResult` with those
  added, those already there by name and those for pages the document lacks. Appearance streams, file attachments and
  other annotations are not carried; the last two leave a `FormDataIgnored` warning when read.

- `PdfDocument.OptimizeAsDrawn` and `FinishOptimize`: optimize a new document as it is drawn. Images drawn on its pages in
  between are encoded once, at the size their largest placement needs, by `Optimize`'s rules; then the other passes run.
  `PdfDocument.OptimizingAsDrawn` and `PdfCanvas.OptimizingAsDrawn` tell a drawer it is on, and a save finishes it.
  Egap.Documents' and Egap.Spreadsheets' `Optimize` export options use it.
- `PdfDocument.LastOptimizeReport`: the report of the last `Optimize` or `FinishOptimize`.
- `PdfStamp.Tile`: the gaps between copies of a stamp repeated in a grid over each shown page, through the place the anchor
  and offset give one stamp. Copies are turned about their own centres, those wholly off the page are left out, the stamp
  is written once per page as a form XObject, and `RemoveStamps` removes the whole grid. Null keeps one stamp.
- `PdfCanvas`: a glyph run that carries its whole paragraph's text, as a laid-out line's runs do, writes only its own part
  of it to ToUnicode and ActualText, so text extracted from the PDF no longer repeats the rest of the paragraph after each
  line.
- `FindText`, redaction and text replacement with `WholeWord` find whole Thai, Lao, Khmer and Myanmar words inside a run
  of letters with no spaces, at the word boundaries of Egami's dictionaries.
- `PdfCanvas` keeps its own copy of an image drawn inside a layer it draws as an image (a blur, shadow or other filter), so
  an image the caller disposes after the call, as Egami's bevels do, no longer fails when the layer ends.
- Embedded Type 1 fonts whose encoding is written without a space before the glyph names (`dup 32/space put`) or with radix
  numbers (`8#40`) keep that encoding; before, they fell back to StandardEncoding, so accented letters and symbols could
  show or extract as the wrong characters. Type 4 functions may have comments and radix numbers, as the PDF specification
  allows; before, such a function was an error.
- A tiling pattern with an `/XStep` or `/YStep` near zero no longer uses memory until none is left when its page is drawn.
  Steps so small that thousands of cells overlap are drawn with at most 4,096 copies of the cell in a tile, which run
  together as all of them would, with a `MalformedContent` warning; before, such a pattern showed only a part of its cell.
  Steps too large for a number to hold paint nothing, with the same warning, rather than fail the page.
- CMaps, the clear text of Type 1 fonts and Type 4 functions are read by the scanner that also reads PostScript files, in
  place of three readers of their own.
- Built on Egami 1.6.0-preview.1 and Egami.Barcodes 1.1.0-preview.1.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.
- Portfolios: `PdfDocument.Portfolio` reads and writes the catalog's `/Collection` (ISO 32000-2, 12.3.5). `Create` makes
  one, with the document's pages as the cover and the file list opened in viewers without portfolio support; `View`
  (details, tile, hidden; a custom view is read only), schema `Fields` with `AddField` (text, date, number, file name,
  description, size and dates; order, visible, editable), `Sort`, `InitialFile`, PDF 2.0 folders (`AddFolder`,
  `AddFile` into a folder, `FolderOf`, `FilesIn`), each file's values (`GetValue`, `SetValue`), and `Remove` to turn it
  back into plain attachments. A custom navigator is kept as it is.

## Egap.Preview 2.4.0 (unreleased)

- Built on Egami 1.6.0-preview.1.
- The package carries `AGENTS.md`, a guide for AI coding assistants with the package's own names, entry points,
  samples and common mistakes. The docs site publishes the same guides under `agents/`, and `llms.txt`, a list of every
  page for AI assistants.

## Egap.Cli 2.3.0 (2026-11-23)

- `compare` compares documents: two files of any format egap reads, also of two different formats, become one document
  with the differences as tracked changes. `--output` writes it as DOCX, RTF or ODT, and `--redline` writes it with the
  changes marked as PDF, HTML, EPUB or Markdown. The library's options are flags: `--granularity`, `--base`, `--author`
  and `--no-formatting`, `--no-case`, `--no-whitespace`, `--no-moves`, `--no-headers`, `--no-notes`, `--no-textboxes`,
  `--no-fields`, `--no-comments`. `--json` writes the changes, their counts and the warnings with the new schema
  `docs/schemas/egap-document-compare-1.json`. Two PDFs are still compared page by page unless `--as-documents` is given;
  a PDF beside another format is read as a document. The MCP tool `compare` takes the same arguments.
- `convert --revisions final|markup|original` writes a document's tracked changes accepted, marked or rejected: PDF, HTML
  and Markdown show the markup coloured, and DOCX, RTF and ODT keep the changes for markup.
- Workbooks: `convert` reads XLSX, XLSM, XLTX, XLTM, CSV and TSV, and writes them as PDF (Excel's page setup decides the
  pages), images (one per page, `--dpi`), HTML, Markdown, or CSV per visible sheet. It also writes XLSX, from a workbook or
  from the tables of a document or PDF. `calc` calculates every formula and saves the results, warning of circular
  references and of cells that show errors. `info` lists a workbook's sheets, sizes and formula errors. `cells` reads a
  range as tab-separated text or JSON (schema `docs/schemas/egap-cells-1.json`), also as the MCP tool `cells`, which is
  read-only.
- `convert` and `merge-data` print the layout's warnings, such as a floating table in a table cell laid out in the text,
  when they write PDF.
- `convert --set key=value` reaches every writer, not only PDF: HTML (`embed-images`, `page-setup`), Markdown (`images`,
  `images-folder`, `figure-dpi`, `svg-figures`, `min-image-size`, `background-images`, `html-figures`, `front-matter`)
  and text (`headers-footers`, `notes`, `newline`). PDF adds `resolved-comments` and `strict`. A setting the format
  written does not take is now a usage error; before, PDF settings were ignored for other formats.
- `convert` to Markdown writes images to a folder named after the output (`report.images` for `report.md`), not after
  the temporary file it writes first.
- `convert --password` (and `--password-env`, `--password-file`) opens encrypted DOCX inputs as well as PDF, also to
  PDF, and `convert --save-password` encrypts a DOCX output. A document's editing restriction comes through.
- `convert` reads and writes RTF: `.rtf` to PDF, DOCX, HTML, Markdown or text, any of those (and PDF) to `.rtf`, and
  `--to rtf`. RTF takes `--set unknown-groups=false` to leave out the unknown `\*` groups an RTF input kept.
- `convert` writes OpenDocument Text: `.odt`, `.ott`, `.fodt` and `.fott`, from any input it reads. ODT takes
  `--set version=1.2|1.3|1.4`, `--set encryption=aes-cbc|aes-gcm` and `--set unknown-markup=false`, and
  `--save-password` encrypts an ODT or OTT output.
- `sign --cert` with a PFX or P12 file works on macOS; before, it failed there because macOS cannot hold the key in
  memory only.
- Built on System.CommandLine 2.0.14 and Egami.Cli.Host 1.4.0.

## Egap.Documents 2.3.0 (2026-11-23)

- Built on Egami 1.5.0 and Egami.Fonts.Substitutes 1.1.0, whose fonts read the OpenType MATH table that
  equations are set with, and on Egami.Metafiles 1.0.2 and Egami.Barcodes 1.0.1.
- Equations lay out and draw as Word sets them, on pages, in images and in PDFs, where before they showed the picture
  saved with them, if any. Word (`m:oMath`, `m:oMathPara`) and RTF (`\mmath`) equations are set with the OpenType
  MATH table of Cambria Math or, where it is missing, the bundled STIX Two Math: fractions, scripts, radicals, n-ary
  operators, delimiters, accents, bars, boxes, borders, group characters, limits, matrices, equation arrays and phantoms.
  Display equations sit on lines of their own, justified as the document's math settings say.
- A display equation wider than its line breaks at its operators, as the document's math settings say (`m:brkBin`,
  `m:brkBinSub`, `m:wrapIndent`, `m:wrapRight`), and at manual breaks (`m:brk`, with `m:alnAt`).
- An equation's `Island.Text` is its linear form (UnicodeMath, such as `(a+b)/2`), so text output, search and Markdown
  show it; before, a Word equation's text was its runs run together.
- Tagged PDFs tag each equation as a `Formula` with its linear form as alternate text and its MathML as an associated
  file (PDF/UA-2).
- OpenDocument formulas are read from their MathML, in the package or inline in a flat file, and lay out, draw and tag
  as Word equations do, with their linear form as text; before, they showed the picture saved with them.
- `DocumentCompare.Run` compares two documents and returns the revised one with the differences as tracked changes, in
  the new `Egap.Documents.Comparing` namespace: words and characters within paragraphs (UAX #29 word boundaries, with
  fields, pictures and other inline objects as single tokens), paragraphs added, removed, split and joined, tables row
  by row (rows added and removed as tracked rows, edited cells word by word, nested tables in turn; a table with no row
  in common is replaced whole), content controls and flex and grid items, and formatting: the same text with another
  look, or a paragraph with another style or paragraph formatting, becomes a format change (`CompareChangeKind.Formatted`)
  that keeps the old formatting. `DocumentComparison` lists each change, which accepts or rejects on its own, with word
  counts and warnings; `DocumentCompareOptions` sets granularity, case and whitespace folding, author, date, which
  document is the base and what happens to revisions already in the inputs.
- Document compare also covers the stories beside the main text: headers and footers, each compared with the one of the
  same kind in the same section; footnote and endnote text, compared as a story of its own when both documents have the
  note (a note in one only is inserted or deleted whole); text box text, while a shape whose kind or size changed is
  deleted and inserted; and fields, one token each, compared by code and result or by result only. The result gets the
  revised document's comments, matched by the text they anchor: one only in the original is removed and one only in the
  revised document is added at the same text, never as a tracked change. `DocumentCompareOptions` turns each off with
  `HeadersFooters`, `Notes`, `Comments`, `TextBoxes` and `Fields`.
- Document compare finds moved paragraphs: a run of deleted paragraphs with at least six words that is inserted again
  elsewhere becomes a move (`CompareChangeKind.Moved`, one change for both ends). Its source and destination revisions
  share the new `Revision.MoveName`; `DocumentCompareOptions.Moves` turns it off.
- Document compare marks a paragraph split in two or more, or paragraphs joined into one, as Word does: the words are
  compared as one text and only the paragraph marks between the pieces change (inserted for a split, deleted for a
  join), up to four pieces, with the word changes kept inside. Before, one piece was compared with the paragraph and the
  others were inserted or deleted whole. Pieces on either side of a table are not taken as one.
- Document compare finds moved sentences too: a run of at least six words deleted and inserted again, the same, inside
  a paragraph or in another one, becomes a move with shared move names, as moved paragraphs do.
- Document compare tracks the text of a footnote or endnote inserted or deleted with its reference, as Word does, so
  rejecting or accepting the reference takes the note's text with it.
- Document compare reads a full stop between two letters with no space after it (`one.This`) as the end of a word, as
  Word does; numbers such as `3.5` keep their stop.
- When the inputs of a comparison come from different formats, a field that shows one word, such as a table of
  contents page number that the other format kept as text, equals that word: only the field's frame is tracked.
- When the two documents have different sections, document compare tracks a section break only in one of them as a
  paragraph mark, as Word does, so accepting or rejecting all changes gives each document's sections back. Accepting a
  deleted paragraph mark that ends a section now joins the section to the next one.
- DOCX writes a move inside named move ranges (`w:moveFromRangeStart` and `w:moveToRangeStart`), so Word pairs its two
  ends, and reads the range names back into `Revision.MoveName`; before, moves were written without ranges and the names
  read were dropped.
- `Document.SourceFormat` says which format `Document.Load` read a document from. When the two inputs of a comparison
  come from different formats, formatting is not compared and the warning `FormattingNotCompared` says so;
  `DocumentCompareOptions.Formatting` turns formatting comparison on or off whatever the formats.
- `DocumentCompareStatistics` counts moved words (`MovedWords`) and format changes (`FormattingChanges`).
- New guide: [Comparing documents](docs/articles/guides/comparing-documents.md).
- `FormatRevision` has `StyleChanged` and `OldStyle`, so a format change can also change a run's character style or a
  paragraph's style, and rejecting it puts the old style back. DOCX files keep the old style in `w:rPrChange` and
  `w:pPrChange`, read and written; before, the reader dropped it and the writer wrote none.
- Accepting or rejecting all changes now removes a deleted paragraph that is the last in its story, and a table whose
  last row is removed; before, an empty paragraph or an empty table was left behind.
- A copy of a whole document (`Document.Clone`) keeps the list of a paragraph format change's old formatting in the
  copy, so rejecting the change there puts the paragraph back in its list; before, the old formatting pointed at a list
  of the original document.
- A copy of a whole document (`Document.Clone`) keeps the edit counts of the original, so saving to DOCX after editing
  the copy writes those edits; before, the copy could write some edited paragraphs as they were read.
- Tracked changes can print as a redline: `RevisionView` on `LayoutOptions` and `PdfExportOptions` lays a document out
  as if its changes were accepted (`Final`, the default), marked up (`Markup`: inserted text underlined and deleted text
  struck through in their authors' colours, changed formatting with a dotted underline, change bars in the outside margin,
  deleted paragraphs and rows keeping their space) or as if they were rejected (`Original`). A `Final` layout of a
  document with changes warns `LayoutWarningKind.ChangesAccepted` once.
- Text that differs from the text before it in the line only in colour, underline, strike-through or shading is drawn in
  its own style; before, it took the style of the text it shared a shaped run with, so a red word in a black line printed
  black.
- A comparison result saves to RTF and ODT with its tracked changes, and reads back to the same changes: accepting all
  of them gives the revised document and rejecting all gives the original, as with DOCX.
  - Neither format has tracked moves, so RTF and ODT write a move as a deletion and an insertion, with the new warning
    `ConversionWarningKind.MovesSplit`.
  - ODT writes tracked format changes with their new formatting only, as before, and now says so with a
    `ChangesAccepted` warning: OpenDocument records no old formatting to restore.
  - Inserted and deleted table rows: RTF marks the row's end, as Word does; ODT marks the row as LibreOffice does
    (`loext:text-changes-only="false"`) and tracks its cells' text. Both readers take these back as row changes.
    LibreOffice shows such an ODT row as an inserted or deleted row.
  - ODT now holds a change to the last paragraph mark of a story, a deleted paragraph before a table, and a deleted page
    or column break; before, these were left out, so rejecting or accepting left an extra or missing paragraph.
  - RTF writes the change of a field, hyperlink, shape or text box around the whole of it, and a tracked paragraph
    mark's change in a group with the mark. Before, a deleted hyperlink stayed when its text was rejected, and
    LibreOffice took the paragraphs after a deleted paragraph mark as deleted too. Text inside a tracked field or
    hyperlink that is not itself changed is written with `\deleted0` or `\revised0`, so it no longer takes
    the field's change.
  - ODT writes a field whose start and end alone are tracked with its result kept in both views.
  - ODT writes a table of contents whose entries changed as an index with the changes inside it, as LibreOffice does,
    so it keeps its code through the file. One whose own code or edges changed is written as its text, with a
    `FieldsFlattened` warning, as an OpenDocument index holds its settings, not its code. A deleted hyperlink is now a
    link inside the deletion; before, a paragraph end deleted with it was lost on reject.
  - ODT warns `ChangesAccepted` when it writes a tracked section break as a plain one: OpenDocument, and LibreOffice,
    track no section breaks.
- Document compare pairs a paragraph with its edited copy across a paragraph moved in between, and takes short
  paragraphs joined with a word or two deleted as a join, as Word does.
- When the inputs of a comparison come from different formats, a hyperlink compares by its address, anchor and text,
  without white space around the text; drawings compare by kind (equations, charts, SmartArt and ink each their own,
  other drawings as one), and white space between words compares as one space.
- RTF reads a `HYPERLINK` field as a `Hyperlink`, as DOCX and ODT do, and a `SYMBOL` field as its character. Text in a
  symbol font (charset 2), such as Wingdings, reads at its private-use place (U+F020 to U+F0FF), as DOCX keeps it.
  Behaviour change: before, these were fields and plain letters. An RTF shape group or OLE object's `Island.Text` is now
  empty, as in the other formats; before, it held the shape's name or the object's class.
- HTML reads text hidden with `display: none` inside a line as hidden text, and a paragraph holding only `&nbsp;` as an
  empty paragraph. Behaviour change: before, the text was left out and the paragraph held a no-break space.
- Rejecting an inserted last paragraph that holds only bookmarks or range ends besides its text now removes it, and
  moves the bookmarks to the paragraph before; before, the paragraph stayed.
- DOCX fixes found by the document compare Word gate, where Word called 9 of 114 compare results corrupt:
  - A tracked hyperlink or inline content control is written with the change inside it (`w:hyperlink` holding
    `w:del` or `w:ins` round its runs), as Word does, and a deleted note's own mark as `w:delText`. Before, the change
    was written round the hyperlink, with `w:t` inside. The reader gives a hyperlink or content control wholly inside
    one change that change, so accepting or rejecting it removes the hyperlink, not only its text.
  - Kept markup from another DOCX, such as a VML group a compare or `Document.Import` brought over, gets copies of the
    parts it points at, such as its images. Before, it kept the other file's relationship ids, which named other parts
    of the file it was saved to.
- Layout hyphenates words automatically where the document asks for it (`DocumentSettings.AutoHyphenation`), as Word
  does: with its limit of lines in a row, its hyphenation zone (Word's 18 points by default, applied to justified lines
  too) and its capitals setting, and not in paragraphs with `SuppressAutoHyphens`. As Word does, at least three letters
  go to the next line, whatever a language's patterns allow. Each run's language picks the
  dictionary from the new `LayoutOptions.Hyphenation`, Egami.Fonts' built-in patterns by default; text in a language
  without one is not hyphenated, and a `LayoutWarningKind.HyphenationDictionaryMissing` warning names each such
  language once. In PDFs an automatic hyphen is marked as a soft hyphen (`/ActualText`), so extracted text reads the
  word whole.
- `ParagraphFormat` has the hyphenation and line filling settings CSS gives a paragraph and Word does not:
  `HyphenCharacter` (drawn where a line ends at a hyphenation point; a hyphen-minus when not set),
  `HyphenationMinWordLength`, `HyphenationMinBefore` and `HyphenationMinAfter` (the shortest word hyphenated and the
  fewest letters before and after a hyphen), and `LineFill`, which overrides `LayoutOptions.LineFill` for the
  paragraph. HTML reads and writes them; the other formats keep them only in the model.
- `LayoutOptions.LineFill` chooses how lines are filled: `Greedy`, the default and Word's way, or `Optimal`, the breaks
  that suit the whole paragraph best (Knuth and Plass), for more even spacing.

- API changes since 2.3.0-preview.1, made before the API is frozen:
  - `Document.IsEncrypted` tells whether a file needs a password, and `Document.Identify` gives an encrypted file's own
    format (`Docx`, `Doc`, `Odt`, or `Xlsx` for an encrypted workbook named so). `DocumentFormatKind.Encrypted` is gone.
  - `RevisionView` moved from `Egap.Documents.Layout` to `Egap.Documents`, since PDF, HTML, EPUB and Markdown options
    take it too.
  - `ChartSeriesCollection.Add` with values in the chart takes the values first, as the overload that reads cells
    does: `Add(values, categories, name)`.
  - `ChartSeries.QuartileMethod` is the new `ChartQuartileMethod` enum, not a string.
  - `ChartType.Unknown` is 0, so a default `ChartType` is unknown, not `Column`.
  - `Chart.Load`, `Chart.Save` and `ChartAxis.Id` are internal: a chart part is read and written with its document or
    workbook.
- `DocumentSettings` has Word's hyphenation settings: `AutoHyphenation`, `ConsecutiveHyphenLimit`, `HyphenationZone` and
  `HyphenateCapitals`. They are read from DOCX, DOC and RTF files and saved to DOCX and RTF. ODT files switch hyphenation
  on per style: the reader turns `AutoHyphenation` on when a style hyphenates, and the paragraphs of styles that do not
  hyphenate suppress it. The ODT writer puts the settings on the default paragraph style, where LibreOffice reads them.
- An optional hyphen (DOCX `w:softHyphen`, RTF `\-`, a soft hyphen in DOC, ODT or HTML) that ends a line now draws a
  hyphen, as Word, LibreOffice and browsers draw it. Before, the line broke there with no hyphen.
- Word shapes of all 187 DrawingML preset geometries, and custom geometries, draw on pages and in PDFs as Word draws them:
  the theme's fill, line and effect styles, gradient, pattern and picture fills, dashes, compound lines, arrowheads, shadows,
  glow and soft edges. Shape groups draw their shapes, pictures and nested groups. Before, a shape other than a rectangle,
  rounded rectangle, ellipse or line drew as a rectangle, and a group drew nothing. A shape changed through the model draws
  from the model, as before.
- SmartArt diagrams in DOCX files draw on pages and in PDFs from the drawing Word stores beside them: their shapes, fills,
  lines, effects and text. Before, they drew nothing. A diagram's `Island.Text` now holds its points, one per line, in the
  diagram's order, and a tagged PDF gives its figure that text as alternative text when the file gives none. A file that
  stores no drawing (Word 2007 wrote none) draws the text as a stack of blocks in the theme's accent colours, with the new
  `LayoutWarningKind.SmartArtDrawnAsList` warning.
- Shapes in shape groups and SmartArt draw their DrawingML text: insets, anchors, vertical text, the stored autofit scale,
  alignment, indents, spacing, bullets, and the runs' fonts, sizes, styles and colours.
- `Chart.Draw` draws a chart on any Egami canvas, with `ChartDrawOptions` for the theme, fonts and culture: column, bar, line,
  area, pie, doughnut, scatter, bubble, radar, stock and combined charts, laid out to the rules read from Excel. A DOCX chart
  now draws through it on pages and in PDFs, where before it showed the picture saved with it, if any. `ChartDrawOptions.Host` follows Excel's defaults or Word's;
  a Word document's pages use Word's.
- A chart property or label position its type has no place for now throws `InvalidOperationException`; before, it wrote a file
  that Excel might refuse. The charts guide lists them, and changing `ChartPlot.Grouping` takes away positions it no longer allows.
- A copy of a chart, edited and saved in the same file, has its own embedded workbook and style parts. Before, it shared them
  with the first, so editing one chart's data in Word changed both.
- A title added to a chart now says it sits beside the plot; before, Word drew it over the plot.
- A package part whose XML declaration trips .NET's XML reader now gives a `DocumentException`, as other malformed XML does,
  and no longer an `ArgumentOutOfRangeException`.
- Charts: `Egap.Documents.Charts` reads, edits, creates and saves chart parts of both kinds, `c:` (column, bar, line, area,
  pie, doughnut, scatter, bubble, radar, stock, surface and their 3D forms) and `cx:` (waterfall, histogram, Pareto, box and
  whisker, treemap, sunburst, funnel, region map), through one `Chart` class. What the model has no property for stays in
  the part. `Island.Chart` is a Word chart, also of the `cx:` kinds, and `new Island(document, chart, width, height)` adds a
  `c:` one.
- `Chart.Draw` also draws waterfall, histogram, Pareto, box and whisker, treemap, sunburst and funnel charts, 3D charts with
  Excel's projection (right-angle or turned, with perspective; bars, cones, cylinders, pyramids, lines, areas, pies and the
  data table under the plot), surfaces and pies with a second plot. A DOCX `cx:` chart reads as a chart and draws this way;
  only a region map keeps its picture. A `cx:` chart that sets no look of its own draws with the look of its style part.
- `Document.Identify` knows CSV (`DocumentFormatKind.Csv`) by its `.csv`, `.tsv` or `.tab` extension. Loading it or an Excel
  workbook now needs `SpreadsheetFormat.Register()` from Egap.Spreadsheets; without it the error names the package.
- RTF loading allocates about 7 % less, at the same speed and with the same result: the reader now sets Word's
  properties through one internal layer that the DOC and DOCX readers will share.
- The DOCX reader sets Word's properties through the same layer, with the same result on every file we test with. Values
  past Word's own limits are now held to them as in RTF: text sizes up to 1638 points, kerning from 0, at most 64 tab
  stops a paragraph and drop caps up to 10 lines.
- Word's binary DOC files (Word 97 to 2003, Word 6 and Word 95) load: `Document.Load` reads them, `Document.Identify`
  reports the new `DocumentFormatKind.Doc` (and `Encrypted` for a password-protected one), and `egap convert` takes
  them as inputs. The reader takes in text, character and paragraph formatting, styles, fonts, lists (and Word 6
  paragraph numbers), tables with nested and merged cells, sections and page setup, headers and footers, footnotes and
  endnotes, comments, fields, bookmarks, and tracked insertions and deletions; pictures in the line and floating,
  shapes Egap has a kind for, text boxes, and the members of shape groups. Other drawing shapes are left out with a
  warning, as are the headers and footers and the drawings of Word 6 and Word 95 files. Password-protected files open
  with their password (RC4, RC4 CryptoAPI and XOR obfuscation); those of Word 6 and Word 95 are refused.
- An RTF straight connector (shape type 32) reads as a line instead of an island.
- A DOCX list level whose `w:lvlRestart` is 9 no longer stops loading with an `ArgumentOutOfRangeException`.
- `Document.Identify` reports Excel workbooks (XLSX, XLSM, XLTX and XLTM) as the new `DocumentFormatKind.Xlsx`, by a
  package part under `xl/` or by the file's extension, where it said DOCX before. Loading one as a document throws a
  `NotSupportedException` that says it is a spreadsheet.

- Password-protected Word files: `DocxLoadOptions.Password` and `DocumentLoadOptions.Password` open a DOCX that Word
  encrypted with a password to open it (agile encryption from Word 2010 on, with its integrity check, and Word 2007's
  standard encryption, which LibreOffice also writes), and `PasswordCallback` asks for another password when it is missing
  or wrong. `DocxSaveOptions.Password` saves one encrypted as Word 2013 and later do (AES-256, SHA-512, 100,000 key
  spins). A missing or wrong password throws the new `DocumentPasswordException`. `Document.Identify` reports an encrypted
  file as `DocumentFormatKind.Encrypted`, and `Document.Load` takes a `DocumentLoadOptions` with the password and limits.
- RTF reading, built in: `RtfFormat.Load` and `RtfFormat.Parse` read RTF as Word 2007 and later write it, with
  `RtfLoadOptions` for the limits. Character and paragraph formatting, the style sheet, lists (and old `\pn`
  numbering), code pages, Unicode and `\bin` data, tables with nested and merged cells, sections, columns and page
  setup, headers and footers, footnotes and endnotes, fields, bookmarks and links, comments, tracked changes, pictures
  (PNG, JPEG, EMF, WMF and bitmaps), text boxes and floating pictures. Equations, other shapes and embedded objects
  come in as islands that keep their RTF and draw their result picture. `Document.Load` and `Document.Identify` know
  RTF by its first bytes (`DocumentFormatKind.Rtf`).
- RTF writing: `RtfFormat.Save` writes a document to a path or a stream as RTF 1.9.1, as Word writes it, with
  `RtfSaveOptions`, and `Document.Save("x.rtf")` writes RTF. Fonts, colours, the style sheet with based-on, next and
  linked styles, lists, sections, columns and page setup, headers and footers, tables (nested and merged too), fields,
  bookmarks, links, footnotes and endnotes, comments, tracked changes, pictures (PNG, JPEG, EMF and WMF as they are,
  other images as PNG), text boxes and shapes. Text is 7-bit, with `\uN` escapes for everything else. What the reader kept
  (islands and unknown `\*` groups) is written back where it was. Saving reports what RTF cannot hold as
  `ConversionWarning`s. RTF to model to RTF gives the same model, and the same file.
- The RTF reader keeps only what differs from the styles as direct formatting, as the DOCX reader does: RTF repeats a
  style's formatting on every paragraph and run. A cell that ends with a nested table gets the empty paragraph Word gives it.
  A `\*` group that names no destination word is kept whole, without its text also reaching the document; a `\*` later
  in a group marks nothing; and a kept group cut off by the end of the file is closed.
- DOCX altChunks with RTF content: an embedded part (`w:altChunk`) whose content type is `application/rtf` or
  `text/rtf` is read with the RTF reader, and its blocks take the chunk's place, as Word imports it when it opens the
  file; saving writes them as ordinary content. Other altChunks (HTML, MHT, text, DOCX) stay block islands as before. An
  RTF chunk that cannot be read stays an island, and `DocxFormat.Load` reports it as a `ResourceNotLoaded` warning.
- OpenDocument Text reading, built in: `OdtFormat.Load` reads ODT documents, OTT templates and flat FODT files (ODF 1.2
  to 1.4), with `OdtLoadOptions` for the limits. Common styles become the model's styles (LibreOffice's names mapped to
  Word's built-in ones) and automatic styles direct formatting; list styles become lists that restart and continue as
  ODF says, headings are numbered by the outline style; tables with spans and nested tables, page styles as sections
  with their headers and footers, sections with columns, footnotes and endnotes, comments, bookmarks, links, fields as
  Word's fields, indexes as `TOC` fields, tracked insertions and deletions, pictures, text boxes and simple shapes. A
  frame holding only a table is a floating table. Charts, formulas and other objects are islands that draw their stored
  picture; unknown markup is kept as extension data. `Document.Load` and `Document.Identify` know ODT by its `mimetype`
  entry and FODT by its root (`DocumentFormatKind.Odt`).
- Password-protected OpenDocument Text: `OdtLoadOptions.Password` and `PasswordCallback`, and the same in
  `DocumentLoadOptions` with `Document.Load`, open an encrypted ODT or OTT. All three of LibreOffice's encryptions are
  read: AES-256 in CBC mode with PBKDF2 (ODF 1.2 to 1.4), Blowfish with PBKDF2 (ODF 1.0 and 1.1, OpenOffice.org), and
  the whole package in AES-256 GCM with an Argon2id key, LibreOffice's default since 24.2. Blowfish, BLAKE2b and
  Argon2id are Egap's own managed code, written from their published descriptions and RFC 9106 and checked against their
  test vectors. A missing or wrong password throws `DocumentPasswordException`, and `Document.Identify` reports an
  encrypted ODT as `DocumentFormatKind.Encrypted`. Key derivations past a sane cost (PBKDF2 iterations, Argon2id memory
  and passes) throw a `DocumentLimitException` rather than run for minutes.
- OpenDocument Text writing, built in: `OdtFormat.Save` writes a document to ODT, OTT, FODT or FOTT, ODF 1.3 by default,
  1.2 or 1.4 with `OdtSaveOptions.Version`, and `Document.Save` writes the four extensions. Styles, lists, headings,
  sections as master pages with their headers and footers, tables with spans, notes, comments, bookmarks, links, fields,
  tracked insertions and deletions, pictures, text boxes and shapes are written as the reader reads them. A document read
  from ODT writes its unknown markup, embedded objects and settings back (`KeepUnknownMarkup`). `OdtSaveOptions.Password`
  encrypts the package with AES-256 in CBC mode, or in GCM mode as LibreOffice 24.2 and later write it.
- A document's protection in ODT: read-only and form protection read from and written to LibreOffice's `LoadReadonly`
  and `ProtectForm` settings, form protection's protected section, and the editable ranges as LibreOffice's permission
  bookmarks. Egap keeps the protection's password hash in a settings entry of its own, so it survives a round trip.
- Editing restrictions: `Document.Protection` reads and writes Word's *Restrict Editing* (read only, comments, tracked
  changes, forms) with its password hash, in DOCX and RTF. `Protect(kind, password)` hashes the password as Word does
  (SHA-512, a random salt, 100,000 spins), `Unprotect()` removes the restriction and `Verify(password)` checks a password,
  against Word's own hashes and ECMA-376's newer form alike. Egap does not enforce the restriction; Word does. Editable
  ranges are the new `EditableRangeStart` and `EditableRangeEnd` marks, open to an `EditorGroup` or one `Editor`, with
  `DocumentBuilder.StartEditableRange` and `EndEditableRange` and `DocumentVisitor` methods; DOCX's `w:permStart` and
  `w:permEnd` and RTF's `\protstart` and `\protend` read into them and are written from them. Before, DOCX kept them as
  raw markup and RTF dropped them.
- `PdfConvertOptions.Password` opens an encrypted DOCX that `PdfConvert.FromFile` converts.
- Faster loading of documents with many lists: checking that a list belongs to the document no longer scans every list,
  which made a document of thousands of lists slow to read.
- Layout warnings: `DocumentLayout.Warnings` lists what a layout laid out differently from what the document asks for,
  as `LayoutWarning` records with the kind, a message, the node and its page, and `LayoutOptions.OnWarning` hears each
  one, also when a document is saved as PDF. The first kind, `FloatLaidOutInline`, is a floating table or framed
  paragraph in a table cell, header, footer, note or text box, which is laid out in the text instead of floating.

### Changed

Behaviour that differs from 2.2.0, all in the notes above:

- `Document.Identify` reports Excel workbooks as `Xlsx` and binary Word files as `Doc`; before, both were `Docx`.
- A SmartArt diagram's `Island.Text` holds its points, one per line.
- A chart island draws the chart on pages and in PDFs; before, it showed the picture saved with it.
- An optional hyphen that ends a line draws a hyphen; before, the line broke there with no hyphen.
- Documents with automatic hyphenation on are hyphenated, so their lines break differently than before.

## Egap.Documents.Html 2.3.0 (2026-11-23)

- `HtmlSaveOptions.RevisionView` and `EpubSaveOptions.RevisionView` write tracked changes as if accepted (`Final`, the
  default, as before), as a redline (`Markup`: `<ins>` and `<del>` with `data-author` and `datetime`, coloured per author
  as in PDF markup, and format changes in a `span.egap-format-change` whose title names the old formatting), or as if
  rejected (`Original`). MHTML follows `HtmlSaveOptions`.
- MathML `<math>` elements read as equations that lay out as math, and every equation (from Word, RTF, OpenDocument or
  HTML) is written as MathML Core; before, MathML was left out and equations were written as their text.
- CSS hyphenation reads and writes: `hyphens: auto` (and `-webkit-hyphens`) turns the document's automatic
  hyphenation on, with no hyphenation zone, as browsers have none, and every paragraph without it (`manual` or `none`)
  suppresses it; `hyphenate-character` sets the paragraph's `HyphenCharacter`, and `hyphenate-limit-chars` its
  `HyphenationMinWordLength`, `HyphenationMinBefore` and `HyphenationMinAfter`. The writer puts `hyphens: auto` on the
  body of a document that hyphenates, and `hyphens: manual` on the paragraphs that suppress it. The hyphenation
  properties inherit, as in CSS.
- `text-wrap: pretty` (or `text-wrap-style: pretty`) gives the paragraph optimal line filling (`ParagraphFormat.LineFill`),
  and `text-wrap: balance` balanced lines; both are written back.
- Built on AngleSharp 1.9.1. AngleSharp's new nesting limit is turned off, so deeply nested tables still read in full;
  Egap's own guard keeps hostile nesting bounded as before.

## Egap.Documents.Markdown 2.3.0 (2026-11-23)

- `MarkdownSaveOptions.RevisionView` writes tracked changes as if accepted (`Final`, the default, as before), marked
  (`Markup`), or as if rejected (`Original`). `MarkdownSaveOptions.RevisionStyle` picks the marks: inline `<ins>` and
  `<del>` HTML (the default) or CriticMarkup (`{++ ++}`, `{-- --}`).
- Built on Markdig 1.5.1, which fixes tabs after block quote markers and in fenced code, a thematic break inside a list
  item closing the list, and autolink schemes of 2 to 32 characters.

## Egap.Spreadsheets 2.3.0 (2026-11-23)

The first stable release of Egap.Spreadsheets, after 2.3.0-preview.1 (2026-11-13). The spreadsheets guide lists
what it does not do yet.

- Formulas written with a sheet before a table or a name read back in R1C1 style: a sheet before a table is dropped when
  the formula is written again, as Excel drops it, so `C2!Sales[Amount]` no longer reads as column 2 in R1C1 style; and a
  word that is a cell reference in either style (`R`, `C`, `RC2`, `A1`) is no table after a sheet (`Sheet1!R[1]`) and no
  name (`Sheet1!R`), where before it was taken for one in A1 style and could not be written in R1C1 style.
- New functions, each checked against Excel: REGEXTEST, REGEXEXTRACT and REGEXREPLACE, with Excel's PCRE2 patterns and
  replacements turned into .NET regular expressions (XLOOKUP and XMATCH's regular expression mode now uses them too);
  GROUPBY and PIVOTBY, with HSTACK or VSTACK of functions, LAMBDAs and PERCENTOF; GETPIVOTDATA, from the values a pivot
  table shows; CELL, INFO, SHEET and SHEETS; ENCODEURL and FILTERXML; BAHTTEXT, PERCENTOF and ECMA.CEILING. 491 of the
  524 functions on Microsoft's list are built in. The spreadsheets guide lists where these differ from Excel; the
  FORECAST.ETS functions are left out, as Excel does not document how it fits their parameters.
- `Workbook.Load` reads Excel 97-2003 workbooks (XLS, BIFF8): cells, shared strings, styles, number formats and the
  palette, merged cells, rows and columns, sheets, names, print ranges and links to other files with their kept values.
  Formulas are decoded from their tokens to Excel's syntax, shared and array formulas included, with their cached
  results. Notes, hyperlinks with their tooltips, pictures, shapes and groups, embedded charts, chart sheets and pivot
  tables with their caches and records are read too. The workbook saves as XLSX, objects included, changed as Excel
  changes an XLS it saves as XLSX. An XLS encrypted with RC4 or RC4 CryptoAPI opens with its password, or with Excel's
  default one; Excel 5.0/95 workbooks are refused. On the XLS files of a public and an e-mail corpus, the charts, chart
  sheets, notes, hyperlinks, pictures and pivot tables matched Excel's own XLSX of each file, and Excel opened Egap's
  XLSX of the 40 files tried, pivot tables included, without repairing them.
- `Workbook.Load` reads Excel binary workbooks (XLSB, BIFF12): cells and rich text, shared strings, cell and differential
  styles, number formats, merged cells, rows and columns, sheet views, sheets, names, links to other files with their
  kept values and DDE links, hyperlinks, notes, data validation, conditional formats, tables, sheet protection and print
  settings. Formulas are decoded from their tokens to the text Excel writes in an XLSX file, shared, array and dynamic
  array formulas and structured references included, with their cached results. Pictures, shapes and charts, which an
  XLSB keeps as DrawingML parts, and chart sheets are read too; pivot tables, kept as binary parts, are not yet. An
  encrypted XLSB opens with its password. The workbook saves as XLSX. On the files of a public and an e-mail corpus that
  Excel saved as both XLSB and XLSX, reading the XLSB gave the values, formulas, names, styles, merges and sheet objects
  of reading Excel's XLSX for every file but those whose results Excel calculated again on saving.
- A sheet name whose part before a dot reads as a cell, such as `E11.XLS`, is now quoted in a reference, as Excel quotes it.
- A hyperlink's place, display text and tip that hold characters XML cannot, such as control characters, are saved as
  `_xHHHH_` escapes and read back, instead of failing the save.
- `WorkbookLoadOptions.Password` opens encrypted XLSX, XLSM, XLTX and XLTM files (agile and standard encryption), and
  `WorkbookSaveOptions.Password` encrypts them, with agile encryption or, through `WorkbookSaveOptions.Encryption`,
  standard encryption. Excel opens Egap's encrypted files with the password.
- A sheet name such as `May06`, letters and then digits, is now quoted in a reference (`'May06'!A1`), as Excel quotes it.
- XLSX formulas are read and written with SpreadsheetML's `_xHHHH_` escapes, as cell text is: a formula with a character
  XML cannot hold, such as a control character in a text constant, no longer makes `Save` throw.
- `Worksheet.PivotTables` lists a sheet's pivot tables with their ranges and sources, and `PivotTable.Refresh` and
  `Workbook.RefreshPivotTables` read the source again and lay the tables out as Excel's Refresh does: the cache's items
  and records, row, column and page fields, hidden and sorted items, the default and custom subtotals with every Excel
  summary function, grand totals, and the compact, outline, tabular and classic layouts with Excel's labels. Sources may
  be ranges, tables or defined names and follow rows and columns put in or taken out and sheets renamed. A save writes a
  refreshed table's definition, cache and records again. On the pivot tables of a public and an e-mail corpus, every
  table Excel could refresh matched Excel's refresh cell for cell.
- `Worksheet.PivotTables.Add` makes a pivot table from a range, an Excel table or a defined name: row, column and filter
  fields, value fields with any summary function, name and number format, the compact, outline and tabular layouts,
  grand totals, headers, stripes and Excel's built-in pivot styles. The table is laid out and its columns fitted as Excel
  does, and saved as the cache, records and table parts Excel writes. Excel opened all 151 tables made over a public and
  an e-mail corpus and 16 made by hand without repair, and its refresh gave the same cells.
- Slicers: `SheetDrawingCollection.AddSlicer` makes a slicer of a pivot table's field, and `SheetDrawing.Slicer` reads
  Excel's. `Slicer.Select`, `SelectAll` and `Connect` filter the pivot tables, which are refreshed; `Caption`,
  `StyleName`, `ColumnCount` and `ShowHeader` change its look. A save writes the slicer, slicer cache and drawing parts
  Excel writes, and Excel read the selection of every slicer made over the corpora as Egap made it.
- Printing and PDF draw slicers as Excel prints them, in Excel's 14 built-in slicer styles, and draw pivot tables as
  Excel does: the built-in pivot styles, the buttons and indents of compact labels, also of a table with no style.
- A pivot table that a filter or slicer thins sums its values in the source's order, as Excel does, so totals of many
  decimals match Excel's to the last bit.
- `Workbook.Load` reads OpenDocument spreadsheets: ODS, OTS and flat FODS, told apart from XLSX by their first bytes. Cells
  of every type, formulas translated from OpenFormula to Excel's syntax, array formulas, merged cells, styles and number
  formats, column widths, row heights, hidden and grouped rows and columns, sheets, names and print ranges are read,
  what-if tables become Excel data tables, references to other files become linked books with the values the file
  keeps for them, and the workbook saves as XLSX too, links included.
- `Workbook.Save` writes ODS 1.3, OTS and flat FODS (`.ods`, `.ots`, `.fods`, or `WorkbookFormat.Ods`, `Ots` and `Fods`):
  values with their types, formulas translated to OpenFormula with the function names LibreOffice uses, cell styles,
  number formats as data styles, merges, array formulas, rows and columns, sheets, names, print ranges, data tables as
  `MULTIPLE.OPERATIONS` and links to other files with their kept values. A workbook read from ODS saves as ODS unless
  another format is named. `WorkbookSaveOptions.Password` encrypts an ODS or OTS with AES-256 and PBKDF2, and
  `WorkbookLoadOptions.Password` opens encrypted ODS, also LibreOffice's AES-256-GCM with Argon2id. LibreOffice opens
  Egap's encrypted files with the password.
- `Cell.ImportData` writes a list of objects, a `DataTable` or an `IDataReader` into cells, with a header row, number
  formats for dates and times, and an optional Excel table; `CellRange.ToDataTable` and `CellRange.ToList<T>` read a
  range back as a table with typed columns or as objects and records, matched by header name.
- `Worksheet.Protection` and `Workbook.Protection` protect sheets and workbooks as Excel does: `Protect` and `Unprotect`
  with a password, the actions a protected sheet allows (`SheetActions`), ranges that stay editable with their own
  passwords, and a locked workbook structure. Passwords are hashed with SHA-512, a random salt and 100,000 spins, as
  Excel hashes them, and the 16-bit hashes of older files are checked too. Excel opens Egap's protected files
  protected and unlocks them with the password, and Egap unlocks Excel's.
- `ConditionalFormats.Evaluate` works out conditional formatting as Excel shows it: for each cell the rules that apply,
  in priority order with `StopIfTrue`, the style they give it, colour scale fills, data bar lengths, icon set icons and
  whether the value shows. Every rule type is evaluated: comparisons, formulas, top and bottom, above and below the
  average, duplicates and uniques, text, blanks, errors and time periods. Printing draws from the same evaluation, so
  rules that style cells now print too.
- `DataValidations.IsValid`, `FindInvalid` and `ListItems` check values against data validation as Excel's Circle
  Invalid Data does: whole numbers, decimals, dates, times, lists, text length and custom formulas.
- AutoFit: `SheetColumn.AutoFit()` and `CellRange.AutoFitColumns()` fit columns to their text, and `SheetRow.AutoFit()`
  and `CellRange.AutoFitRows()` fit rows to their fonts, wrapped lines and turned text, as Excel's AutoFit does. Text is
  measured with the widths and line heights Excel gives the fonts sheets use most, upright and italic, at the sheet's
  zoom; General numbers take the widest digit per digit, wrapped text breaks at spaces and hyphens, wrapped columns
  widen to the lines their row shows, filter buttons and thick borders take their room, as in Excel.
- `CellRange.Sort` sorts rows or columns by key columns as Excel's Sort does: Excel's order of numbers, text, logicals,
  errors and empty cells, Windows' word sort for text, and rows that move as copies, with their notes and links, and
  references that move as Excel's sort moves them. Hidden rows stay put.
- `Worksheet.AutoFilter` and `SheetTable.AutoFilter` give a file's filter; `Apply` hides the rows that fail its value
  lists, custom criteria, top and bottom items, averages and date periods, as Excel's Reapply does, and `ShowAll` clears it.
- `Worksheet.Find`, `Worksheet.Replace`, `CellRange.Find` and `CellRange.Replace` find and replace as Excel does, with its
  wildcards and options, in formulas, shown values or notes.
- `CellRange.CopyTo` and `MoveTo` paste a range at a cell of the same workbook, as Excel's Copy, Cut and Paste do:
  values, formulas, styles, merges, notes, hyperlinks, data validation and conditional formats. A copy moves relative
  references as filling does; a move keeps its formulas' text, and every reference in the workbook to the moved cells
  follows them, with Excel's rules for ranges partly moved or written over and `#REF!` for cells written over. Merges,
  links and filtered rows follow Excel's paste rules.
- `Worksheet.InsertRows`, `DeleteRows`, `InsertColumns` and `DeleteColumns` put rows and columns into a sheet and take
  them out as Excel does. Whatever refers to the cells that move follows: formulas on every sheet, names, data validation,
  conditional formatting, tables (columns put in or taken out inside one become or stop being its columns), merges,
  hyperlinks, notes, drawings, charts, and the filter and sort ranges a loaded sheet keeps. A reference to what is taken
  out becomes `#REF!`. Shared formulas on the sheet become each cell's own.
- Printing draws charts: a sheet's charts on its pages, in its PDFs and images, and each visible chart sheet on a page of its
  own after the sheets when the whole workbook prints (`SheetPrintLayout.ChartPages`, `ChartSheetPage`). A chart made in code
  and not refreshed yet prints from its cells.
- Setting `Worksheet.Name` renames the sheet as Excel does: formulas, names, data validation, conditional formats, table
  columns, internal links and charts that refer to it follow. Before, they kept the old name and gave #REF!. Text such as
  `INDIRECT("Sheet1!A1")`, a sheet Egap keeps unread and a pivot cache keep the old name.
- Charts: `SheetDrawing.Chart` and `Workbook.ChartSheets` give the chart model on sheets and chart sheets, of both kinds,
  so a chart can be edited. `Drawings.AddChart` makes any type, from a range of cells if you like, and `RefreshChart` fills
  a chart's values from the cells it names, through Excel's hidden names for `cx:` charts. Saving refreshes each chart
  that changed, and one nobody changed keeps its bytes. Objects holding a `cx:` chart now report `SheetDrawingKind.Chart`.
- LET and LAMBDA: names for one formula, functions you call where you write them or keep in a defined name, with optional
  parameters, ISOMITTED and recursion, a function's name as a value (`BYROW(A1:B3,SUM)`), and MAP, REDUCE, SCAN, BYROW, BYCOL
  and MAKEARRAY. Calls end with `#NUM!` at 8,192 deep, where Excel's own limit depends on the formula.
- Structured references in full: every combination of `#All`, `#Data`, `#Headers`, `#Totals` and `#This Row` Excel takes, a
  sheet before a table's name, `#This Row` from another sheet, and what is typed is saved in the form Excel stores, so
  `[@Qty]` is saved as `Sales[[#This Row],[Qty]]`. Before, it was saved as typed, which Excel does not read.
- A defined name's formula set through the API is saved in the form Excel stores.
- IF, IFERROR and IFNA are listed in `FunctionRegistry.BuiltInFunctions`.
- [Spreadsheet functions](docs/articles/guides/spreadsheet-functions.md) reports which of Excel's functions are built in
  and which are not planned yet.
- New fonts name their font and follow no theme font (`CellFont.Scheme` is `None` for new cells): a workbook made here
  has no theme part, and Excel took a scheme font from its own default theme, Aptos Narrow.
- Dynamic arrays: a formula that can give more than one value spills over the cells beside and below it when the workbook
  is calculated, as typed in Excel today. `cell.SpillRange` and `A1#` give the range it fills, a cell in the way, a merged cell
  or a table gives `#SPILL!`, and `@` meets the formula's cell. **A formula set through `cell.Formula` that a range would
  have met by implicit intersection, such as `=A1:A3*2`, now spills.** Files keep what they hold: only formulas Excel saved as
  dynamic spill, and a saved dynamic formula has the `cm` mark and metadata part Excel reads.
- The functions for them: `FILTER`, `SORT`, `SORTBY`, `UNIQUE`, `XLOOKUP`, `XMATCH`, `TEXTSPLIT`, `TEXTBEFORE`, `TEXTAFTER`,
  `VSTACK`, `HSTACK`, `TOCOL`, `TOROW`, `WRAPROWS`, `WRAPCOLS`, `TAKE`, `DROP`, `EXPAND`, `CHOOSECOLS`, `CHOOSEROWS`,
  `ARRAYTOTEXT`, `VALUETOTEXT` and `TRIMRANGE`, checked against Excel (`Oracle/functions-dynamic.txt`).
- Fixed: a formula set through the API with a function newer than the file format, such as `STDEV.S`, was saved without its
  `_xlfn.` prefix and showed `#NAME?` in Excel; a cell holding `#SPILL!` or `#CALC!` made Excel refuse the file.
- The remaining worksheet functions: financial (55), engineering, database and the rest of math (95), and the
  probability distributions, tests, regression and remaining statistics (80), each checked against Excel
  (`Oracle/functions-financial.txt`, `functions-engineering.txt`, `functions-statistics.txt`). `FORECAST.ETS` and its three companions are not built yet.
- `COMBIN`, `PERMUT`, `PERMUTATIONA` and the binomial and hypergeometric functions give `#NUM!` past Excel's limit of 2147483646, and
  huge arguments to the functions that count or search end soon instead of running for hours or throwing (`Oracle/functions-extreme.txt`).
- New package: workbooks built and edited from code. `Workbook.Create` starts a workbook; `Worksheets` adds, inserts,
  moves, finds and removes sheets with Excel's naming rules. Cells are reached as `sheet["B4"]` or
  `sheet.Cells[row, column]` and hold numbers, text, booleans, errors and formulas (kept as text, calculated later), with
  `Cells.GetValue` and `Cells.SetValue` for bulk work.
- `CellRange` (`sheet.Range("A1:D20")`, whole columns and rows too) sets and gets values as arrays, sets and updates
  styles, clears, and enumerates its cells; `UsedRange` and `UsedCells` give the cells in use.
- Cell styles as immutable values: font, fill, borders, alignment, protection and number format, kept once per workbook
  with their fonts, fills, borders and number formats in their own tables, as Excel's style part has them. Text values
  are kept once per workbook in a shared string table.
- Sheets store cells in blocks of 32 by 32, made only where cells are, 16 bytes a cell, up to 1,048,576 rows by 16,384
  columns. `CellAddress` and `RangeAddress` read and write A1 references.
- `Workbook.Load` and `Workbook.Save` read and write XLSX, XLSM, XLTX and XLTM, chosen by extension or by
  `WorkbookSaveOptions.Format`. A loaded workbook saves losslessly: parts and elements the model does not hold (charts,
  drawings, comments, tables, conditional formats, data validation, hyperlinks, themes, properties, macros, extensions) are
  written back as they were, shared formulas stay shared and rich text keeps its runs. Removed sheets take their parts
  with them; after edits the file asks Excel to calculate on open. Sheet data is streamed; loading or saving 100,000 cells
  takes about a tenth of a second.
- Rows and columns (`sheet.Rows`, `sheet.Columns`): height, width, hidden, outline level and style. Merged cells, the sheet
  view (gridlines, zoom, frozen panes), page setup (paper, orientation, fit, margins, header and footer), tab colour and
  visibility, defined names (`Workbook.Names`) and the 1904 date system.
- Number formats: `NumberFormatCode` parses Excel's format codes (sections, conditions, colours, digit placeholders,
  grouping and scaling, percent, scientific, fractions, dates and times, elapsed times, text and locale tags) and shows
  values through them as Excel does. `Cell.Text` gives a cell's value as Excel shows it, in `Workbook.Culture`.
- CSV and TSV: `Workbook.LoadCsv` and `Worksheet.SaveCsv`, with `CsvOptions` for the separator (detected when not given),
  encoding, culture, type detection and formatted output.
- Tables (`sheet.Tables`), data validation (`sheet.DataValidations`), conditional formatting (`sheet.ConditionalFormats`,
  with cell, expression, colour scale, data bar and icon set rules and their differential styles), notes
  (`sheet.Comments`), hyperlinks (`sheet.Hyperlinks`) and the drawing layer (`sheet.Drawings`: pictures added, moved and
  replaced; shapes, charts and groups moved and renamed) are read, edited and written. Table, notes and drawing parts
  nothing changed in keep their bytes; charts, pivot tables, slicers and macros stay as they were.
- `SheetReader` and `SheetWriter` stream rows through XLSX and CSV without a workbook, in constant memory, with column
  widths and number formats, frozen top rows and row styles.
- Formulas: a parser for Excel's grammar in its stored form, A1 and R1C1 references, sheet, 3D and external references,
  structured references, array constants, union, intersection, `@` and the spill operator, keeping a formula's text as
  written. Setting `Cell.Formula` to text that is not a formula throws a `FormulaException` with the position; the new
  `Cell.FormulaR1C1` reads and writes a formula with R1C1 references.
- `Worksheet.Evaluate` evaluates a formula as if in a cell of the sheet: a compiler and evaluator with Excel's values,
  errors as values, text read as numbers and dates, comparisons to 15 significant digits, implicit intersection, array
  arithmetic, defined names, tables, and the 1900 and 1904 date systems. A function Egap does not know gives `#NAME?`.
- `Workbook.Calculate` and `Workbook.CalculateFull` calculate a workbook through a dependency graph of what each formula
  reads (references, names, tables, other sheets): only what a change reaches, plus volatile functions, in dependency
  order, with large independent sets in parallel. Circular references are reported in `CalculationResult`, and iterated
  when `Workbook.Calculation.Iterate` is on, up to `MaxIterations` passes or `MaxChange`. `Workbook.Calculation` reads and
  writes the file's calculation settings (`calcPr`).
- Shared formulas are calculated, and `Cell.Formula` gives each cell sharing one the formula moved to it; changing the
  first cell leaves the others their formulas, as Excel does (they were kept as values before). `CellRange.SetArrayFormula`
  makes an array formula whose result fills its range; `Cell.ArrayRange` gives the range a cell belongs to.
- About 210 worksheet functions: math and trigonometry (rounding on the decimal value, as Excel rounds), logic (IFS,
  SWITCH, XOR), text (FIND, SEARCH with wildcards, SUBSTITUTE, TEXT through the number formats, TEXTJOIN), date and time
  (WEEKDAY, WEEKNUM, EDATE, EOMONTH, DATEDIF, YEARFRAC, NETWORKDAYS and WORKDAY with their .INTL forms), lookup and
  reference (VLOOKUP, HLOOKUP, LOOKUP, MATCH, INDEX, OFFSET, INDIRECT, ADDRESS), information (ISBLANK, TYPE, ERROR.TYPE)
  and statistics (COUNTIF, SUMIF, AVERAGEIF and their IFS forms with Excel's criteria, MEDIAN, STDEV, PERCENTILE, RANK,
  CORREL, FORECAST and more), plus SUBTOTAL. Array arguments, as SUMPRODUCT's and INDEX's, take range expressions whole.
  The functions are checked against Excel 16.0 on 700 cases (`tools/excel-function-oracle.ps1`), with LibreOffice's
  answers alongside (`tools/libreoffice-function-oracle.py`), and workbooks Excel calculated and saved are calculated
  again and compared cell by cell (`tools/excel-workbook-oracle.ps1`).
- A number joined into text (`&`, CONCATENATE, TEXTJOIN and the text functions) takes the workbook culture's decimal
  separator, as Excel's does: `=1.5&""` is `1,5` where the decimal separator is a comma.
- `FunctionRegistry` lists the built-in functions and adds functions of your own for formulas to call, as user-defined
  functions in Excel; `FunctionArgument` gives a call's arguments as values or as the cells of a range.
- Printing: `Worksheet.SaveAsPdf` and `Workbook.SaveAsPdf` print sheets as Excel prints them, and `Paginate` lays the
  pages out (`SheetPrintLayout`, `SheetPage`) to draw on an Egami canvas or render to a raster. Pages follow the print
  area or the cells in use from A1, page order, manual breaks, scale and fit to pages, print titles, gridlines and
  headings, margins and centring, at Excel's printed sizes (columns in the printer's digit width at 600 dpi, rows by the
  normal font's printed row height, measured from Excel per font and size); only cells with a value, a fill or a border
  extend the print, and a file's default row height not marked custom gives way to the font's; a row's saved height prints,
  a column wider than the page goes on over pages, its last part sharing a page with the next columns,
  text past the last column in use takes its columns along and runs on onto the next page, and empty pages at the end of a
  sheet stay out, as in Excel; `SheetView.ShowFormulas` prints the formulas in columns of twice the width, and a sheet with no
  paper size that is fitted to pages takes the printer's paper; on 16 test sheets every page starts on the cell Excel's own PDF starts it on
  (`tools/excel-print-oracle.ps1`). Headers and footers take Excel's codes with their fields, fonts and colours, first and
  even pages and scaling with the document. Cells draw with fills and patterns, borders, fonts, alignment, indent,
  wrapping, rotation, stacked text, shrink to fit, fill characters, `###` for numbers that do not fit, overflow into empty
  neighbours, colour scales, data bars, icon sets and pictures. Theme colours with a tint come out as Excel shows them, to
  the last digit on 40 theme and tint pairs. `SheetPdfOptions` makes a tagged PDF (a table per print area, header cells
  for the titles, figures for pictures), PDF/A or PDF/UA.
- `PageSetup.PrintArea`, `PrintTitleRows` and `PrintTitleColumns` read and write the sheet's print names, and `RowBreaks`
  and `ColumnBreaks` (`PageBreakCollection`) hold its manual page breaks, read from and saved to XLSX.
- `SpreadsheetFormat.Register()` lets `Document.Load` read XLSX and CSV: a section per visible sheet with its name as a
  heading and a table of its values as displayed. `book.ToDocument()` does the same for a workbook in hand.
- `Workbook.FromTables` puts the tables of a document, or those `PdfLayoutAnalyzer` finds in a PDF, on sheets, with numbers
  and dates typed by `TableImportOptions`; a PDF table that runs on across pages is one sheet.
- An empty branch of `IF`, `IFERROR` or `IFNA`, or an empty choice of `CHOOSE`, is a blank as in Excel: 0 in a cell or a sum,
  empty text beside text; `CONCATENATE(IF(A1=0,,"x"),"y")` no longer gives `0y`. `COUNT` counts an empty argument.
  `ADDRESS` with its third or fourth argument empty takes the default: `ADDRESS(2,3,,)` is `$C$2`, no longer `#VALUE!`.
- `VLOOKUP`, `HLOOKUP`, `LOOKUP`, `INDEX`, `SWITCH` and `IFS` hand back a blank cell as a blank, as in Excel: the cell shows 0,
  `VLOOKUP(...)=""` is TRUE and `ISBLANK` of it is TRUE. They gave the number 0 before.
- Formulas read the values a workbook keeps for its linked workbooks, as Excel does when links aren't updated: `[1]Sheet!A1`,
  `[1]!Name`, and through `INDIRECT` and `OFFSET`. A cell the book doesn't keep is blank, or `#REF!` if the sheet's refresh
  failed; a sheet or name it doesn't keep is `#REF!`. The link parts still save as they were.
- Formulas read linked workbooks' kept values, as Excel does when links aren't updated: `[1]Prices!A1`, ranges, and the book's
  names (`[1]!Rate`). A cell with no kept value is blank, or `#REF!` on a sheet Excel marked as failing to refresh. The link parts save as they were.
- Calculation closer to Excel, checked against Excel: VLOOKUP and HLOOKUP search before they look at the index, so a key not
  found is #N/A whatever the index says. A formula's last unparenthesized + or -, and the last addition of SUM and AVERAGE,
  give 0 when less than 8 units in the last place of the larger operand remain. DDE links give the values the file keeps for
  their items, also written `[1]!'A b'`. A linked book's name without a reference is #NAME?. The conditional functions and
  OFFSET give #VALUE! on a linked book's kept values, INDIRECT #REF!. A call through an add-in's link, `[1]!Name(...)`,
  reaches a function added with `FunctionRegistry`; without one it is #NAME? once calculated, and shows its saved value until then. `SUBTOTAL` leaves out rows a filter hides
  whatever its code: on a sheet whose filter has criteria, every hidden row counts as filtered.

### Changed since 2.3.0-preview.1

API changes made before the API was frozen:

- Collections a rule, validation or range holds are `IList<T>`, not `List<T>`: `ConditionalFormat.Ranges` and `Rules`,
  `ConditionalFormatRule.Formulas`, `DataValidation.Ranges` and `EditableRange.Ranges`. `SheetTable.Columns` is
  read-only (`IReadOnlyList<SheetTableColumn>`), since the writer keeps one column for each column of the range.
- `CsvOptions` and `PivotTableOptions` take their settings at creation (`init`), as every Egap options type does.
- `SheetPdfOptions.Save` takes `PdfSaveOptions` (compression, encryption and the like); `SheetPdfOptions.IsTagged` is
  internal (`Tagged` asks for a tagged PDF).
- `Worksheet.SaveCsv` is `Worksheet.SaveAsCsv`, as `SaveAsPdf`.
- `SheetReader.Open` takes the new `SheetReaderOptions` (limits and password), opens encrypted XLSX files, and says
  that XLS files are for `Workbook.Load`; `SheetReader.OpenCsv` and `SheetWriter.CreateCsv` take a path too, with
  `CsvOptions`. `SheetWriter.Create(path)` writes CSV with the default options.
- `HyperlinkCollection.AddInternal` is `AddLocation`, with an overload that takes the range as text.
- The range or cell an object goes on comes first: `EditableRangeCollection.Add(range, name, password)`,
  `SheetDrawingCollection.AddChart(cells, type, ...)`, `AddPicture(cell or cells, image, ...)` and
  `AddSlicer(cells, pivotTable, field)`. `ConditionalFormatRule.CellIs` takes its formulas together and the style
  last: `CellIs(comparison, formula1, style)` and `CellIs(comparison, formula1, formula2, style)`.
- `AddPicture` names its size's unit: `widthInPixels` and `heightInPixels`.
- `CellCommentCollection.Find(cell)` replaces its indexer, as the other collections find by cell;
  `Worksheet.FindAll` and `CellRange.FindAll` replace `Find` for the search that gives every matching cell.
- `MergedCellCollection.Add` gives the range merged.
- `FindLookIn.Notes` is `FindLookIn.Comments`, as the API calls a cell's note a comment.
- `FunctionRegistry` says that it is one registry for the whole process and that it is thread-safe.

## Egap.Pdf 2.3.0 (2026-11-23)

- Built on Egami 1.5.0, Egami.Barcodes 1.0.1 and System.Security.Cryptography.Pkcs 10.0.14.

## Egap.Preview 2.3.0 (2026-11-23)

- Built on Egap.Documents 2.3.0 and Egami 1.5.0.

## Egap.Cli 2.2.0 (2026-10-29)

A new package: the `egap` command, a .NET tool on Egap's public API, on the Egap release train. It shares egami's
conventions and command host (Egami.Cli.Host): globs, output templates, batches, exit codes 0 to 3 and an MCP server.

### Package icon

- The package has its own icon on NuGet: a prompt on a charcoal tile.

### Commands
- `info` (summary, `--all`, `--json`), `text` (reading order, or words with boxes as JSON) and `render` (PNG, JPEG, WebP,
  TIFF at a dpi or fitted).
- `convert` in every direction by the output's extension: HTML, Markdown, DOCX, text and images to PDF with
  `PdfConvertOptions` as flags; PDF to DOCX, HTML, Markdown or text; and the flow formats to each other. HTML resources
  stay in the input's folder unless `--allow-path` or `--allow-network`.
- `merge` (each file with its own pages after a `#`), `split` (per page, per range, every N pages), `pages` (select,
  reorder, delete, rotate, insert blank pages, labels), `impose`, `stamp`, `optimize`.
- `encrypt`, `decrypt`, `metadata show`, `set` and `strip` (with the outline as JSON), `redact`, `sanitize`, `form list`,
  `fill`, `flatten` and `reset`, `attach list`, `add`, `extract` and `remove`, `invoice embed` and `read`.
- `sign` (PFX, PEM or the certificate store; PAdES B-B to B-LTA; visible; certification), `verify`, `compare`,
  `pdfa check` and `convert` (PDF/UA check too).
- Print production: `preflight`, `pdfx check` and `convert`, `separations` (plates and a coverage heat map) and `color`.
- `ocr` runs an OCR program you name (`--engine-command`, such as Tesseract) on each page and adds its words as
  invisible text: `--lang`, `--mode skip|redo|force`, `--pdfa` (2b by default, `none` to leave the level), `--page-jobs`,
  `--dpi`, `--min-confidence`, `--deskew`, `--rotate-pages`, `--engine-timeout` and `--pages`.
- `convert --comments annotations` writes the document's comments as PDF annotations, `--comments margin` prints them in
  balloons beside each page.
- `convert --embed-source` writes a hybrid PDF with the document's DOCX inside; converting such a PDF back uses that
  copy unless `--ignore-embedded-source`.
- `ocr-layer` (hOCR and ALTO), `clean` (grayscale, blank pages, deskew, text to outlines) and `merge-data` (mail merge from
  JSON or CSV).

### Pipelines, batches and assistants
- `run` chains steps with a bare `+`; every edit command is a step, `save` may come more than once, `--dry-run` prints
  the plan, and `--workflow` and `--save-workflow` read and write JSON workflows (`egap-workflow-1.json`).
- Passwords by `--password-env`, `--password-file` or a prompt; edits keep signatures where they can and stop before
  breaking one unless `--allow-invalidating-signatures`.
- `egap mcp`: every command as a tool for AI assistants, inside allowed folders; signing and encryption only with
  `--allow-sign`; `ocr`, which runs a program the call names, never.
- `egap <name>` runs `egap-<name>` from the PATH, so `egap preview` starts egap-preview.

## Egap.Pdf 2.2.0 (2026-10-29)

### OCR
- `PdfOcr.MakeSearchableAsync` makes scanned PDFs searchable through any `IOcrEngine` from Egami.Ocr (Egami 1.2.0), such as
  `CommandOcrEngine` running Tesseract: the engine's words go over each page as invisible text, along each word's own
  baseline and scaled to its width. A page that is one scanned image is read as its own pixels; other pages are rendered.
- `PdfOcrOptions`: `Skip`, `Redo` and `Force` modes, a page range (`PdfPageRange`), languages, render resolution, a confidence floor,
  deskew of the engine's copy, page rotation from the engine, parallel pages with progress, PDF/A in the same pass, and
  page and pixel limits. A signed document is refused unless `AllowInvalidatingSignatures`. `PdfOcrReport` says per page
  what was done, the words added, their mean confidence and the engine's time.
- `PdfOcrLayer.AddResult` adds an engine's result to a page through an image-to-page matrix.
- The glyphless font of OCR layers gives a descent of -1 instead of 0, so text extractors size the words' boxes to the
  words instead of guessing a descent, and its glyph has an outline (never drawn in render mode 3), so PDFium finds rotated
  words, which it dropped before.
- `PdfOcrLayer.AddLines`, `AddHocr` and `AddAlto` add the font to the page's own resources, so a page whose resources are
  inherited, shared with other pages or held by reference no longer fails.
- Egap now builds on Egami 1.2.0.

### Preflight
- `PdfPreflight.Run` lists what a document uses for print, page by page: output intents, colour spaces with their ICC
  profiles and spot inks, images with their effective resolution, fonts, transparency, overprint, hairlines and bleed.
- `PdfPrintProfile` says what a print job accepts (most ink, least image resolution, colour spaces, bleed, thinnest rule,
  embedded fonts, transparency), with presets for PDF/X-4, sheetfed coated, web offset and newspaper. Preflight lists the
  issues that break it as `PdfAIssue` records.

### Separations and ink coverage
- `PdfPage.RenderSeparations` renders a page as ink plates, one per process and spot ink, with a multi-ink renderer:
  overprint, overprint mode, knockout and blend modes act on the inks. `PdfSeparations` measures total ink coverage
  (`MaxCoverage`, `ShareOver`, `CoveragePerPlate`) and draws a heat map (`CoverageMap`). `PdfSeparationOptions` sets the
  press profile and which spot inks get plates.
- Preflight's ink check: `PdfPrintProfile.MaxInkCoverage` is measured on each page's plates and reported.

### Colour conversion
- `PdfColorConverter.Convert` converts a document's RGB, calibrated, Lab and ICC-based colours into a print profile
  (FOGRA39 or the output intent by default) through Egami's colour engine: colour operators, images, shadings, patterns,
  soft masks, Type 3 glyphs and annotations. CMYK and spot colours are kept; `Spots` converts spots and `RetargetCmyk`
  moves CMYK between press profiles. Black and gray text and thin rules go on black ink alone by default.
- `PdfDocument.ConvertToGray` now runs on the same conversion pass, and also converts the page's transparency group space.

### PDF/X
- `PdfXConverter.Check` and `Convert` for PDF/X-1a, X-3, X-4 and X-6 (X-1a and X-3 only without transparency), and checks
  for X-4p, X-5g, X-5pg, X-5n, X-6p and X-6n: output intent, trim and bleed boxes, identification and XMP, `/Trapped`, fonts,
  colour spaces against the output intent, transparency, encryption, external content, transfer functions, annotations
  in the print area, actions and optional content. Reports are `PdfAReport`s.
- `PdfOutputCondition` names registered print conditions (FOGRA39 with Egami's profile, FOGRA51, FOGRA52, GRACoL 2013,
  SWOP 2013, newspaper). A converted document saves whole, unencrypted, as its version's PDF version.

### Overprint preview
- `PdfRenderOptions.SimulateOverprint` renders a page as it prints: through its ink plates, proofed back to sRGB through
  the press profile, so overprint and spot colours show as on press.

### Changed
- DeviceCMYK colours in a document without a CMYK output intent now render through Egami's Coated FOGRA39 profile in
  place of a fitted approximation of it, the same press profile Egap's print tools use: CMYK pages look slightly different. `PdfRenderOptions.DefaultCmykProfile` picks another press profile. CMYK images
  convert a row at a time, and each CMYK colour once.
- Transfer functions in a graphics state (`/TR` and `/TR2`) now change the colours drawn after them: fills, strokes,
  text, images and shadings, and each plate's ink on separations and overprint previews. Files that use them look as on a
  printer; `PdfRenderOptions.ApplyTransferFunctions = false` draws colours as they are, as before.

### PDF/A
- Converting to PDF/A-1b now writes the `/CIDSet` that PDF/A-1 asks of subset CID fonts. Files made without it, such as
  ones made for another level, failed veraPDF after conversion.
- Conversion now fixes more rules: rendering intents PDF does not define become RelativeColorimetric (in graphics
  states, images and the `ri` operator); halftone names and halftone transfer functions on primary colourants are
  removed; form field widgets lose their actions; pages lose `/PresSteps`; ICC profiles that cannot be read are replaced
  by the standard profile with as many components; the catalog's metadata stream gets `/Type /Metadata /Subtype /XML`;
  and XMP on structure elements and other objects is checked and put right like the rest.
- Conversion now checks, and refuses, names longer than 127 bytes, Separation spaces of one name (All included) that
  disagree on their alternate or tint transform, DeviceCMYK reached through a DeviceN colourant's alternate without a
  CMYK output intent, and non-symbolic TrueType fonts that name neither MacRomanEncoding nor WinAnsiEncoding.
- A resource named `AA`, such as a font, is no longer removed as if it were additional actions. Conversion removed it
  and then refused the file, which it had already changed.

## Egap.Preview 2.2.0 (2026-10-29)

### Package icon

- The tool has its own icon on NuGet: an eye on a deep olive tile.

## Egap.Documents.Html 2.2.0 (2026-10-29)

### Kashida
- `HtmlLoadOptions.Kashida` turns on kashida for `text-align: justify` paragraphs, at a level you choose. CSS has no
  kashida value, so pages keep the browsers' justification by default.

### EPUB
- `EpubFormat.Load` reads EPUB 2.0.1 and EPUB 3.0 to 3.3 books into one document: a section per chapter starting on a new
  page, read through the HTML reader with the book's style sheets; the cover on a section of its own; links between
  chapters as links inside the document; the table of contents (EPUB 3 navigation document or EPUB 2 NCX) as outline
  levels, so PDF bookmarks follow it; and the metadata as document properties.
- Fonts the book declares with `@font-face` are loaded, with IDPF and Adobe font obfuscation undone. Fixed-layout books
  are read a page per section at the page's viewport size. Audio, video, media overlays and scripts are left out with a
  `MediaDropped` warning.
- Books under DRM (Adobe ADEPT, Readium LCP, Apple FairPlay, any encryption other than font obfuscation) are refused with
  a `DocumentException` that names the scheme. Entries that point outside the book are refused, and `DocumentLimits`
  caps entries, sizes and the compression ratio.
- `EpubFormat.Save` writes an EPUB 3.3 book that EPUBCheck passes: XHTML chapters split at section breaks and level 1
  headings (`EpubSaveOptions.SplitAt`), a navigation document to `NavigationDepth`, a toc.ncx and guide for EPUB 2
  readers, the pictures, accessibility metadata, and with `EmbedFonts` the embedded fonts subset and obfuscated. A book
  read from EPUB keeps its chapter files, ids and identifier.
- `Document.LoadEpub`, `ToEpub` and `SaveAsEpub`; `HtmlFormat.Register()` lets `Document.Load` and `Document.Save` handle
  `.epub`.

### MHTML
- `HtmlFormat.LoadMhtml` reads web archives as Chromium, Edge and Word save them: the page through the HTML reader, its
  pictures, style sheets and fonts from the archive's parts by `Content-Location` or `cid:` URL, in base64 or
  quoted-printable. Nothing outside the archive is fetched unless `ResourceResolver` gives it.
- `HtmlFormat.SaveMhtml`, `ToMhtml` and `SaveAsMhtml` write the archive in Chromium's shape, which Chromium, Edge and Word
  open. `HtmlFormat.Register()` lets `Document.Load` and `Document.Save` handle `.mht` and `.mhtml`.

### Fixes
- A paragraph whose first bookmark is not at its start no longer writes that bookmark twice, as the paragraph's id and as
  an anchor, which gave the page two elements with one id.

## Egap.Documents.Markdown 2.2.0 (2026-10-29)

No changes of its own: it moves to 2.2.0 with the other Egap packages and builds on Egami 1.2.0.

## Egap.Documents 2.2.0 (2026-10-29)

### Fixes
- A new document saved as DOCX no longer names footnote and endnote separators in its settings when it has no notes; Word
  reported such files as having unreadable content.

### Formats
- `DocumentFormatKind.Epub` and `DocumentFormatKind.Mhtml`: `Document.Identify` tells an EPUB by its first ZIP entry and
  an MHTML archive by its `multipart/related` headers or its `.mht` and `.mhtml` extension, without the add-on.
- `ConversionWarningKind.MediaDropped` for audio, video, media overlays and scripts a reader left out.

### Kashida justification
- `ParagraphFormat.Kashida` (`KashidaLevel.None`, `Low`, `Medium`, `High`): a justified paragraph stretches its Arabic lines
  with tatweels between letters, the rest of the free width going to word spaces. Built on Egami 1.2.0's kashida layout.
- DOCX reads and writes Word's `lowKashida`, `mediumKashida` and `highKashida` alignments; they were read as plain
  justification before.
- PDF exports leave the inserted tatweels out of the text, so copied and searched text is the words as typed.
- Egap now builds on Egami 1.2.0.

### Comments in PDF
- `PdfExportOptions.Comments = PdfCommentMode.Annotations` writes each comment as a markup annotation: a Highlight over the
  commented text's lines (a Text note where its range is empty) with author, date, text and a popup; replies as Text
  annotations with `/IRT`; resolved comments with a `Completed` review state, or left out with `IncludeResolvedComments = false`.
  Every annotation prints and has an appearance (PDF/A-2b and later hold), and tagged output nests each, popups too, in an
  `Annot` element (PDF/UA-1 holds).
- PDF import reads a highlight's comment onto the words it covers, keeps reply chains and reads the `Completed` state as
  `Comment.Done`, so DOCX to PDF to DOCX keeps author, date, text, range, replies and resolved state.
- `PdfCommentMode.Margin` prints comments beside each page, as Word prints markup: the paper size stays, the content is
  drawn smaller, each thread is a balloon beside its line (pushed down on collision) with a line to it, and
  balloons that do not fit go to a Comments list at the end with their page numbers. Links and bookmarks follow the
  smaller page; form fields with this mode throw an `ArgumentException`. Tagged output makes each balloon a `Note`.
- The margin looks like LibreOffice's: the commented words are shaded in their author's colour, each author has a colour
  for shading, balloon and line, the author and date sit under the comment's text, and a dashed line runs from an arrow
  under the comment's first character, under its line and straight to the balloon. Balloons are centred on their line and
  move up as well as down to make room, so they stay beside the text they belong to. As in Word, the page shrinks to 76 %
  and each reply has a balloon of its own under the comment it answers.
- Tagged output gives every `Note` element the `ID` PDF/UA asks for, footnotes included.
### Hybrid PDF
- `PdfExportOptions.EmbedSource` and `PdfConvertOptions.EmbedSource` embed a DOCX of the document as the PDF's source (an
  associated file at the catalog's `/AF`, `AFRelationship /Source`). PDF/A-1 and PDF/A-2 throw an `ArgumentException`;
  PDF/A-3 and PDF/A-4f output stays valid.
- `PdfToDocument` and `Document.LoadPdf` open a hybrid PDF's own document instead of analysing its pages when the copy is
  marked as the source, is a DOCX, was embedded by Egap and the PDF has no later revision; otherwise they analyse the
  pages and warn with `PdfToDocumentWarningKind.EmbeddedSourceSkipped`. `PdfToDocumentOptions.EmbeddedSource` is `Prefer`
  (the default), `Ignore` or `Require` (throws a `DocumentException` without a trusted copy).

### Floating tables and frames
- `TableFormat.Position` (`TablePosition`: anchors, alignment or offsets, distances from the text, `AllowOverlap`) makes a
  floating table: placed like a floating picture, text wrapping on the side with more room, and continuing at the top of
  the next page's body when it does not fit, header rows repeated and rows splitting between their lines. The text after a
  table that breaks follows it on the page where it ends, unless `AllowTextAfterFloatingTableBreak`;
  `DoNotBreakWrappedTables` keeps it whole, and `AllowOverlap = false` moves it below the floating tables before it.
- `ParagraphFormat.Frame` (`FramePosition`) makes an old-style Word frame: the paragraph, with the ones after it that share
  the frame, is placed by the same rules and never split. A frame with `DropCap.Drop` or `DropCap.Margin` is a drop cap
  beside the next paragraph.
- DOCX reads and writes `w:tblpPr`, `w:tblOverlap` and `w:framePr` through the model; a missing horizontal anchor is the
  text's, as Word reads it. Floating tables and frames inside cells, headers, footers, notes and text boxes are laid out
  in the text.
- HTML reads `float: left` and `float: right` on a table as a floating table and writes it back; the report API's
  `TableBuilder.Floating` floats a report table.
- A table nested in a cell now breaks between its rows when the cell breaks across pages, instead of moving whole.
- Text that wraps around a float now honours a page or column break that ends its paragraph.

### Word compatibility options
- `DocumentSettings.WordCompatibility` names the Word compatibility options layout acts on, each a flag that follows
  `CompatibilityMode` unless the file or code sets it: `AllowSpaceOfSameStyleInTable`,
  `DoNotUseIndentAsNumberingTabStop`, `SplitPageBreakAndParagraphMark`, `OverrideTableStyleFontSizeAndJustification`,
  `EnableOpenTypeFeatures`, `DoNotBreakWrappedTables`, `AllowTextAfterFloatingTableBreak` and `TableIndentFromCellText`.
  `OtherSettings` lists the options read but not acted on, and `ResetToModeDefaults` forgets the set values.
- DOCX reads the flags from `w:compat` and writes the ones set in code, in schema order; options read from a file go back
  unchanged. A new document writes Word 2013's four compatibility settings.
- Layout follows the flags: files older than Word 2010 keep the table style's font size and alignment over an 11 or 12
  point default paragraph style and are shaped without the runs' OpenType features, as Word does. Contextual spacing now
  applies in table cells and in flex and grid items as in the body, unless `AllowSpaceOfSameStyleInTable` is on in a cell.
  Floating tables use `DoNotBreakWrappedTables` and `AllowTextAfterFloatingTableBreak` once they are laid out as floats.

### Scanned pages
- `Document.LoadPdfAsync` and `PdfToDocument.ConvertAsync` run scanned pages through `PdfToDocumentOptions.OcrEngine`, so
  their text becomes paragraphs instead of a picture; `PdfToDocumentOptions.Ocr` sets the languages, resolution and the
  rest. The sync `LoadPdf` and `Convert` keep a scanned page as a picture, as before.
- `PdfToDocumentWarningKind.OcrFailed` when the engine fails on a page, which stays a picture.

## Egap.Documents 2.1.0 (2026-10-22)

### Reports in code
- `Report.Create` builds a document in code (`Egap.Documents.Reports`): pages with size and margins whose `Header()`,
  `Content()` and `Footer()` return the containers to fill; containers with box, alignment, text style and paging settings; and text with spans and page
  numbers, pictures, barcodes, columns, rows (flex), grids, tables with repeating header and footer rows, rules, page
  breaks, form fields and reusable `IComponent`s. `TextStyle` chains are immutable and shared; named styles are
  character styles in the document. The same report saves as PDF, DOCX and HTML.
- A report lays out strictly with portable fonts. `Document.DefaultLayoutOptions` holds that, and is used wherever a
  layout or export is asked for without options.
- `ShowPreview()` sends a document's pages, drawn by Egap's renderer, to the egap-preview tool on this machine
  (`PreviewOptions`: port, resolution, layout options, name); it returns false when the tool is not running.

### Flex and grid layout
- `FlexContainer` and `FlexItem`: items in a row or a column that grow and shrink to share the space, wrap onto more
  lines, and line up by `FlexLayout`'s justify and align settings and gaps. Layout breaks pages between lines.
- `GridContainer` and `GridItem`: column and row tracks in points, per cent, fractions or sized to their content
  (`GridTrack`, `GridTrackSize`), items placed by line, span or named area, the rest by automatic placement, dense or not.
  Layout breaks pages between rows and keeps rows an item spans together.
- `BoxStyle` draws a box around a container, an item or a group of blocks (`ContentControl.Box`): margins, padding,
  borders, background, rounded corners (`BoxCorners`), a shadow (`BoxShadow`), width and least height. A boxed group
  breaks across pages, drawn open at the break. `LayoutAlignment` names the alignments.
- A flex line or grid row too tall for the room left breaks inside its items, between lines of text and between table
  rows, each item's part open at the break; a line or row that does not start before the foot of the page moves on whole.
- Layout gives `ContainerBox` and `ItemBox` boxes for them; `DocumentVisitor` has start and end methods for each.
- DOCX saves a container as a borderless table with the items in its cells, spans and merged cells for a grid, and a
  boxed group as a one-cell table, with the items' backgrounds, borders and padding. Plain text lists the items' text,
  and tagged PDF tags a container and each item as a `Div`.

### Line spacing
- `LineSpacingRule.AtLeastCentered`: at least the given height, the extra space shared above and below the text as CSS's
  line-height shares it. DOCX saves it as at least.

### Shapes and text boxes
- `Shape.CornerRadius`, `Shape.Shadow`, `Shape.TextInsets` and `Shape.FitToText`: rounded rectangles of any radius, a
  blurred shadow, a text box's own insets, and a text box that takes the size of its text. DOCX reads and writes them
  (the roundRect adjustment, an outer shadow, the body insets and shape auto-fit). A rounded rectangle without a radius
  is drawn with Word's default corners instead of square ones.

### Speed
- A generated report lays out, exports and saves faster: table cells, paragraphs and the table style levels a cell takes
  from its style are resolved with fewer allocations, a paragraph keeps its laid-out text and its widths for the next pass,
  and tables, flex and grid containers keep their plans from one pass to the next.
- An SVG picture drawn on every page, such as a logo or a barcode in a header, is read and drawn once; a PDF writes it once
  as a form and shows it on every page.

### Fixes
- DOCX: Word 2010 run properties are written in the schema's order, text effects such as `w14:shadow` before font
  features such as `w14:numForm`, so Word's validator no longer reports an unexpected element in a saved file.

## Egap.Preview 2.1.0 (2026-10-22)

The first release, at the version every Egap package now shares.

### A live preview tool
- `egap-preview`, a dotnet tool, shows documents on a local web page and reloads it when new pages arrive: the pages a
  program sends with `ShowPreview()`, so a report run under `dotnet watch` follows every edit, or a DOCX file, drawn
  again whenever it is saved; HTML and Markdown are shown from code with their add-on and `ShowPreview()`. A strict layout's failure shows on the page. It listens on 127.0.0.1
  only, port 12501 unless `--port` says otherwise, refuses requests from other web pages, and needs nothing but Egap's packages.

## Egap.Documents.Html 2.1.0 (2026-10-22)

### CSS layout
- `display: flex` and `display: grid` read into flex and grid containers with their items, instead of stacked blocks
  with a warning: direction, wrapping, grow, shrink, basis, order, justify and align settings, gaps, track lists with
  `fr`, `minmax()`, `fit-content()` and `repeat()`, named areas, line and span placement, and automatic placement.
- A block with `border-radius` or `box-shadow` becomes a group with a box: background, borders, padding, rounded
  corners and the first outer shadow, drawn around its blocks.
- `position: absolute` and `fixed` boxes become text boxes floating in front of the text, placed by `top`, `right`,
  `bottom` and `left`, instead of staying in the flow with a warning; a fixed box shows on every page.
- HTML writing writes flex and grid containers, boxed groups and floating text boxes back as the same CSS.

### Closer to browsers
- `line-height` shares its extra space above and below the text, as browsers do, instead of putting it all above.
- A table keeps the space above it; a cell's top and bottom borders add to its height (half of each where borders
  collapse); an empty box with a border (a rule) is as thin as its border; and a page break before or after a table, a
  flex or grid container or a box breaks there.
- A flex or grid item keeps its bottom margin and its last child's, as browsers keep them inside the item.

### Fixes
- A bookmark or a footnote mark inside a hyperlink no longer writes a link inside the link, which HTML does not allow and
  which made browsers end the link early. The bookmark is written as `<span id>`, and the note mark keeps its id without a
  link of its own.

## Egap.Documents.Markdown 2.1.0 (2026-10-22)

### Flex and grid containers
- Flex and grid containers are written as their items' content in order, with a warning.

## Egap.Pdf 2.1.0 (2026-10-22)

From this release every Egap package shares one version, so Egap.Pdf moves from 1.5.0 to 2.1.0 with Egap.Documents. Nothing
was removed or changed in a way that breaks code: 2.1.0 is 1.5.0 plus what is below.

### Speed
- Content streams write coordinates faster, with the same text as before.

### Separations and ink coverage
- `PdfPage.RenderSeparations` renders a page as ink plates, one per process and spot ink, with a multi-ink renderer:
  overprint, overprint mode, knockout and blend modes act on the inks. `PdfSeparations` measures total ink coverage
  (`MaxCoverage`, `ShareOver`, `CoveragePerPlate`) and draws a heat map (`CoverageMap`). `PdfSeparationOptions` sets the
  press profile and which spot inks get plates.
- Preflight's ink check: `PdfPrintProfile.MaxInkCoverage` is measured on each page's plates and reported.

### Colour conversion
- `PdfColorConverter.Convert` converts a document's RGB, calibrated, Lab and ICC-based colours into a print profile
  (FOGRA39 or the output intent by default) through Egami's colour engine: colour operators, images, shadings, patterns,
  soft masks, Type 3 glyphs and annotations. CMYK and spot colours are kept; `Spots` converts spots and `RetargetCmyk`
  moves CMYK between press profiles. Black and gray text and thin rules go on black ink alone by default.
- `PdfDocument.ConvertToGray` now runs on the same conversion pass, and also converts the page's transparency group space.

### PDF/X
- `PdfXConverter.Check` and `Convert` for PDF/X-1a, X-3, X-4 and X-6 (X-1a and X-3 only without transparency), and checks
  for X-4p, X-5g, X-5pg, X-5n, X-6p and X-6n: output intent, trim and bleed boxes, identification and XMP, `/Trapped`, fonts,
  colour spaces against the output intent, transparency, encryption, external content, transfer functions, annotations
  in the print area, actions and optional content. Reports are `PdfAReport`s.
- `PdfOutputCondition` names registered print conditions (FOGRA39 with Egami's profile, FOGRA51, FOGRA52, GRACoL 2013,
  SWOP 2013, newspaper). A converted document saves whole, unencrypted, as its version's PDF version.

### Overprint preview
- `PdfRenderOptions.SimulateOverprint` renders a page as it prints: through its ink plates, proofed back to sRGB through
  the press profile, so overprint and spot colours show as on press.

## Egap.Documents 2.0.0 (2026-10-21)

### Docs
- A migration guide, "Moving to Egap.Documents 2.0", maps old packages and namespaces to new ones; the packages page,
  getting started, the flow documents and PDF conversion guides and the package READMEs describe the four packages.
- Each document format has its own page (DOCX, HTML, Markdown, plain text, Docling JSON) with its options, under a new
  Document formats section. The guides are grouped by package in alphabetical order, with an index page, and the
  cookbook's recipes moved to the end of their guides.

### Markdown and HTML move out
- Breaking: Markdown is now the Egap.Documents.Markdown package. Add it, and call `MarkdownFormat.Register()` where
  `Document.Load`, `Document.Save` or `PdfConvert.FromFile` should handle Markdown.
- Breaking: HTML is now the Egap.Documents.Html package, and Egap.Documents no longer depends on Egami.Css. Add it, and
  call `HtmlFormat.Register()` where `Document.Load`, `Document.Save`, `PdfConvert.FromFile` or a `PageBand.Html` band
  outside `PdfConvert.FromHtml` should handle HTML. Without it they throw a `NotSupportedException` that names the package.

### Formats
- Breaking: `Document.Load` and `Document.Save` read and write HTML and Markdown only after `HtmlFormat.Register()` and
  `MarkdownFormat.Register()`. Without the call they throw a `NotSupportedException` that names the package and the call.
- Breaking: a `.txt` file loads as plain text, one paragraph per line, instead of as Markdown. Text without an extension
  that does not start with a tag still loads as Markdown.
- `Document.Identify` tells PDF, DOCX, HTML, Markdown, plain text and Docling JSON apart without loading the file and
  returns a `DocumentFormatKind`.
- `TextFormat.Parse` and `TextFormat.Load` read plain text: a paragraph per line, tabs and form feeds kept as tabs and
  page breaks.
- `Document.Load` reads PDF (as `PdfToDocument` does) and Docling JSON, and `Document.Save` writes `.pdf` (as `SaveAsPdf`
  does).
- Each core format reads as members of `Document`: `Document.LoadDocx`, `SaveAsDocx`, `Document.LoadText`,
  `Document.ParseText`, `ToText`, `SaveAsText` and `Document.LoadPdf`, forwarding to `DocxFormat`, `TextFormat` and
  `PdfToDocument`. `TextFormat.ToText(document)` still works.

### Egap.Pdf.Conversion folded in
- Breaking: everything Egap.Pdf.Conversion held now ships in Egap.Documents, which references Egap.Pdf: PDF export
  (`SaveAsPdf`, `ToPdf`, `PdfExportOptions`), `PdfConvert`, PDF to document (`PdfToDocument`), layout analysis
  (`PdfLayoutAnalyzer`), tagging (`PdfAutoTagger`), `TableCsv`, `PageBand` and `HtmlStamp`. These types move from
  namespace `Egap.Pdf.Conversion` to `Egap.Documents.Pdf`; the Docling types (`DoclingJson`, `DoclingJsonOptions`,
  `DoclingImage`, `DoclingImageMode`) move to `Egap.Documents`. Replace the package reference and the using line.
  Egap.Pdf.Conversion gets no new version.

### Barcodes
- `DocumentBuilder.InsertBarcode` writes a barcode as an SVG picture, drawn as vectors by layout and PDF export, with a PNG
  stand-in for Word.
- `Picture.Fallback` holds a raster stand-in for an SVG picture; DOCX reads and writes Word's SVG pictures (the SVG in an
  extension beside its PNG) with it.

### Form controls
- HTML inputs, check boxes, radio buttons, selects and text areas are read as inline content controls holding their values,
  instead of being dropped.
- `ContentControlProperties.Items` holds a drop-down list's or combo box's items, read from and written to DOCX;
  `RadioGroup` ties check boxes into a set of options.

### Text options
- `RunFormat.WordSpacing`, `Overline` and `Features` (any OpenType feature on or off, `FontFeatures.Parse("liga=0, tnum")`),
  and `ParagraphFormat.WordBreak` (normal, break all, keep all, anywhere), laid out and drawn.
- HTML reads and writes them as `word-spacing`, `text-decoration: overline`, `font-feature-settings`,
  `font-variant-ligatures`, `font-variant-numeric`, `word-break` and `overflow-wrap`; DOCX keeps ligatures, number forms
  and spacing, stylistic sets and contextual alternates.

### Paging groups
- `ContentControl.Paging` (`GroupPaging`) keeps a group of blocks together, starts it on a new page when too little room is
  left (`EnsureSpace`), never splits it (`ShowEntire`) or cuts it where its page ends (`StopPaging`).
  `DocumentBuilder.StartGroup` and `EndGroup` make groups; HTML `break-inside: avoid` on a box of several blocks makes one.
- Content controls inside headers, footers, table cells and text boxes are now laid out; before, their blocks were left out.
- `GroupPaging.ScaleToFit` draws a group smaller (a `ScaledBox`) when that makes it fit where it starts.
- `ParagraphFormat.MaxLines` clamps a paragraph with an ellipsis (HTML `-webkit-line-clamp`); `RowFormat.IsFooter` repeats a
  table's last rows at the bottom of each page it continues from; `PageSetup.BalanceColumns` evens out the columns of a
  section's last page.

### Margin boxes
- `Section.MarginBoxes` holds content for the sixteen page margin boxes of CSS (`MarginBoxPosition`: the corners and
  three boxes along each edge), for every page or only the first, with PAGE and NUMPAGES fields for page numbers.
  `DocumentBuilder.MoveToMarginBox` writes into one. Layout draws them in the margins beside the headers and footers.
- HTML reads and writes `@page` margin boxes (`@bottom-center { content: "Page " counter(page) " of " counter(pages) }`),
  `@page :first` included. DOCX writes the top and bottom boxes as a three-part table in the header or footer, and
  `DocxFormat.Save` now returns a warning for the corner and side boxes it leaves out.
- HTML running elements: an element with `position: running(name)` leaves the body and shows in the margin boxes whose
  content is `element(name)`.
- PAGE, NUMPAGES and SECTIONPAGES fields in headers, footers and margin boxes follow their `\#` number format and `\*`
  formats such as roman numerals.

### Tables of contents
- `DocumentBuilder.InsertTableOfContents` writes a TOC field and builds it; `Field.Update` recomputes one field.
- PAGEREF fields show the page their bookmark is on, filled by layout, so a table of contents gets its page numbers.
- HTML `<nav data-toc>` is read as a table of contents field.

### Mail merge
- `Document.FillMergeFields` fills MERGEFIELD fields from an `IMergeData` record with their `\#`, `\@`, `\*`, `\b` and
  `\f` switches, then works out IF fields; fields without a value are removed with a `MergeFieldsRemoved` warning.
  `MailMergeOptions` sets the culture and can remove paragraphs left empty.
- `MergeData` makes records from dictionaries, rows with column names and objects (trimming-safe), with dotted names for
  nested records.
- Repeated regions, between `TableStart:Name` and `TableEnd:Name` merge fields (rows of one table, or blocks of one story)
  or in a table row of `Name.Field` fields, nested and reading what a record lacks from the record around it; a region
  with no records is removed with a warning.
- `Document.MailMerge` makes one document per record, lazily; `MailMergeAll` makes one document of all records, separated
  by `MailMergeOptions.Separator`, with warnings through `OnWarning`.

### Fixes
- HTML: a space after an inline element at the start of a paragraph (`<b>ACME</b> Ltd`) was lost.
- HTML: the `<title>` and the author meta element are read into the document properties, as the writer writes them.
- DOCX: a name or text holding characters XML cannot (such as a control character in an HTML id) no longer fails the
  save; those characters are left out.
- Layout: a page larger than 14 400 points on a side (PDF's limit) is laid out at that size instead of running out of
  memory.

### Strict layout and portable fonts
- `LayoutOptions.Strict` throws a `LayoutException` naming the node, the page and the `LayoutProblem` (text or content
  running past its area, a missing glyph, a font with no stand-in) instead of degrading.
- `FontSettings.Portable` uses only embedded fonts and the bundled substitutes, so layout and, with a deterministic save,
  the PDF bytes are the same on every machine.

### Form fields
- `PdfExportOptions.FormFields` turns HTML form controls and DOCX content controls (plain text, date, drop-down list, combo
  box, check box) into PDF form fields at their laid-out place, named by the control's name or tag, with its value.

### One-line conversions
- `PdfConvert` converts HTML, Markdown, DOCX and image files to PDF in one call, with the page size, margins, PDF/A level and
  tagging as options. HTML and Markdown read their images from their own folder only.
- `PdfStamp.Html` makes a stamp of laid-out HTML, such as a seal or a letterhead.

### Headers and footers
- `PdfConvertOptions.Header` and `Footer` put a `PageBand` on every page in place of the input's own: text at the left,
  middle and right (`PageBand.Text`), or HTML styled with the page's own style sheets (`PageBand.Html`), with the
  placeholders `{page}`, `{total-pages}`, `{label}`, `{date}`, `{time}`, `{title}` and `{file}`.
- Margin boxes are tagged as artifacts in tagged PDF, as headers and footers are.
- `PdfConvertOptions.TableOfContents` builds a table of contents from the headings, with or without page numbers, at
  HTML's `<nav data-toc>`, a Markdown `[TOC]` paragraph or the start; its entries link to the headings.

## Egap.Documents.Html 2.0.0 (2026-10-21)

### Trimming and Native AOT
- The package is marked trimmable and AOT compatible: a Native AOT app that uses all of it, with AngleSharp, publishes
  without a trim or AOT warning and runs.

### A package of its own
- HTML reading and writing moves out of Egap.Documents into this package, with the CSS cascade (Egami.Css), `@page` rules
  and margin boxes. `HtmlFormat`, `HtmlLoadOptions` and `HtmlSaveOptions` keep their names and namespace
  (`Egap.Documents`), and `HtmlStamp` keeps `Egap.Documents.Pdf`, so code compiles once the package is added.
- `HtmlFormat.Register()` lets `Document.Load`, `Document.Save` and `PdfConvert.FromFile` handle `.html` files and
  `PageBand.Html` bands.
- HTML as members of `Document`: `Document.ParseHtml`, `Document.LoadHtml`, `ToHtml` and `SaveAsHtml`.
  `HtmlFormat.ToHtml(document)` still works.
- `PdfConvert.FromHtml` and `PdfStamp.Html` come from this package as extension members, so the calls compile unchanged.
  `PdfConvert.FromHtml` lays out HTML bands without `Register()`.

### AngleSharp
- HTML is parsed by [AngleSharp](https://github.com/AngleSharp/AngleSharp) (MIT) instead of Egap's own tokenizer and tree
  builder, which are gone, with the entity table. The package depends on AngleSharp 1.8.5 or later. AngleSharp fetches
  nothing: images and style sheets still come only through `HtmlLoadOptions.ResourceResolver`.
- `HtmlLoadOptions.Encoding` is now the fallback for bytes without a byte order mark or a meta charset, as its
  documentation said; before, it also overrode a meta charset.
- Pages nested more than 4,096 elements deep, which only hostile input has, are read with the deeper start tags left out
  and all text kept, so they take no longer to read than a flat page.
- Loading speed against Egap.Documents 1.x's own parser, same machine and session: within 2 % for text and 1 KB
  pages, 11 % faster for 900 KB pages read from bytes and up to 6 % slower for 45 KB ones, with 1 to 2 % less memory.

## Egap.Documents.Markdown 2.0.0 (2026-10-21)

### Trimming and Native AOT
- The package is marked trimmable and AOT compatible: a Native AOT app that uses all of it, with Markdig, publishes
  without a trim or AOT warning and runs.

### A package of its own
- Markdown reading and writing moves out of Egap.Documents into this package. `MarkdownFormat`, `MarkdownLoadOptions`,
  `MarkdownSaveOptions`, `MarkdownExtensions`, `MarkdownImage` and `MarkdownImageMode` keep their names and namespace
  (`Egap.Documents`), so code compiles once the package is added.
- `MarkdownFormat.Register()` lets `Document.Load`, `Document.Save` and `PdfConvert.FromFile` handle `.md` files.
- Markdown as members of `Document`: `Document.ParseMarkdown`, `Document.LoadMarkdown`, `ToMarkdown` and `SaveAsMarkdown`.
  `MarkdownFormat.ToMarkdown(document)` still works.
- `PdfConvert.FromMarkdown` comes from this package as an extension member, so the call compiles unchanged.

### Markdig
- Markdown is parsed by [Markdig](https://github.com/xoofx/markdig) (BSD-2-Clause) instead of Egap's own parser, which is
  gone. The package depends on Markdig 1.4.1 or later. Every CommonMark 0.31 and GFM table, strikethrough and autolink spec
  example still reads as before; GitHub's email autolinks and parentheses in links are added on top of Markdig's.
- Markdown nested hundreds of levels deep (quotes, lists or brackets), which Markdig refuses, is read as plain text with a
  `FormattingDropped` warning.
- The writer puts a list item's first block on the marker line, such as a code fence right after `1.`, and writes a
  no-break space at the start of a line as `&#160;`, so other readers read the output as meant.
- Loading speed against Egap.Documents 1.x's own parser, same machine and session: 1 KB files take 22 % longer (94 to
  115 us) with 13 % less memory; 45 KB files 2 % longer with 11 % less memory; 900 KB files 4 % longer with 2 % more
  memory. Design Q7 accepts up to 25 %.

## Egap.Pdf 1.5.0 (2026-10-19)

### Barcodes
- `PdfStamp.Barcode` stamps any symbol of Egami.Barcodes (QR, Data Matrix, PDF417, Aztec, Code 128, Code 39, ITF, EAN and
  UPC) as vector paths in the stamp's colour. Egap.Pdf now depends on Egami.Barcodes.

### Page ranges and units
- `PdfPageRange.Parse` reads page choices such as `"1,3,5-10,z"`, with `r` counting from the end, `:odd` and `:even`, and
  `x` to leave pages out. `ExtractPages` and `PdfStamp.PageRange` take one; `Resolve` turns one into page indices.
- `Length` holds a size in points made from millimetres, centimetres, inches or points (`Length.Mm(20)`, `Length.Parse("2cm")`).
  It converts to and from points without a cast, so it works wherever a size in points is asked for.

### Placeholders
- One set of placeholder names for page furniture: `{page}`, `{total-pages}`, `{label}`, `{date}`, `{time}`, `{title}` and
  `{file}`, each with an optional format. Stamps take them, `{pages}` still works, and `{{` writes a brace.
  `PdfPlaceholders.Fill` fills them in any text.

### Find text
- `FindText` on a document or a page finds a phrase or a regular expression, with case and whole-word options and a page
  range. Each match gives its page, text, glyphs and a quadrilateral per line; phrases are found across line breaks within
  a paragraph.

### Redact and replace text
- `RedactText` redacts every match of a phrase or regular expression for real in one call; `MarkRedactions` adds the marks
  without applying them. Redaction marks already in the document are left alone.
- `ReplaceText` replaces a phrase or a regular expression (with `$1` groups) in the match's own font, size, colour and
  rendering mode. A match whose font lacks a glyph for the new text is left as it was with a `TextNotReplaced` warning, or
  written in a fallback font when one is given.

### Form fields in code
- `PdfForm` adds text fields, check boxes, radio groups, combo boxes, list boxes, push buttons and signature fields, with
  options for value, length, flags, tooltip, colours and border, and appearances drawn for each. Dotted names make parent
  fields.

### E-invoices
- `PdfInvoice.Embed` makes a Factur-X (ZUGFeRD 2.1 and later) e-invoice: the XML attached as `factur-x.xml` or
  `xrechnung.xml` with the relationship its profile asks for, the document converted to PDF/A-3, and the Factur-X extension
  schema in the XMP. `PdfInvoice.Read` reads Factur-X and ZUGFeRD 1.0 to 2.3 invoices back.
- `Attachments.Add` takes a `PdfAttachmentRelationship` and lists the file among the document's associated files.

### Docs
- A cookbook of short recipes (merge, page numbers, signing, redacting a phrase, an HTML invoice as Factur-X PDF/A-3), and a
  PKCS#11 sample in the signatures guide for keys on smart cards and HSMs.

### Fixes
- Redaction, PDF/A conversion and text search on a document that was drawn on since it was last saved first write the font
  subsets the drawing used, so glyph positions and fonts are right.
- Redaction removes a covered image whole when it cannot be decoded or is too large to decode, instead of throwing or
  taking minutes.
- `PdfInvoice.Read` skips an attachment whose stream cannot be decoded.

### Images and page files
- `PdfDocument.FromImages` makes a page per image: JPEG files are embedded as they are stored, and each frame of a TIFF or
  GIF gets its own page. Pages take the image's size at its resolution, or fit a page size within a margin.
- `RenderPagesToFiles` writes pages as PNG, JPEG, WebP, TIFF or other image files, named by a pattern such as
  `"page-{page:00}.png"`.

## Egap.Pdf 1.4.1 and Egap.Documents 1.1.1 (2026-10-18)

- The bundled substitute fonts (Liberation Sans, Serif and Mono, Carlito, Caladea) now come from Egami's
  [Egami.Fonts.Substitutes](https://www.nuget.org/packages/Egami.Fonts.Substitutes) 1.0.0 instead of Egap.Fonts. The fonts are
  the same files, so output does not change.
- Egap.Fonts is deprecated and gets no new versions. If you used `Egap.Fonts.StandardFonts`, reference Egami.Fonts.Substitutes
  and use `Egami.Fonts.Substitutes.SubstituteFonts`, which has the same members. Code that reached Egap.Fonts only through
  Egap.Pdf or Egap.Documents needs the same change, since they no longer bring it in.

### Fixes
- Markdown images that an image resolver supplies take their own size, at 96 pixels an inch, instead of none, so they show
  when the document is laid out.
- Page tree repair never takes the catalog for a page, and finds pages by scanning only where it would also accept them
  as kids of a tree. A file whose catalog named itself as the page tree no longer breaks a linearized save, and pages of a
  damaged file no longer go missing after an extract, merge and rewrite.
- Outline repair cuts a chain of items where it reaches the catalog, a page or a page tree node, instead of writing outline
  links into it.

## Egap.Pdf 1.4.0 (2026-10-18)

### PDF tools
- Optimize: presets Lossless (default), Print, Ebook and Screen; image downsampling and re-encoding (JPEG, Flate, CCITT G4),
  lossless JPEG optimization, duplicate and font merging, font subsetting, and a savings report.
- Imposition: N-up, booklet, poster tiling, grid and fit to page size.
- Stamping: text, image and page stamps; page numbers, headers and footers, Bates numbering and watermarks as removable
  pagination artifacts.
- Compare: a word-level text diff with page alignment, a visual diff of rendered pages, and a marked-up copy.
- Clean-up: grayscale conversion, blank page removal, deskew of scanned pages, text to outlines.

### Fixes
- Page tree repair skips objects that are plainly not pages, such as outline items or annotations listed among a damaged
  file's pages, instead of turning them into pages. A rewrite of such a file no longer breaks its outline.
- On macOS, verifying a signature whose certificate has an unreadable public key reports the signature invalid instead of
  throwing.
- `PdfPageSize.ToString()` no longer overflows the stack.

## Egap.Pdf 1.3.0 (2026-10-16, not published)

- Signatures: PAdES B-B to B-LTA, deferred and certification signatures, timestamps, and verification with a report.
- Redaction that removes text, paths and image pixels for real; sanitizing of hidden data.
- PDF/A creation, conversion and checks (1b to 4f), basic PDF/UA, tagged PDF, linearized saves, an invisible OCR text layer
  from hOCR or ALTO.

## Egap.Pdf 1.2.0 (2026-10-16, not published)

- Rendering to rasters, onto any Egami canvas or to a display list: transparency, all shading types, patterns, layers,
  annotations, and Egap.Fonts substitutes for fonts that are not embedded.

## Egap.Pdf 1.1.0 (2026-10-13, not published)

- Content streams parsed, walked and rewritten; drawing on pages through an Egami canvas with embedded font subsets; fonts
  read; text extracted in reading order; images listed, decoded and replaced.

## Egap.Pdf 1.0.0 (2026-10-13, not published)

- Document model: pages, labels, outlines, destinations, metadata (Info and XMP), attachments, layers, annotations, forms
  (XFA data included); merge and split.

## Egap.Pdf 0.1.0 (2026-10-12, not published)

- Reading, damaged and encrypted files included (RC4 and AES, revisions 2 to 6), into a lazily loaded object graph with
  change tracking; incremental and full saves, object streams, AES-256 encryption.

## Egap.Documents 1.1.0 (2026-10-18)

- Images in Markdown output through a resolver or a folder beside the file; EMF and WMF pictures as PNG or SVG.
- Page drawing and PDF export: a picture used on many pages, such as a logo in a header, is embedded once; SVG pictures
  are drawn as vectors.
- Builds on 1.0.0 (2026-10-17, not published): one document model for DOCX, DOTX, DOCM, HTML and Markdown, with styles,
  lists, tables, fields, comments and tracked changes; find, replace and a document builder; page layout with floats,
  columns, headers, footers and footnotes, drawn on any Egami canvas.

## Egap.Pdf.Conversion 1.1.0 (2026-10-18)

- Renamed from Egap.Pdf.Layout, with its namespaces (`Egap.Pdf.Layout` is now `Egap.Pdf.Conversion`). Breaking, before the
  first release.
- Tables from tagged PDFs such as Word's come back with merged and empty cells, tables split across pages joined, and
  tables nested in cells.
- Builds on 1.0.0 (2026-10-17, not published): documents saved as PDF with links, outline and tags; PDF pages analysed into
  blocks, reading order, headings, lists, tables and figures and converted back into documents; auto-tagging; DoclingDocument
  JSON and table CSV output.

## Egap.Fonts 1.0.0 (2026-10-18)

- Liberation Sans, Serif and Mono, Carlito and Caladea (SIL OFL 1.1) as metric-compatible substitutes for Helvetica,
  Arial, Times, Times New Roman, Courier, Courier New, Calibri and Cambria, found by name or alias.
