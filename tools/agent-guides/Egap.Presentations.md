# Egap.Presentations: guide for coding agents

Egap.Presentations loads PowerPoint files (PPTX, PPTM, POTX, POTM, PPSX, PPSM, transitional or Strict; PowerPoint
97-2003 PPT, PPS and POT, read only) and OpenDocument presentations (ODP, OTP, FODP, read and written), makes new ones, reads and edits their slides, layouts, masters, shapes, tables, notes, comments, sections, transitions, animations
and properties, opens and writes encrypted files, and saves them with everything the model does not hold kept as it was.

Namespace: `Egap.Presentations`, with `Egap.Documents` for `DocumentException`, `ThemeColor` and `ThemeFont`, and
`Egami.Pixels` for theme colours (`Rgba8`).

{{shared}}

## Entry points

- `Presentation.Load(path | stream, PresentationLoadOptions)` (`Password` for an encrypted file), `Presentation.Create()`
  (16:9, eleven layouts) and `presentation.Save(path | stream, PresentationSaveOptions)` (`Format`, `Password`); a path's
  extension picks the kind, a stream gets `presentation.Format` (settable).
- OpenDocument: `Presentation.Load("talk.odp")` (ODP, OTP, FODP, encrypted with `Password`) gives `Format` `Odp`, `Otp`
  or `Fodp`; the reader (`Odp/OdpReader.cs`, `OdpShapes*.cs`, `OdpText.cs`, `OdpCharts.cs`) translates the ODF into an
  in-memory PPTX package, so the deck then behaves as a PPTX one. Any deck saves as ODP, OTP or FODP (a path's extension
  or `Format`; `Password` encrypts ODP and OTP, and throws for FODP): the writer (`Odp/OdpWriter*.cs`) writes every style
  out in full, as PowerPoint does, and writes charts as ODF chart objects (`Odp/OdpChartWriter.cs`, with a picture of each) and SmartArt, WordArt warps and ink as pictures drawn by the renderer.
- PowerPoint 97-2003: `Presentation.Load("old.ppt")` (PPT, PPS, POT, found by the `PowerPoint Document` stream) gives a
  deck whose `Format` is `Pptx`; the reader (`Ppt/PptFile.cs` for user edits and the persist directory, `PptReader.cs`,
  `PptShapes.cs` for OfficeArt shapes, `PptText.cs`, `PptRoundTrip.cs` for the PresentationML copies newer PowerPoint
  keeps beside the records) builds an in-memory PPTX package. It saves as PPTX or ODP; Egap does not write PPT (a `.ppt` path throws). Tables
  (`PptTable.cs`), media links and animations (`PptTiming.cs`, time nodes to `p:timing`) are read; an RC4 CryptoAPI
  encrypted PPT opens with `PresentationLoadOptions.Password` (`PptFile.cs`, `PptCrypt.cs`). Tests write small PPT files
  with `tests/Egap.Presentations.Tests/PptBuilder.cs` (`Password`, `Table`, `Sound`, `Movie`, `Animations`), encrypted
  ones with `PptEncryptor.cs`.
- `presentation.SetModifyPassword`, `HasModifyPassword`, `VerifyModifyPassword`; `presentation.Properties` (`Title`,
  `Author`, `Company`, `SetCustom`); `presentation.SlideShow` (`Type`, `Loop`, `UseTimings`).
- `slide.Transition` (`SlideTransition(type) { AdvanceAfterMilliseconds = ... }`, null removes),
  `slide.Timing.Effects`, `slide.RemoveAnimations()`, `RemoveAnimations(shape)`.
- `presentation.Slides.Add(layout)`, `Insert`, `Remove`, `RemoveAt`, `Move`; `master.GetLayout(SlideLayoutType.Title)`.
- `presentation.Slides.Duplicate(slide)`; `Slides.Import(otherSlide, SlideImportOptions)` and `ImportRange` (`Formatting`
  `UseDestination` or `KeepSource`, `IncludeNotes`, `IncludeComments`); `presentation.SetSlideSize(size, SlideScaling.Fit)`.
- `slide.Shapes.AddShape(preset, transform, text)`, `AddTextBox`, `AddPicture(bytes)`, `AddGroup`, `AddConnector`,
  `AddTable(rows, columns, transform)`, `Remove`.
- `shape.InheritedPlaceholder`, `shape.EffectiveTransform`; `frame.Table` (`Cell(r, c).Text`, `AddRow`, `Merge`);
  `slide.NotesText`; `presentation.CommentAuthors.Add`, `slide.Comments.Add`, `comment.Reply`;
  `presentation.Sections.Add`, `MoveSlide`.
- Content: `slide.FindPlaceholder(PlaceholderType.Title)`, `SetPlaceholderText`, `FillPlaceholder(placeholder, bytes |
  rows, columns | chart)`; `presentation.Replace(find, replacement, FindOptions)` and `Find` (or with a `Regex`),
  slides and notes; `picture.ReplaceImage(bytes)`, `shape.Decorative`.
- Charts: `frame.Chart` (Egap.Documents' `Chart`: `Series[i].Values.SetNumbers`, `Categories.SetText`,
  `Plots[0].ChangeType`), `slide.Shapes.AddChart(Chart.Create(...), transform)`; the embedded workbook follows on save.
- Autofit: `textBody.Autofit` (`TextAutofit`), `Fit()`, `FontScale`, `LineSpacingReduction`; `presentation.FitText()`.
- `presentation.Slides` (`[0]`, `FindById`), `SlideMasters` (each with `Layouts`, `Theme`, `ColorMap`), `SlideSize`
  (settable, `SlideSize.FromPoints`), `NotesSize`.
- `Slide`: `Layout`, `Master`, `SlideId`, `Hidden`, `NotesPartName`, `ColorMap`, `ColorMapOverride`, `Shapes`.
- `slide.Shapes` holds `SlideShape`s: `AutoShape` (`PresetGeometry`, `TextBody`), `PictureShape` (`GetImageData`),
  `GroupShape` (`Shapes`, `ChildArea`), `ConnectorShape` (`Start`, `End`) and `GraphicFrame` (`Kind`). Each has `Id`,
  `Name`, `Description`, `Placeholder` and `Transform`.
- `TextBody.Paragraphs`, `TextParagraph.Runs`, `TextRun.Text` (settable, keeps the run's formatting).
- `slide.Render(SlideRenderOptions)` (`Dpi`, `Width`, `Fonts`, `Date`) gives a `Raster<Rgba8>`; `slide.Draw(canvas)` draws
  onto any Egami.Drawing `Canvas`, one unit to the point. Layouts, masters and notes pages have the same members.
- Output: `presentation.SaveAsPdf(path | stream, PresentationPdfOptions)` (`Content` slides, notes pages or handouts,
  `SlidesPerPage`, `IncludeHiddenSlides`, `Bookmarks`, `Links`, `Tagged`, `UniversalAccessibility`, `Conformance`);
  `slide.SaveAsImage(path)` (format by extension, `.svg` too), `SaveAsSvg(stream)`; `slide.RenderNotesPage`,
  `DrawNotesPage`; `presentation.RenderHandoutPage(index, HandoutOptions)`, `DrawHandoutPage`, `GetHandoutPageCount`;
  `PresentationSaveOptions.Thumbnail`. The exporter is `Drawing/PresentationPdfExporter.cs`, handout geometry
  `Drawing/Handouts.cs`.
- As a document: `presentation.ToDocument(PresentationDocumentOptions)` (`IncludeNotes`, `IncludeHiddenSlides`), or
  `PresentationDocument.Register()` then `Document.Load("talk.pptx")`: a section per slide, for DOCX, HTML, Markdown and
  RAG chunks. The writer is `Bridge/SlideDocumentWriter.cs`.
- Drawing covers tables (deck and built-in table styles, `Drawing/TableStyles.cs`), charts (Egap.Documents' renderer),
  SmartArt (its stored drawing), equations, ink (`InkShape`, `Drawing/Ink.cs`), embedded fonts and WordArt
  (`Drawing/TextEngine.Warp.cs`, warps generated by `tools/gen-preset-text-warps.py`); not OLE objects.
- Shapes draw through Egap.Documents' shared DrawingML painter (`src/Egap.Documents/DrawingML`): fills, patterns,
  gradients, picture fills and adjustments, effects, bevels and lines live there, so a change shows in Word documents
  too. Check DOCX renders against main when changing it.

## Samples

Read a deck:

{{snippet guides/presentations.md#Presentations}}

Change and save:

{{snippet guides/presentations.md#Loading and saving}}

Edit shapes:

{{snippet guides/presentations.md#Shapes}}

Build a deck:

{{snippet guides/presentations.md#Building a deck}}

Duplicate, import and resize slides:

{{snippet guides/presentations.md#Copying slides and changing the slide size}}

Tables:

{{snippet guides/presentations.md#Tables}}

Fill placeholders, find and replace:

{{snippet guides/presentations.md#Filling and editing content}}

Charts:

{{snippet guides/presentations.md#Charts}}

Autofit:

{{snippet guides/presentations.md#Autofit}}

Passwords and file kinds:

{{snippet guides/presentations.md#Passwords and file kinds}}

Draw slides as pictures:

{{snippet guides/presentations.md#Drawing slides}}

Transitions and animations:

{{snippet guides/presentations.md#Transitions and animations}}

PDF, pictures, notes pages and handouts:

{{snippet guides/presentations.md#PDF, pictures, notes pages and handouts}}

Decks as documents:

{{snippet guides/presentations.md#Decks as documents}}

## Common mistakes

- Expecting `Transform` on a placeholder. A placeholder that takes its position from its layout has a null `Transform`;
  use `EffectiveTransform`, or `InheritedPlaceholder` for the layout's placeholder.
- Treating sizes as points. `ShapeTransform` and `SlideSize` are in EMUs (914,400 to the inch, 12,700 to the point);
  `XPoints`, `WidthPoints` and `FromPoints` convert.
- Setting a run's text to change a whole shape's text. `TextBody.Text` replaces every paragraph; `TextRun.Text` one run.
- Holding table rows or cells across `AddRow`, `RemoveColumn` and the like; read them from the table again.
- Catching the wrong exception. A file that is not a presentation throws `DocumentException` from `Egap.Documents`; a
  missing or wrong password `DocumentPasswordException` (check `WrongPassword`).
- Saving a `.pptm` to a `.pptx` path and expecting the macros: the extension picks the kind, and a kind without macros
  leaves the VBA project out.
- Building a new `SlideTransition` to change one setting of a loaded one; that drops its sound and effect settings. Use
  `slide.Transition with { ... }`.
- Expecting a save to keep the encryption. Without `PresentationSaveOptions.Password` the file is written unencrypted.
- Setting `SlideSize` to change the slide shape and expecting the content to follow; it does not. Use
  `SetSlideSize(size, SlideScaling.Fit)`.
- Copying slide XML between decks by hand. `Slides.Import` copies the parts the slide uses and renames relationships
  safely; a slide part alone opens in PowerPoint only after a repair.
- Saving a deck loaded from ODP to a stream without `PresentationSaveOptions.Format` and expecting PPTX: `Format` is still
  `Odp`, so it saves as ODP. Pass `Format = PresentationFormat.Pptx` or a `.pptx` path.
- Reading LibreOffice's or OpenOffice's source to fix the ODP reader or writer. Work from the OpenDocument specification
  only.
- Opening an encrypted ODP in PowerPoint or LibreOffice to check it. Check it by reading it back with Egap.
- Calling `Document.Load` on a deck without `PresentationDocument.Register()`; it throws `NotSupportedException`.
- Expecting hidden slides in a PDF or handout. They are left out, as PowerPoint does; set `IncludeHiddenSlides`.
- Drawing onto a pixel canvas without scaling it. `Draw` works one canvas unit to the point; scale the canvas by
  dpi / 72 first, or call `Render`, which does.
- Editing a chart's cached values and leaving the workbook stale. Change charts through `GraphicFrame.Chart`; a save
  writes the values into the embedded workbook. Editing the chart part's XML directly does not.
- Leaving text overflowing after a change in the XML. Model edits are refitted on save; after changing `a:t` elements
  yourself, call `presentation.FitText()`.
- Looking for a slide's placeholder by `Shapes[0]`. Use `FindPlaceholder(type)`, which also restores one the slide lost.
