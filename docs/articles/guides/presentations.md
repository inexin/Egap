# Presentations

Egap.Presentations loads and makes PowerPoint files and lets you read and edit their slides from code: the slide
masters, their layouts and themes, the slides, and the shapes on each, with their ids, names, positions, placeholders and
text, tables, notes, comments and sections, transitions and animations, and the file's properties. It reads
PPTX, PPTM, POTX, POTM, PPSX and PPSM files, in transitional or Strict namespaces, encrypted or not, PowerPoint 97-2003
decks (PPT, PPS and POT) and OpenDocument presentations (ODP, OTP and FODP), which it saves as PPTX. The types are in `Egap.Presentations`.

> [!NOTE]
> [Known limits](#known-limits) lists what Egap.Presentations does not do yet.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
foreach (Slide slide in deck.Slides)
{
    Console.WriteLine($"Slide {slide.SlideId}: layout {slide.Layout?.Name}");
    foreach (SlideShape shape in slide.Shapes)
    {
        string text = shape is AutoShape { TextBody: { } body } ? body.Text : "";
        Console.WriteLine($"  {shape.Id} {shape.Name} {shape.Transform?.XPoints} {text}");
    }
}
```

## Loading and saving

`Presentation.Load` reads a file from a path or a stream. `Save` to a path writes the kind of file its extension names;
`Save` to a stream writes `Presentation.Format`, the kind it was loaded as until you set it (see
[Passwords and file kinds](#passwords-and-file-kinds)). Everything the model does not hold, from charts and fills to notes
pages and parts it has never heard of, is written back as it was: a part the model did not change keeps its bytes, and a part it
changed keeps every element and attribute but the values set. A Strict file stays Strict.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
deck.SlideSize = SlideSize.FromPoints(720, 540);     // 4:3
SlideShape title = deck.Slides[0].Shapes[0];
title.Name = "Main title";
title.Description = "The quarter's headline";
deck.Save("quarterly-4x3.pptx");
```

`Load` reads OpenDocument presentations too: ODP decks, OTP templates and flat FODP files, encrypted or not, found by
their content whatever the extension. Such a deck is a presentation like any other, with its master pages as masters and
layouts and its pages as slides; it draws, exports and converts as a PPTX deck does, and saves as PPTX or ODP (`Save` to
a path ending in .pptx or .odp, or with `PresentationSaveOptions.Format`). Any deck saves as ODP, OTP or FODP, an ODP or
OTP encrypted with a password. The [OpenDocument Presentation](../formats/odp.md) page lists what the reader and the
writer map.

`Load` reads PowerPoint 97-2003 decks too (PPT, PPS and POT), found by their content: the binary records become
PresentationML parts as the deck loads, with the copy of the theme, layouts and newer content PowerPoint 2007 and later keep
beside them, so the deck draws, exports, converts and edits as a PPTX deck does and saves as PPTX or ODP. Egap does not
write PPT. The [PowerPoint 97-2003](../formats/ppt.md) page lists what the reader maps.

```csharp
using Egap.Presentations;

Presentation impress = Presentation.Load("handout.odp");
Console.WriteLine(impress.Format);                   // Odp
impress.Save("handout.pptx");
```

A file that is not a presentation, or one damaged past reading, throws `DocumentException` (from Egap.Documents) with a
message that names the problem and the part. `PresentationLoadOptions.Limits` caps what an untrusted file may make the
reader use; past a limit it throws `DocumentLimitException`.

## Masters, layouts and slides

A presentation has one or more slide masters (`SlideMasters`). Each master has a theme (`PresentationTheme`: twelve
colours and the heading and body fonts), a colour map, and its layouts (`Layouts`). Each slide follows one layout
(`Slide.Layout`, and `Slide.Master` for its master). Slides, layouts and masters all have `Shapes` and a `ColorMap`; a
layout or slide that overrides its master's colour map has it in `ColorMapOverride`. `SlideLayout.LayoutType` says what kind
of layout it is (`SlideLayoutType.Title`, `TitleOnly`, `SectionHeader` and the rest). A slide the presentation lists whose
part is missing from the file is left out of `Slides`.

```csharp
using Egap.Documents;
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
SlideMaster master = deck.SlideMasters[0];
Console.WriteLine($"{master.Theme?.Name}: {master.Theme?.MajorLatinFont} / {master.Theme?.MinorLatinFont}");
foreach (SlideLayout layout in master.Layouts)
{
    Console.WriteLine($"{layout.Name} ({layout.LayoutType})");
}

Slide first = deck.Slides[0];
ThemeColor background = first.ColorMap[ColorMapSlot.Background1];   // Light1, or Dark1 on a dark slide
```

## Shapes

`Shapes` lists a slide's shapes in drawing order, the first at the back. Each is one of:

- `AutoShape`: a shape with a geometry and text (`p:sp`): rectangles, text boxes, placeholders. `PresetGeometry` names
  its preset (`rect`, `ellipse`, `rightArrow`), and `TextBody` has its paragraphs and runs.
- `PictureShape`: a picture; `ImagePartName`, `ImageContentType` and `GetImageData()` give its image.
- `GroupShape`: a group, with its own `Shapes` placed in its `ChildArea`.
- `ConnectorShape`: a line between shapes; `Start` and `End` name the shapes it is attached to.
- `GraphicFrame`: a table, chart, SmartArt diagram or embedded object, kept as it is; `Kind` says which.

`Transform` gives a shape's position, size, rotation and flips in EMUs (914,400 to the inch), with the position and size in
points too; it is null for a placeholder that takes its position from its layout (`EffectiveTransform` follows it there). `Placeholder` gives a placeholder's type
and index, which match it to its layout's placeholder. A shape PowerPoint wrote two ways (`mc:AlternateContent`, for newer
and older readers) is read and changed in the branch Egap understands; the other branch keeps its values.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
Slide slide = deck.Slides[0];
foreach (SlideShape shape in slide.Shapes)
{
    if (shape.Placeholder is { Type: PlaceholderType.Title or PlaceholderType.CenteredTitle } && shape is AutoShape { TextBody: { } body })
    {
        body.Paragraphs[0].Runs[0].Text = "Results for Q3";
    }
}

SlideShape logo = slide.Shapes.FindById(4) ?? throw new InvalidOperationException("No logo");
logo.Transform = ShapeTransform.FromPoints(36, 36, 144, 72);
deck.Save("quarterly.pptx");
```

A run's text is replaced in place, so it keeps its font, size and colour. `TextBody.Text` and `TextParagraph.Text` give the
text with paragraphs ended by `\r` and line breaks as `\v`, as Egap.Documents' text does.

## Building a deck

`Presentation.Create()` makes a new 16:9 presentation with no slides: one slide master with Egap's own theme (Office-like
colours, Calibri Light and Calibri) and the eleven standard layouts, from Title Slide to Vertical Title and Text.
`SlideMaster.GetLayout` finds a layout by its type. `Slides.Add` and `Slides.Insert` add a slide that follows a layout,
with an empty placeholder for each of the layout's but the date, footer and slide number; `Remove`, `RemoveAt` and `Move`
take a slide out or move it, and a removed slide's notes page, comments and the pictures only it used go with it.
Click and hover links to it elsewhere in the deck are removed too; the shapes and text that had them stay.

`Shapes.AddShape` adds a preset shape (`rect`, `roundRect`, `ellipse` and the rest) filled in the theme's first accent
colour, `AddTextBox` a text box, `AddPicture` a PNG, JPEG, GIF, BMP or TIFF picture (an image stored once however often it
is used), `AddGroup` a group to add shapes to, `AddConnector` a line whose `Start` and `End` attach it to shapes, and
`AddTable` a table. Each new shape gets an id no other shape on its slide has. Setting `TextBody.Text` replaces a shape's
text, paragraphs ended by `\r` and line breaks as `\v`, keeping the first run's formatting.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Create();
SlideMaster master = deck.SlideMasters[0];

Slide cover = deck.Slides.Add(master.GetLayout(SlideLayoutType.Title)!);
((AutoShape)cover.Shapes[0]).TextBody!.Text = "Quarterly review";
((AutoShape)cover.Shapes[1]).TextBody!.Text = "Third quarter";

Slide shapes = deck.Slides.Add(master.GetLayout(SlideLayoutType.TitleOnly)!);
((AutoShape)shapes.Shapes[0]).TextBody!.Text = "Process";
AutoShape plan = shapes.Shapes.AddShape("roundRect", ShapeTransform.FromPoints(60, 150, 200, 100), "Plan");
AutoShape ship = shapes.Shapes.AddShape("ellipse", ShapeTransform.FromPoints(500, 150, 160, 100), "Ship");
ConnectorShape arrow = shapes.Shapes.AddConnector(ShapeTransform.FromPoints(260, 200, 240, 0));
arrow.Start = new ShapeConnection(plan.Id, 3);
arrow.End = new ShapeConnection(ship.Id, 1);
shapes.Shapes.AddTextBox(ShapeTransform.FromPoints(60, 300, 400, 40), "Two steps\vfrom idea to customer");
shapes.Shapes.AddPicture(File.ReadAllBytes("logo.png"), ShapeTransform.FromPoints(760, 30, 160, 80));

deck.Save("review.pptx");
```

## Copying slides and changing the slide size

`Slides.Duplicate` adds a copy of a slide just after it, as PowerPoint's Duplicate Slide does, or at the index given. The
copy has its own notes page, comments, charts, diagrams and embedded objects, so changing one leaves the other alone; its
pictures and media are shared, and it follows the same layout.

`Slides.Import` copies a slide from another presentation, at the end or at an index, and `ImportRange` copies several at
once, keeping links between them. Everything the slide uses comes with it: pictures and media (reusing one already in the
deck when the bytes are the same), charts with their workbooks, diagrams, embedded objects, its notes page and its
comments with their authors. `SlideImportOptions.Formatting` says whose look it takes:

- `UseDestination` (the default, as PowerPoint's Reuse Slides): the slide follows this deck's layout of the same type
  and name, then of the same name, then of the same type, then Title and Content.
- `KeepSource`: the slide's layout and master come with it, the master with its theme and only the layouts used. A master
  or layout the deck already has (the same XML, theme and pictures, from an earlier import say) is used instead of a
  second copy.

`IncludeNotes` and `IncludeComments` leave the notes page or the comments behind. Links to slides not imported with the
slide are taken out, keeping their text.

`SetSlideSize` changes the slide size and scales what is on the slides with it. `SlideScaling.Fit` is PowerPoint's Ensure
Fit: each slide's content is scaled by the smaller of the width and height ratios, text sizes, indents and spacing with
it, and centred, so all of it stays on the slide; layouts and masters are stretched to the new size. Making only one side
longer centres the content without scaling it. `Fill` (PowerPoint's Maximize) scales by the larger ratio, `Stretch`
stretches everything each way, and `None` changes the size alone, as setting `SlideSize` does.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("review.pptx");
Presentation appendix = Presentation.Load("appendix.pptx");

Slide copy = deck.Slides.Duplicate(deck.Slides[0]);
copy.Hidden = true;

deck.Slides.ImportRange(appendix.Slides, new SlideImportOptions { Formatting = SlideFormatting.KeepSource, IncludeComments = false });

deck.SetSlideSize(new SlideSize(9_144_000, 6_858_000), SlideScaling.Fit);   // 4:3
deck.Save("review-4x3.pptx");
```

## Placeholders and inheritance

A placeholder on a slide takes what it does not set itself from the matching placeholder on its layout, and that one from
the master's. `InheritedPlaceholder` gives the placeholder one step up: for a slide's placeholder the layout's with the same
index, or else the same type; for a layout's, the master's of the same type, a centred title taking the master's title and
the content kinds (subtitle, content, table, chart, picture) its body. `EffectiveTransform` is where the shape is drawn: its
own `Transform`, or the first one up the chain.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
foreach (SlideShape shape in deck.Slides[0].Shapes)
{
    SlideShape? fromLayout = shape.InheritedPlaceholder;
    Console.WriteLine($"{shape.Name}: drawn at {shape.EffectiveTransform}, own {shape.Transform}, from {fromLayout?.Owner.Name}");
}
```

## Tables

`GraphicFrame.Table` gives a table frame's table: its `Columns` (grid widths), `Rows` (heights) and their `Cells`, one per
grid column. A merged block shows the text of its top left cell: `ColumnSpan` and `RowSpan` give its size, and the cells
it covers say so with `IsCoveredHorizontally` and `IsCoveredVertically`; `Origin` finds the cell whose text a block shows.
`InsertRow`, `AddRow`, `InsertColumn`, `AddColumn`, `RemoveRow` and `RemoveColumn` change the grid and keep merges whole,
`Merge` and `Split` merge cells and split them again, and `StyleId` names the table style.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Create();
Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!);
((AutoShape)slide.Shapes[0]).TextBody!.Text = "Sales";

SlideTable table = slide.Shapes.AddTable(3, 3, ShapeTransform.FromPoints(60, 150, 600, 120)).Table!;
string[] header = ["Region", "Q2", "Q3"];
for (int column = 0; column < 3; column++)
{
    table.Cell(0, column).Text = header[column];
}

table.Cell(1, 0).Text = "North";
table.Cell(2, 0).Text = "South";
table.AddRow().Cells[0].Text = "Total";
table.Merge(3, 1, 1, 2).Text = "Up 12 % on the half";
deck.Save("sales.pptx");
```

## Filling and editing content

`Slide.FindPlaceholder` finds a slide's placeholder by type, and by index when a layout has more than one of a type: a
title also finds a centred title, and a body a content placeholder. When the slide has none but its layout does, the slide
gets an empty one, as PowerPoint's Reset does. `SetPlaceholderText` sets the text, keeping the look the layout gives it.
`FillPlaceholder` puts a picture, a table or a chart where the placeholder was, as inserting one into it does in
PowerPoint: a picture in a picture placeholder is cropped to fill its box, in any other it fits inside, centred; a table
or chart fills the box. What takes the placeholder's place keeps its id, name and position.

`Presentation.Find` and `Replace` search the text of every slide and notes page, inside groups, table cells and SmartArt,
by text with `FindOptions` (match case, whole words) or by a `Regex`. A replacement that spans runs takes the first run's
formatting; a match over a field (a slide number or date) is left alone. A `\v` in a replacement becomes a line break. `Slide.Find` and `Replace` search one slide.

`PictureShape.ReplaceImage` shows another image in a picture and keeps its position, size, crop and effects, as Change
Picture does. `Description` is the alternative text, and `Decorative` marks a shape screen readers pass by.

Setting a table column's `Width` or a row's `Height`, or adding or removing rows and columns, keeps the frame's size the
sum of the grid, as PowerPoint keeps it.

```csharp
using Egap.Documents;
using Egap.Presentations;

Presentation deck = Presentation.Load("template.pptx");
Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TwoObjects)!);
slide.SetPlaceholderText(PlaceholderType.Title, "Quarterly results");

SlideShape left = slide.FindPlaceholder(PlaceholderType.Body, 1)!;
slide.FillPlaceholder(left, File.ReadAllBytes("team.jpg")).Description = "The sales team";

SlideShape right = slide.FindPlaceholder(PlaceholderType.Body, 2)!;
SlideTable table = slide.FillPlaceholder(right, 3, 2).Table!;
table.Cell(0, 0).Text = "Region";
table.Cell(0, 1).Text = "Sales";

deck.Replace("{{year}}", "2026");
deck.Replace(new System.Text.RegularExpressions.Regex(@"Q[1-4] 2025"), m => m.Value.Replace("2025", "2026"));
deck.Save("results.pptx");
```

## Charts

`GraphicFrame.Chart` is a chart frame's chart in Egap.Documents' chart model, the one Egap.Spreadsheets and Word documents
use: its plots, series, values, categories, axes, titles and formats. Change it in place. `ChartPlot.ChangeType` changes a
plot's type within its family (column, bar, line, area and radar; pie and doughnut). `Shapes.AddChart` adds a copy of a
chart made with `Chart.Create` or taken from elsewhere, and `FillPlaceholder` puts one in a placeholder's place. A chart
copied within one presentation keeps its pictures and drawings.

PowerPoint keeps a chart's data in a workbook inside the deck, which Edit Data opens. On save, Egap writes the chart's
values into it: series without cells get them in PowerPoint's layout (categories down column A, each series' name at the
top of its own column and its values under it), references whose values grew or shrank are grown or cut from where they
start, and a table over the data grows with it. A chart linked to a workbook outside the deck is left to that workbook.

```csharp
using Egap.Documents.Charts;
using Egap.Presentations;

Presentation deck = Presentation.Load("results.pptx");
GraphicFrame frame = deck.Slides[1].Shapes.OfType<GraphicFrame>().First(f => f.Chart is not null);
ChartSeries sales = frame.Chart!.Series[0];
sales.Categories.SetText(["Q1", "Q2", "Q3", "Q4"]);
sales.Values.SetNumbers([12.5, 14.1, 13.8, 16.0]);
frame.Chart.Plots[0].ChangeType(ChartType.Line);

Chart made = Chart.Create(ChartType.Column);
made.Plots[0].Series.Add([3, 5, 4], ["North", "South", "West"], "Units");
deck.Slides[2].Shapes.AddChart(made, ShapeTransform.FromPoints(60, 120, 480, 300));
deck.Save("results.pptx");
```

## Autofit

`TextBody.Autofit` says what a shape does when its text does not fit: nothing, shrink the text on overflow, or resize the
shape to the text. It reads the shape's own setting or else its placeholder's on the layout and master; setting it
writes the shape's own. PowerPoint works out the shrink when the text changes and stores it in the file, and other
programs draw the text at the stored scale. `TextBody.Fit` does what PowerPoint does: it measures the text as it is drawn
and stores the font scale (`FontScale`, in PowerPoint's steps of 7.5 % down to 25 %) and line spacing cut
(`LineSpacingReduction`, up to 20 %) that make it fit, or sets the shape's height to its text. Text changed through the
model (`Text`, `Replace`, `SetPlaceholderText`) is fitted on save; `Slide.FitText` and `Presentation.FitText` fit every
shape, for text changed in the XML or a deck saved by a program that does not fit text.

```csharp
using Egap.Documents;
using Egap.Presentations;

Presentation deck = Presentation.Load("agenda.pptx");
AutoShape body = (AutoShape)deck.Slides[0].FindPlaceholder(PlaceholderType.Body)!;
body.TextBody!.Text = string.Join(ControlChar.ParagraphBreak, Enumerable.Range(1, 12).Select(i => $"Item {i}"));
body.TextBody.Fit();
Console.WriteLine($"Drawn at {body.TextBody.FontScale:P1}, line spacing cut {body.TextBody.LineSpacingReduction:P0}");

AutoShape note = deck.Slides[0].Shapes.AddTextBox(ShapeTransform.FromPoints(60, 400, 300, 20), "A note that grows");
note.TextBody!.Autofit = TextAutofit.ResizeShape;
deck.Save("agenda.pptx");
```

## Notes, comments and sections

`Slide.NotesText` gets and sets the speaker's notes; setting it on a slide without notes makes a notes page, and a notes
master when the presentation has none. `Slide.Notes` is the notes page itself.

`Slide.Comments` lists a slide's comment threads, each with its `Replies`. Both kinds are read: the modern, threaded
comments of PowerPoint for Microsoft 365 and the older kind. Comments need an author from
`Presentation.CommentAuthors.Add`; new comments are modern unless the presentation has authors of the older kind only
(`CommentAuthors.WritesModern`). `Comments.Add` starts a thread, `SlideComment.Reply` answers it and `Comments.Remove`
takes a comment (with its replies) away.

`Presentation.Sections` groups the slides in named runs, as PowerPoint's slide sorter shows them. `Sections.Add(name)` adds
a section at the end, `Add(name, slide)` one starting at a slide, `MoveSlide` moves a slide into a section, and `Remove`
merges a section's slides into the one before it. Slides added, moved and removed stay in step with their sections;
`Slides.Add` puts its slide in the last one.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("review.pptx");
Slide cover = deck.Slides[0];
cover.NotesText = "Welcome everyone.\rKeep this under a minute.";

CommentAuthor reviewer = deck.CommentAuthors.Add("Ada Example", "AE");
CommentAuthor author = deck.CommentAuthors.Add("Bob Example", "BE");
SlideComment question = cover.Comments.Add(reviewer, "Should the date be on the cover?");
question.Reply(author, "Added it to the subtitle.");

SlideSection opening = deck.Sections.Add("Opening");     // the first section takes every slide
SlideSection detail = deck.Sections.Add("Detail", deck.Slides[1]);
opening.Name = "Introduction";
Console.WriteLine($"{detail.Name}: {detail.Slides.Count} slides");
deck.Save("review.pptx");
```

## Passwords and file kinds

`PresentationLoadOptions.Password` opens an encrypted presentation, by agile encryption (PowerPoint 2010 and later) or
standard encryption (PowerPoint 2007). A missing or wrong password throws `DocumentPasswordException`, whose
`WrongPassword` tells the two apart. `PresentationSaveOptions.Password` encrypts the file it saves, with agile encryption
(AES-256 and SHA-512, as PowerPoint writes it); without one, a save writes the file unencrypted, even when it was loaded
encrypted.

An agile-encrypted file may hold no integrity record. It opens, and `ToDocument`'s warnings, and those of `Document.Load`,
hold `ConversionWarningKind.IntegrityNotChecked`. `Presentation.Load` itself reports no warnings.

The password to modify is not encryption: PowerPoint opens the file read-only unless you give it. `SetModifyPassword` sets
it (a salted SHA-512 hash, as PowerPoint 2013 and later write it) or removes it with null, `HasModifyPassword` tells whether
there is one and `VerifyModifyPassword` checks one.

Saving as another kind, with `PresentationSaveOptions.Format`, the extension of the path, or `Presentation.Format`, changes
the main part's content type: a presentation becomes a template (`.potx`) or a show (`.ppsx`), which PowerPoint opens
straight into the slide show. Saving a deck with macros (`.pptm`, `.potm`, `.ppsm`) as a kind without them leaves its VBA
project and the parts only it uses out of the file; the presentation keeps them, so a later save with macros has them
again.

```csharp
using Egap.Documents;
using Egap.Presentations;

try
{
    Presentation deck = Presentation.Load("board.pptx", new PresentationLoadOptions { Password = "open sesame" });
    deck.SetModifyPassword("editors only");
    deck.Save("board-show.ppsx", new PresentationSaveOptions { Password = "open sesame" });
    deck.Save("board-template.potx");
}
catch (DocumentPasswordException e) when (e.WrongPassword)
{
    Console.WriteLine("That is not the password.");
}
```

## Transitions and animations

Egap keeps transitions and animations and lets you edit them; it does not play them.

`Slide.Transition` is the slide's transition, or null when it has none: its `Type` (the effects of PowerPoint 2007, 2010
and 2013, and Morph), `Speed` or `DurationMilliseconds`, `Direction`, `AdvanceOnClick` and `AdvanceAfterMilliseconds`, and
the `SoundName` of a sound it plays. Setting it replaces the transition and null removes it. Effects newer than PowerPoint
2007, and durations, are written as PowerPoint writes them, with a fade for older readers. Change a transition you read
with a `with` expression, so that its sound and the effect's own settings stay. A transition given to another slide brings
its sound.

`Slide.Timing` lists the slide's animation effects in the order the show plays them: the shape each animates, its kind
(`Entrance`, `Exit`, `Emphasis`, `MotionPath` and the rest), PowerPoint's preset number and variant, what starts it, its
delay and duration, and for an effect a click on a shape starts, that shape. The timing tree itself is kept whole.
`RemoveAnimations()` removes all of a slide's animations and `RemoveAnimations(shape)` those of one shape (and of the
shapes in it, for a group). Removing a shape removes its animations too.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("pitch.pptx");
foreach (Slide slide in deck.Slides)
{
    slide.Transition = slide.Transition is { } transition
        ? transition with { AdvanceAfterMilliseconds = 5000 }
        : new SlideTransition(SlideTransitionType.Fade) { AdvanceAfterMilliseconds = 5000 };
    foreach (AnimationEffect effect in slide.Timing.Effects)
    {
        Console.WriteLine($"{effect.Trigger} {effect.PresetClass} {effect.PresetId} on shape {effect.ShapeId}");
    }
}

deck.Slides[0].RemoveAnimations();
deck.Save("pitch-timed.pptx");
```

## Properties and show settings

`Presentation.Properties` holds the file's title, subject, author, keywords, comments, category, who saved it last and
when it was made, saved and printed, the company and manager, and custom properties by name (`GetCustom`, `SetCustom`,
`CustomNames`). The names follow `DocumentProperties` in Egap.Documents. They are read from the file each time and written
into it when set, so everything else in those parts stays as it was. Egap does not change the saved date on a save.

`Presentation.SlideShow` is how the show runs: `Type` (a speaker, a reader in a window, or a kiosk, which loops by
itself), `Loop`, `UseTimings`, `ShowNarration` and `WithoutAnimations`.

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("lobby.pptx");
deck.Properties.Title = "Welcome";
deck.Properties.Company = "Example Ltd";
deck.Properties.SetCustom("Screen", "Lobby");
deck.SlideShow.Type = SlideShowType.Kiosk;
foreach (Slide slide in deck.Slides)
{
    slide.Transition = new SlideTransition(SlideTransitionType.Push) { AdvanceAfterMilliseconds = 8000, AdvanceOnClick = false };
}

deck.Save("lobby.ppsx");
```

## Drawing slides

`slide.Render()` draws a slide as an Egami `Raster<Rgba8>`, 96 dots per inch unless `SlideRenderOptions` sets `Dpi` or
`Width`; `slide.Draw(canvas)` draws it onto any Egami.Drawing `Canvas` instead, such as an SVG or PDF page, one unit to
the point. Layouts, masters and notes pages draw the same way.

```csharp
using Egami;
using Egami.Pixels;
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
SlideRenderOptions options = new() { Width = 1920, Date = new DateTime(2026, 11, 28) };
for (int i = 0; i < deck.Slides.Count; i++)
{
    using Raster<Rgba8> picture = deck.Slides[i].Render(options);
    picture.Save($"slide-{i + 1}.png");
}
```

What is drawn:

- The background (the slide's, its layout's or its master's, colours worked out through the colour map), then the master's
  and layout's own shapes unless the slide hides them (`showMasterSp`), then the slide's shapes, back to front.
- Shapes with their preset or custom geometry and theme style references; fills: solid, gradient (linear, scaled, and
  circle, rectangle and shape paths from their focus), the 54 preset patterns as PowerPoint's bitmaps laid on the page,
  pictures (stretched, cropped or tiled) and group fills spanning the group; colour changes such as luminance, tint, shade,
  saturation, alpha, complement, inverse and grey.
- Outlines with their width, caps, joins, preset and custom dashes, compound lines (double, thick-thin, thin-thick,
  triple), arrowheads, and gradient or pattern fills.
- Effects: outer shadows with their alignment, scale and skew, the 20 preset shadows, inner shadows, glow, reflection,
  soft edges, blur and the theme's effect styles; top bevels lit by the light rig with their material. Extrusion and
  camera turns are drawn flat, as the shape's front face.
- Pictures with their outline, effects and bevel, their cropping, stretching and tiling, and their colour changes
  (grayscale, black and white, duotone, colour change and replace, brightness and contrast, HSL, tint, transparency). A
  picture with an artistic effect is drawn as PowerPoint stored it, with the effect applied.
- Text with everything a placeholder inherits from its layout, master and the master's text styles: insets, anchoring,
  columns, vertical text, rotation, the stored autofit scale, alignment, indents, line and paragraph spacing, tab stops,
  right-to-left paragraphs, bullets (characters, automatic numbers, pictures), fonts by script, bold, italic, underline
  styles, strikethrough, superscript and subscript, capitals, character spacing, kerning, solid and gradient text fills,
  outlines, highlights, hyperlink colours, and slide number and date fields. An empty placeholder draws no text. Text
  in a flipped group is not mirrored; a group flipped top to bottom turns it upside down.
- Tables with their cell fills, borders, margins and text, merged cells, and their table style: the deck's own or one of
  PowerPoint's built-in styles, with the parts the table turns on (header and total rows, first and last columns, banded
  rows and columns). A table that names no style has a thin grid and no fill, as in PowerPoint. Turned text in a cell
  wraps within the row's height and does not stretch the row.
- Charts, drawn by Egap.Documents' chart renderer; SmartArt diagrams, from the drawing PowerPoint stores with them;
  equations in text; ink, with each stroke's colour, width, tip and transparency, highlighters at half strength; video and
  audio as their poster pictures.
- WordArt: text with a preset text warp (`a:prstTxWarp`) bent to the warp's paths, all 40 that ECMA-376 defines.
- Fonts embedded in the deck (`p:embeddedFontLst`), used before the fonts `SlideRenderOptions.Fonts` names.

`SlideRenderOptions.Fonts` sets where fonts come from and what stands in for missing ones, as Egap.Documents'
`FontSettings` does; `Date` the date that date fields show, today when it is null. Lines are spaced as PowerPoint spaces
them, 1.2 times the font size at single spacing.

## PDF, pictures, notes pages and handouts

`presentation.SaveAsPdf` writes the slides to PDF as PowerPoint's Save as PDF does: a page per slide, text kept as text in
embedded font subsets, links on runs and shapes as link annotations (web addresses and jumps to other slides), and the
slide titles as bookmarks. `PresentationPdfOptions.Content` picks notes pages or handouts instead; hidden slides are left
out unless `IncludeHiddenSlides` is set. `Tagged`, `UniversalAccessibility` (PDF/UA-1) and `Conformance` (PDF/A) make a
tagged PDF: a section per slide with its title as a heading, text shapes as paragraphs, pictures, tables and charts as
figures with their alternative text, and backgrounds and the master's shapes as artifacts.

```csharp
using Egap.Pdf;
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
deck.SaveAsPdf("quarterly.pdf");
deck.SaveAsPdf("quarterly-notes.pdf", new PresentationPdfOptions { Content = PresentationPdfContent.NotesPages });
deck.SaveAsPdf("quarterly-handout.pdf", new PresentationPdfOptions
{
    Content = PresentationPdfContent.Handouts,
    SlidesPerPage = 3,
    UniversalAccessibility = true,
    Language = "en-US",
});
```

`SaveAsImage` writes a slide as a picture in the format its extension names, PNG, JPEG, WebP, TIFF or any other raster
format Egami writes, or SVG; `SaveAsSvg` writes SVG to a stream. `RenderNotesPage` and `RenderHandoutPage` draw a notes
page or a handout page as a picture, and `DrawNotesPage` and `DrawHandoutPage` onto any canvas. Handouts show 1, 2, 3, 4,
6 or 9 slides to a page, each numbered under it, three to a page with lines for notes, laid out by the deck's handout
master or PowerPoint's standard one.

```csharp
using Egami;
using Egami.Pixels;
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
deck.Slides[0].SaveAsImage("title.png", new SlideRenderOptions { Width = 1920 });
deck.Slides[0].SaveAsImage("title.svg");

using Raster<Rgba8> notes = deck.Slides[0].RenderNotesPage();
notes.Save("title-notes.png");

HandoutOptions handout = new() { SlidesPerPage = 6 };
for (int page = 0; page < deck.GetHandoutPageCount(handout); page++)
{
    using Raster<Rgba8> picture = deck.RenderHandoutPage(page, handout);
    picture.Save($"handout-{page + 1}.png");
}

// A thumbnail of the first slide for file browsers, written into the file.
deck.Save("quarterly.pptx", new PresentationSaveOptions { Thumbnail = true });
```

## Decks as documents

`presentation.ToDocument()` makes an Egap.Documents `Document` of a deck, so a deck can be written as DOCX, HTML, Markdown
or text, compared with `DocumentComparer` and cut into chunks for search and RAG like any other document. Each slide is a
section: its title as a Heading 1 (or "Slide n" when it has none), then its content in reading order, the placeholders by
type (title, subtitle, then the rest by index) and the other shapes top to bottom and left to right, groups taken apart.

- Text keeps its paragraphs, and its bullets and numbering as lists at their levels, with bold, italic, underline,
  strikethrough, superscript, subscript, line breaks and web links; an equation becomes its text in a line. A numbered
  list keeps its letters, roman numerals or digits, its punctuation and its first number (numbering in another script or
  shape is written with digits, with a warning), and goes on after a sublist.
- Tables keep their merged cells (none wider than the table) and their header row.
- Pictures keep their crop and their alternative text; a picture in a format a document cannot hold leaves its alternative text as a
  caption, with a warning.
- A chart becomes its title as PowerPoint shows it ("Chart Title" or the series name when the file asks only for a
  title), as a caption, and a table of its data: a row per category (numbers and dates as their number format shows
  them), a column per series. The table takes the first 255
  series, stops its rows where the [drawn chart](charts.md#drawing) stops its points, and has no rows when the chart
  holds no points. A table holds about a million cells at most and a deck's chart tables two million together; a table cut
  short is reported as a warning.
- SmartArt becomes its text, as a bulleted list: the diagram's tree in its order, each node and assistant at its level.
- The notes follow each slide under a Notes heading (Heading 2), in the `Slide Notes` paragraph style.

Dates, footers and slide numbers are left out, and so are the master's and layout's own shapes; hidden slides are left out
unless `IncludeHiddenSlides` is set. Embedded objects (OLE) and media are reported as warnings.

```csharp
using Egap.Documents;
using Egap.Presentations;

Presentation deck = Presentation.Load("quarterly.pptx");
Document document = deck.ToDocument(out IReadOnlyList<ConversionWarning> warnings, new PresentationDocumentOptions
{
    IncludeNotes = false,
    IncludeHiddenSlides = true,
});
document.SaveAsDocx("quarterly.docx");
foreach (ConversionWarning warning in warnings)
{
    Console.WriteLine(warning.Message);
}
```

`PresentationDocument.Register()` lets `Document.Load` read decks (PPTX, PPTM, PPSX, PPSM, POTX and POTM, PPT, PPS and
POT, and ODP, OTP and FODP, encrypted ones with `DocumentLoadOptions.Password`), as `ToDocument` writes them with its
default options. Call it once at startup; `Document.Identify` tells a deck by its `ppt/` parts as `DocumentFormatKind.Pptx`,
a PowerPoint 97-2003 deck by its `PowerPoint Document` stream as `DocumentFormatKind.Ppt`, and an OpenDocument
presentation by its mimetype or root element as `DocumentFormatKind.Odp`.

```csharp
using Egap.Documents;
using Egap.Presentations;

PresentationDocument.Register();
Document talk = Document.Load("talk.pptx");
talk.Save("talk.md");     // with Egap.Documents.Markdown registered
```

## Decks from PDFs

`Presentation.FromPdf` makes a deck of a PDF's pages, a slide each, from a `PdfDocument`, a path or a stream. The slides
take the first page's size as it is shown (its rotation applied); a page of another size is scaled to fit and centred. On
each slide, in the order the page paints them:

- the page's colour, and an image painted first over the whole page (such as a scan), are the slide's background when
  they are opaque, unclipped and unblended; whatever is painted over them is drawn over it;
- each stored image is a picture with its bytes kept (a JPEG stays a JPEG; other images become PNG with their soft masks
  as transparency; a JPEG with a `/Decode` array that changes its samples is decoded to PNG too), turned, flipped, see-through and cropped to the page and to rectangular clips as it is drawn; an image
  under another clip or a blend mode is a picture of the page over the part that shows;
- painted paths are shapes: rectangles, rounded rectangles, ellipses and lines as preset shapes, anything else as a
  freeform, with their fill and outline: colours through the PDF's colour spaces (spot colours and ICC ones too) and
  their alpha, outline widths, dashes, caps and joins; a shape a clip hides is left out, and one a clip or blend mode
  changes in a way shapes cannot hold is a picture;
- axial shadings, and radial ones centred in their shape, are gradient fills, whether painted with `sh` through a clip or
  as a shading pattern; a tiling pattern that is one of PowerPoint's own preset patterns (a two-colour tile as PowerPoint
  writes its pattern fills to PDF) is that preset in its colours;
- a figure the layout analysis finds (a chart or drawing of many paths, shadings and images) is a group of those shapes,
  each still editable, in the order the page paints them, when it has no more than `MaxFigureShapes` parts (1000 by
  default). A larger figure is one picture of the page over its box, without its text: SVG, which scales cleanly, with a
  PNG beside it at `FigureResolution` (200 dpi by default) for viewers without SVG. A drawing shapes cannot hold (a
  blend mode or soft mask, a clip of another shape that cuts it, a pattern of another kind, a nonzero fill PowerPoint
  would fill otherwise, or one of more than 20,000 parts) is a PNG picture of its box. A slide that needs more than 64
  such drawn pictures has its drawings as one picture; past 64 clipped or blended images, the rest are placed as stored.
  A slide holds no more than 2,000 shapes, counting those in groups,
  so PowerPoint stays quick: past that its largest figures are pictures, and if the shapes outside figures are still too
  many, the page's drawings are one picture under the text;

and over all of them the text, in text boxes that do not wrap: one per block of text (and per table cell, figure label and
stray line), its lines broken where the PDF breaks them and set at the PDF's own spacing, left, centred or right as they
stand. Runs keep the font (its name mapped to one an editor knows, as PDF to Word maps it), size, bold, italic, colour,
underline and strikethrough drawn as lines under or through the text, superscript and subscript, the alpha of see-through
text, and a character spacing
that makes each line as wide as in the PDF; a gap far wider than a space is a tab. List markers become bullets and
numbering, turned text keeps its angle, and invisible text (an OCR layer) stays invisible. Link annotations become
hyperlinks on their text: a web link, or a jump to the slide of the page a link goes to.

A table the layout analysis finds is a PowerPoint table when the page draws it with rules or cell shading: a column and
row for each of its grid's, set where the page's rules and fills lie, cells merged as they span, each cell's lines as
paragraphs set in from the cell's sides as on the page, the rules along the cells' edges as their borders and the
rectangles that cover whole cells as their fills (translucent fills laid over each other become the one colour they
make). Its rules and fills are then not shapes of their own, but for a fill with a picture or drawing over it, which
stays a shape under them. Text that only lines up in a grid, such as boxes each drawn
round with an outline, stays in text boxes, and so does a table inside a cell or with turned text. `Tables = false` makes
every table text boxes over its drawn rules, as before.

A scanned page (no text, one image over most of it) has no text to take. `Presentation.FromPdfAsync` reads such pages
with an OCR engine first (`OcrEngine`, with `Ocr` for its options, as PDF to Word and Excel read scans): their text is in
text boxes over the scan, invisible, so it can be found, copied and edited while the slide still shows the scan.
`FromPdf` leaves scans as pictures.

`EmbedFonts = true` embeds the TrueType and OpenType programs of the fonts the text is set in, as PowerPoint's Embed
fonts does, so the slides show them where they are not installed. PDFs mostly hold subsets of their fonts, only the
characters they use, so text typed later may fall back to another font; fonts a PDF carries as Type 1 or bare CFF are not
embedded. Of several subsets of one font, the one with most of the slides' characters is embedded, with a warning when
none has them all. The deck can be saved as ODP too (`PresentationFormat.Odp`), which keeps all but the embedded fonts.

```csharp
using Egami.Ocr;
using Egap.Documents;
using Egap.Pdf;
using Egap.Presentations;

using PdfDocument pdf = PdfDocument.Open("report.pdf");
Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions
{
    Pages = PdfPageRange.Parse("1-5"),
    FigureResolution = 150,
    MaxFigureShapes = 500,
    OnWarning = warning => Console.WriteLine($"{warning.Message} ({warning.Count})"),
});
deck.Save("report.pptx");

// Scanned pages read with OCR, and the fonts embedded.
CommandOcrEngine engine = new("tesseract {image} {output} -l {langs} --dpi {dpi} hocr", new CommandOcrOptions { Output = OcrOutputFormat.Hocr });
Presentation scanned = await Presentation.FromPdfAsync(pdf, new PdfToPresentationOptions
{
    OcrEngine = engine,
    EmbedFonts = true,
});
```

`Layout` takes the `PdfLayoutOptions` the analysis runs with (tags, tables and thresholds), as PDF to Word and Excel do.
Warnings say what the slides hold differently: pages scaled to the slide, drawings, shadings and pattern fills kept as
pictures, images PowerPoint cannot show. A rectangle cut by a rectangular clip is the cut rectangle, and an image cut by
one is cropped; PowerPoint fills a shape's subpaths by the even-odd rule, so a path the PDF fills by the nonzero rule
with a subpath inside another turning the same way stays a picture.

## The egap command

The `egap` command line tool reads decks too, ODP among them. `convert` writes a deck as PDF (`--print notes` or `--print handouts` with
`--handout-slides` for notes pages and handouts), as a picture or SVG file per slide, and as DOCX, HTML, Markdown, text and
the other document formats through `ToDocument` (`--no-notes` leaves the notes out). `--slides` picks slides by number in
the range syntax egap uses everywhere, and `--hidden` takes hidden slides too. `render` writes slides as pictures, `info`
lists the slides, size, masters and layouts, hidden slides and fonts, and `text` writes each slide's text, a form feed
between slides, with `--notes` for the notes. `convert` also makes a deck of a PDF (`Presentation.FromPdf`), PPTX or ODP,
with `--pages` for the pages to take.

```powershell
egap info quarterly.pptx
egap convert quarterly.pptx -o quarterly.pdf --print handouts --handout-slides 3
egap convert quarterly.pptx -o quarterly.docx --no-notes
egap convert quarterly.pptx -o slides/ --to svg --slides 2-4
egap render quarterly.pptx -o pictures/{name}-{page}.png --dpi 150 --hidden
egap text quarterly.pptx --notes --pages 1-3
egap convert report.pdf -o report.pptx --pages 1-5
egap convert report.pdf -o report.odp
```

## Recipes

Short answers to common tasks in this area. Each one is complete: open, change, save.

### Strip the animations and macros from a deck

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("handout.pptm");
foreach (Slide slide in deck.Slides)
{
    slide.RemoveAnimations();
    slide.Transition = null;
}

deck.Save("handout.pptx");     // a .pptx has no macros
```

### Merge decks into one

```csharp
using Egap.Presentations;

Presentation merged = Presentation.Load("part1.pptx");
foreach (string file in new[] { "part2.pptx", "part3.pptx" })
{
    Presentation part = Presentation.Load(file);
    merged.Slides.ImportRange(part.Slides, new SlideImportOptions { Formatting = SlideFormatting.KeepSource });
}

merged.Save("all-parts.pptx");
```

### Fill a template deck from data

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("offer-template.pptx");
Dictionary<string, string> values = new() { ["{{customer}}"] = "Fabrikam", ["{{total}}"] = "12 400 EUR" };
foreach ((string key, string value) in values)
{
    deck.Replace(key, value);
}

PictureShape logo = deck.Slides[0].Shapes.OfType<PictureShape>().First(p => p.Name == "Logo");
logo.ReplaceImage(File.ReadAllBytes("fabrikam.png"));
deck.Save("offer-fabrikam.pptx");     // replaced text is refitted on save
```

### Encrypt a deck

```csharp
using Egap.Presentations;

Presentation deck = Presentation.Load("salaries.pptx");
deck.Save("salaries-locked.pptx", new PresentationSaveOptions { Password = "Long passphrase 2026" });
```

## Known limits

- Fills, outlines and text formatting are kept and written back but not in the model; new shapes take the theme's look.
  SmartArt is kept as it is; its text can be found and replaced.
- Transitions and animations are kept and can be set or removed, but not played; animation effects cannot be added.
- New placeholders on a slide copy the layout's type and index only; the inherited text and list styles are not worked
  out, only the position (`EffectiveTransform`).
- Importing a slide leaves out the fonts embedded in its deck and its custom shows; a slide from a deck of another size
  keeps its positions (use `SetSlideSize` first to match).
- PowerPoint 97-2003 files (PPT) and files protected with rights management (IRM) are not read.
- OpenDocument presentations are read but not written (save them as PPTX); their animations are not read, and their 3D
  scenes, form controls and media are left out.
- A deck as a document leaves out what is drawn but not text: shapes' fills and outlines, and chart axes and legends.
  An equation becomes its text in a line, without its layout.
- Drawing slides leaves out embedded objects (OLE); text is drawn with the stored autofit scale (refit it with `FitText`)
  and is not hyphenated.
- Vertical and warped text is not fitted, and a shape that resizes to its text can come out a point or two shorter than
  PowerPoint makes it. Charts of the newer types (`cx:`, such as waterfall and treemap) can be read
  and changed but not added, and their workbooks are not updated.
- A deck from a PDF keeps fonts by name only (they are not embedded), draws charts and tables' rules as shapes and
  pictures rather than charts and PowerPoint tables, and does not read the text of scanned pages (OCR) or write ODP.
- PDF export draws animations in their final state and leaves out media and comments; links inside a slide's picture on
  a notes page or handout are not made link annotations.
