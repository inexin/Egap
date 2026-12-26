using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.NumberFormats;
using Egap.Documents.Office;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using DocumentCell = Egap.Documents.Cell;
using DocumentList = Egap.Documents.List;

namespace Egap.Presentations;

/// <summary>
/// Writes a deck as a document: a section per slide with its title as a heading, its shapes' content in reading order, and
/// its notes.
/// </summary>
internal sealed class SlideDocumentWriter
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

    private readonly Presentation deck;
    private readonly PresentationDocumentOptions options;
    private readonly Document document = new();
    private readonly XElement? defaultStyle;
    private ParagraphStyle? heading1;
    private ParagraphStyle? heading2;
    private ParagraphStyle? subtitle;
    private ParagraphStyle? caption;
    private ParagraphStyle? notesStyle;
    private DocumentList? bulleted;

    // How each level of each numbered list was set up: its DrawingML type and first number.
    private readonly Dictionary<(DocumentList List, int Level), (string Type, int Start)> numberings = [];
    private int plainNumberings;
    private int oleObjects;
    private int media;
    private int pictures;
    private int chartCells;
    private int chartsCut;

    private SlideDocumentWriter(Presentation deck, PresentationDocumentOptions options)
    {
        this.deck = deck;
        this.options = options;
        defaultStyle = deck.Main.Root.Element(P + "defaultTextStyle");
    }

    public static Document Build(Presentation deck, PresentationDocumentOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        SlideDocumentWriter writer = new(deck, options);
        writer.Write();
        warnings = writer.Warnings();
        if (deck.IntegrityNotChecked)
        {
            warnings = [.. warnings, new ConversionWarning(ConversionWarningKind.IntegrityNotChecked, OfficeEncryption.NotCheckedMessage, 1)];
        }

        return writer.document;
    }

    private void Write()
    {
        if (deck.Properties.Title is { Length: > 0 } title)
        {
            document.Properties.Title = title;
        }

        if (deck.Properties.Author is { Length: > 0 } author)
        {
            document.Properties.Author = author;
        }

        int number = 0;
        foreach (Slide slide in deck.Slides)
        {
            number++;
            if (slide.Hidden && !options.IncludeHiddenSlides)
            {
                continue;
            }

            WriteSlide(slide, number);
        }

        if (document.Sections.Count == 0)
        {
            document.AddSection();
        }
    }

    private void WriteSlide(Slide slide, int number)
    {
        Section section = document.AddSection();
        List<Placed> shapes = Ordered(slide);
        SlideShape? title = shapes.FirstOrDefault(p => p.Rank == 0 && p.Shape is AutoShape { TextBody: { } body } && OneLine(body).Length > 0).Shape;
        string heading = title is AutoShape { TextBody: { } titleBody } ? OneLine(titleBody) : $"Slide {number}";
        section.Body.AddParagraph(heading).Style = heading1 ??= (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        foreach (Placed placed in shapes)
        {
            if (placed.Shape != title)
            {
                WriteShape(section.Body, slide, placed);
            }
        }

        if (options.IncludeNotes && slide.Notes?.NotesBody is { } notes && notes.Paragraphs.Any(p => Text(p.Element).Trim().Length > 0))
        {
            section.Body.AddParagraph("Notes").Style = heading2 ??= (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading2);
            notesStyle ??= NotesStyle();
            XElement? master = slide.Notes.Master?.Xml.Root.Element(P + "notesStyle");
            WriteText(section.Body, slide.Notes, notes.Shape, master, notesStyle);
        }
    }

    private ParagraphStyle NotesStyle()
    {
        ParagraphStyle style = document.Styles.AddParagraphStyle("SlideNotes", "Slide Notes");
        style.BasedOn = document.Styles.GetDefault(StyleType.Paragraph);
        return style;
    }

    /// <summary>A shape where it stands on the slide, groups taken apart, with its rank in the reading order.</summary>
    private readonly record struct Placed(SlideShape Shape, int Rank, uint Index, double Y, double X, double ScaleX, double ScaleY);

    /// <summary>
    /// The shapes in reading order: the title placeholder, the subtitle, the other placeholders by index, then the rest top
    /// to bottom and left to right. Hidden shapes, dates, footers, headers and slide numbers are left out.
    /// </summary>
    private static List<Placed> Ordered(Slide slide)
    {
        List<Placed> placed = [];
        Collect(slide.Shapes, null, (1, 1), placed);
        placed.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank)
            : a.Index != b.Index ? a.Index.CompareTo(b.Index)
            : Row(a.Y) != Row(b.Y) ? Row(a.Y).CompareTo(Row(b.Y))
            : a.X.CompareTo(b.X));
        return placed;
    }

    /// <summary>A shape's top to the nearest point, so that shapes a rounding apart (as an OpenDocument file's inches put them) share a row.</summary>
    private static double Row(double y) => Math.Round(y / 12700);

    private static void Collect(SlideShapeCollection shapes, Func<ShapeTransform, (double X, double Y)>? map, (double X, double Y) scale, List<Placed> placed)
    {
        foreach (SlideShape shape in shapes)
        {
            if (shape.Hidden)
            {
                continue;
            }

            ShapeTransform? transform = shape.EffectiveTransform;
            (double x, double y) = transform is { } t ? map?.Invoke(t) ?? (t.X, t.Y) : (0, 0);
            if (shape is GroupShape group)
            {
                Func<ShapeTransform, (double X, double Y)>? inner = map;
                (double X, double Y) within = scale;
                if (transform is { } outer && group.ChildArea is { } child)
                {
                    // A group in a group is scaled by both.
                    double scaleX = child.Width == 0 ? scale.X : scale.X * outer.Width / child.Width;
                    double scaleY = child.Height == 0 ? scale.Y : scale.Y * outer.Height / child.Height;
                    inner = c => (x + ((c.X - child.X) * scaleX), y + ((c.Y - child.Y) * scaleY));
                    within = (scaleX, scaleY);
                }

                Collect(group.Shapes, inner, within, placed);
                continue;
            }

            int rank = 3;
            uint index = 0;
            if (shape.Placeholder is { } placeholder)
            {
                if (placeholder.Type is PlaceholderType.Date or PlaceholderType.Footer or PlaceholderType.SlideNumber or PlaceholderType.Header)
                {
                    continue;
                }

                rank = placeholder.Type switch
                {
                    PlaceholderType.Title or PlaceholderType.CenteredTitle => 0,
                    PlaceholderType.Subtitle => 1,
                    _ => 2,
                };
                index = placeholder.Index;
            }

            placed.Add(new Placed(shape, rank, index, y, x, scale.X, scale.Y));
        }
    }

    private void WriteShape(BlockContainer body, Slide slide, Placed placed)
    {
        SlideShape shape = placed.Shape;
        switch (shape)
        {
            case AutoShape { TextBody: { } text }:
                XElement? master = MasterStyle(slide, shape);
                ParagraphStyle? style = shape.Placeholder?.Type == PlaceholderType.Subtitle ? subtitle ??= (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Subtitle) : null;
                WriteText(body, slide, text.Shape, master, style);
                break;
            case PictureShape picture:
                WritePicture(body, picture, placed.ScaleX, placed.ScaleY);
                break;
            case GraphicFrame { Kind: GraphicFrameKind.Table, Table: { } table }:
                WriteTable(body, slide, table);
                break;
            case GraphicFrame { Kind: GraphicFrameKind.Chart } frame:
                WriteChart(body, frame);
                break;
            case GraphicFrame { Kind: GraphicFrameKind.Diagram } frame:
                WriteDiagram(body, slide, frame);
                break;
            case GraphicFrame { Kind: GraphicFrameKind.OleObject }:
                oleObjects++;
                break;
        }
    }

    /// <summary>The master's title, body or other text style a placeholder's text starts from; none for other shapes.</summary>
    private static XElement? MasterStyle(Slide slide, SlideShape shape)
    {
        if (shape.Placeholder is not { } placeholder || slide.Master?.Xml.Root.Element(P + "txStyles") is not { } styles)
        {
            return null;
        }

        return placeholder.Type switch
        {
            PlaceholderType.Title or PlaceholderType.CenteredTitle => styles.Element(P + "titleStyle"),
            PlaceholderType.Date or PlaceholderType.Footer or PlaceholderType.SlideNumber or PlaceholderType.Header => styles.Element(P + "otherStyle"),
            _ => styles.Element(P + "bodyStyle"),
        };
    }

    /// <summary>A shape's paragraphs, bulleted and numbered ones as list items at their levels.</summary>
    private void WriteText(BlockContainer body, SlideBase page, SlideShape shape, XElement? masterStyle, ParagraphStyle? style)
    {
        ShapeLook look = ShapeLook.Of(shape);
        List<XElement> bodies = look.TextBodies;
        if (look.OwnBody is null)
        {
            return;
        }

        Numbering numbered = new();
        foreach (XElement p in bodies[0].Elements(A + "p"))
        {
            WriteParagraph(body, page, p, bodies, masterStyle, style, numbered);
        }
    }

    /// <summary>
    /// A text body's numbering as it stands: each level's numbered list, and whether a paragraph without a number ended the
    /// level's numbers, so that the next numbered one starts again.
    /// </summary>
    private sealed class Numbering
    {
        public readonly DocumentList?[] Lists = new DocumentList?[9];
        public readonly bool[] Ended = new bool[9];
    }

    /// <summary>A paragraph with text, in its list when it is bulleted or numbered.</summary>
    private void WriteParagraph(BlockContainer body, SlideBase page, XElement p, List<XElement> bodies, XElement? masterStyle, ParagraphStyle? style,
        Numbering numbered)
    {
        if (Text(p).Trim().Length == 0)
        {
            return;
        }

        int level = (int)Math.Clamp(PptxNames.Long(p.Element(A + "pPr"), "lvl") ?? 0, 0, 8);
        Paragraph paragraph = body.AddParagraph();
        if (style is not null)
        {
            paragraph.Style = style;
        }

        XElement? kind = Bullets.Kind(Chain(p.Element(A + "pPr"), level, bodies, masterStyle));

        // A paragraph ends the sublists under its level, and one without a number ends the numbers of its own.
        Array.Clear(numbered.Lists, level + 1, numbered.Lists.Length - level - 1);
        Array.Clear(numbered.Ended, level + 1, numbered.Ended.Length - level - 1);
        bool number = kind?.Name.LocalName == "buAutoNum";
        if (!number)
        {
            numbered.Ended[level] |= numbered.Lists[level] is not null;
            numbered.Lists[level] = null;
        }

        if (kind is not null)
        {
            paragraph.Format.List = number ? NumberedList(numbered, level, kind) : bulleted ??= document.Lists.AddBulleted();
            paragraph.Format.ListLevel = level;
        }

        WriteRuns(paragraph, page.PartName, p);
    }

    /// <summary>The list of a numbered paragraph: the level's, when its numbering goes on, else one set up for it.</summary>
    private DocumentList NumberedList(Numbering state, int level, XElement autoNumber)
    {
        DocumentList?[] numbered = state.Lists;
        (string Type, int Start) numbering = ((string?)autoNumber.Attribute("type") ?? "arabicPeriod", (int)Math.Clamp(PptxNames.Long(autoNumber, "startAt") ?? 1, 1, 32767));
        if (numbered[level] is { } current && numberings[(current, level)] == numbering)
        {
            return current;
        }

        // A sublist of its parent's numbering style is a level of the parent's list, unless that level is set up otherwise.
        int parent = level - 1;
        while (parent >= 0 && numbered[parent] is null)
        {
            parent--;
        }

        DocumentList list = parent >= 0 && !state.Ended[level] && numberings[(numbered[parent]!, parent)].Type == numbering.Type
            && (!numberings.TryGetValue((numbered[parent]!, level), out (string Type, int Start) used) || used == numbering)
            ? numbered[parent]!
            : document.Lists.AddNumbered();
        if (numberings.TryAdd((list, level), numbering))
        {
            SetUp(list.Definition.Levels[level], numbering.Type, numbering.Start);
        }

        state.Ended[level] = false;
        return numbered[level] = list;
    }

    /// <summary>A list level numbered as a DrawingML autonumber type (ECMA-376 Part 1, 20.1.10.61) from its first number.</summary>
    private void SetUp(ListLevel level, string type, int start)
    {
        level.NumberStyle = type switch
        {
            _ when type.StartsWith("alphaLc", StringComparison.Ordinal) => NumberStyle.LowerLetter,
            _ when type.StartsWith("alphaUc", StringComparison.Ordinal) => NumberStyle.UpperLetter,
            _ when type.StartsWith("romanLc", StringComparison.Ordinal) => NumberStyle.LowerRoman,
            _ when type.StartsWith("romanUc", StringComparison.Ordinal) => NumberStyle.UpperRoman,
            _ => NumberStyle.Decimal,
        };
        if (level.NumberStyle == NumberStyle.Decimal && !type.StartsWith("arabicP", StringComparison.Ordinal) && type != "arabicParenR")
        {
            plainNumberings++;
        }

        string number = "%" + (level.Index + 1).ToString(CultureInfo.InvariantCulture);
        level.LevelText = type.EndsWith("ParenBoth", StringComparison.Ordinal) ? "(" + number + ")"
            : type.EndsWith("ParenR", StringComparison.Ordinal) ? number + ")"
            : type.EndsWith("Period", StringComparison.Ordinal) ? number + "."
            : type.EndsWith("Minus", StringComparison.Ordinal) ? "- " + number + " -"
            : number;
        level.StartAt = start;
    }

    /// <summary>The paragraph property elements a paragraph's bullet is looked up in, as <see cref="TextFrame.Chain"/> orders them.</summary>
    private XElement?[] Chain(XElement? own, int level, List<XElement> bodies, XElement? masterStyle)
    {
        XName name = A + $"lvl{level + 1}pPr";
        List<XElement?> chain = [own];
        foreach (XElement body in bodies)
        {
            XElement? list = body.Element(A + "lstStyle");
            chain.Add(list?.Element(name));
            chain.Add(list?.Element(A + "defPPr"));
        }

        chain.Add(masterStyle?.Element(name));
        chain.Add(masterStyle?.Element(A + "defPPr"));
        chain.Add(defaultStyle?.Element(name));
        chain.Add(defaultStyle?.Element(A + "defPPr"));
        return [.. chain];
    }

    /// <summary>
    /// A paragraph's runs, line breaks and fields, with bold, italic, underline, strikethrough, superscript, subscript and web
    /// links. <paramref name="partName"/> is the part the paragraph is from, whose relationships its links name.
    /// </summary>
    private void WriteRuns(Paragraph paragraph, string partName, XElement p)
    {
        foreach (XElement child in p.Elements())
        {
            if (child.Name == A + "br")
            {
                paragraph.AddBreak();
                continue;
            }

            if (MathOf(child) is { } math)
            {
                if (MathText(math) is { Length: > 0 } equation)
                {
                    paragraph.AddRun(equation);
                }

                continue;
            }

            if (child.Name != A + "r" && child.Name != A + "fld")
            {
                continue;
            }

            string text = Clean((string?)child.Element(A + "t") ?? "");
            if (text.Length == 0)
            {
                continue;
            }

            XElement? properties = child.Element(A + "rPr");
            if (properties?.Element(A + "hlinkClick") is { } link && (string?)link.Attribute(R + "id") is { Length: > 0 } id
                && deck.Package.Relationship(partName, id) is { External: true, Target: { Length: > 0 } address })
            {
                foreach (Run linked in paragraph.AddHyperlink(text, address).Inlines.OfType<Run>())
                {
                    Format(linked, properties);
                }

                continue;
            }

            Format(paragraph.AddRun(text), properties);
        }
    }

    private static void Format(Run run, XElement? properties)
    {
        if (properties is null)
        {
            return;
        }

        if (PptxNames.Bool(properties, "b", fallback: false))
        {
            run.Format.Bold = true;
        }

        if (PptxNames.Bool(properties, "i", fallback: false))
        {
            run.Format.Italic = true;
        }

        if ((string?)properties.Attribute("u") is { } underline && underline != "none")
        {
            run.Format.Underline = UnderlineStyle.Single;
        }

        switch ((string?)properties.Attribute("strike"))
        {
            case "sngStrike":
                run.Format.Strikethrough = true;
                break;
            case "dblStrike":
                run.Format.DoubleStrikethrough = true;
                break;
        }

        if (PptxNames.Percent(properties, "baseline") is { } baseline && baseline != 0)
        {
            run.Format.VerticalPosition = baseline > 0 ? VerticalTextPosition.Superscript : VerticalTextPosition.Subscript;
        }
    }

    private void WritePicture(BlockContainer body, PictureShape picture, double scaleX, double scaleY)
    {
        if (picture.Element.Element(P + "nvPicPr")?.Element(P + "nvPr")?.Elements().Any(e => e.Name.LocalName is "videoFile" or "audioFile" or "quickTimeFile" or "wavAudioFile" or "audioCd") == true)
        {
            media++;
        }

        string description = picture.Description;
        if (picture.ImagePart is not { } part || ImageData.GuessContentType(part.Data) == "application/octet-stream")
        {
            pictures++;
            if (description.Length > 0)
            {
                body.AddParagraph(description).Style = caption ??= (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Caption);
            }

            return;
        }

        ShapeTransform? transform = picture.EffectiveTransform;
        SlideSize size = deck.SlideSize;
        double width = Sized(transform is { Width: > 0 } w ? w.WidthPoints : null, scaleX, size.WidthPoints);
        double height = Sized(transform is { Height: > 0 } h ? h.HeightPoints : null, scaleY, size.HeightPoints);
        Picture inline = body.AddParagraph().AddPicture(new ImageData(part.Data, ImageData.GuessContentType(part.Data)), width, height);
        inline.Title = picture.Name.Length > 0 ? picture.Name : null;
        inline.Description = description.Length > 0 ? description : null;
        if (picture.Element.Element(P + "blipFill")?.Element(A + "srcRect") is { } crop)
        {
            inline.Crop = (Cut(crop, "l"), Cut(crop, "t"), Cut(crop, "r"), Cut(crop, "b"));
        }

        // In a group, a size is in the group's units. A scale that makes it many times the slide's is not believed.
        static double Sized(double? own, double scale, double slide)
        {
            if (own is not { } points)
            {
                return 72;
            }

            double scaled = points * Math.Abs(scale);
            return scaled <= slide * 10 ? scaled : Math.Min(points, slide);
        }

        static double Cut(XElement rect, string side) => Math.Clamp((PptxNames.Percent(rect, side) ?? 0) / 100000.0, -10, 1);
    }

    /// <summary>A table with its merged cells; the first row is a header row when the table's style shows it as one.</summary>
    private void WriteTable(BlockContainer body, Slide slide, SlideTable source)
    {
        if (source.Rows.Count == 0)
        {
            return;
        }

        Table table = body.AddTable(0, 0);
        int columns = source.Columns.Count;
        // Each cell's span as its merged block has it, carried down the rows, so a covered cell need not look up for it.
        List<int> above = [];
        foreach (SlideTableRow sourceRow in source.Rows)
        {
            Row row = table.AddRow();
            int used = 0;
            List<int> spans = [];
            foreach (SlideTableCell cell in sourceRow.Cells)
            {
                int column = spans.Count;
                spans.Add(cell.IsCoveredVertically && column < above.Count ? above[column]
                    : cell.IsCoveredHorizontally && column > 0 ? spans[column - 1]
                    : cell.ColumnSpan);
                if (cell.IsCoveredHorizontally)
                {
                    continue;
                }

                DocumentCell target = row.AddCell();
                // A cell spans no further than the grid goes, as PowerPoint shows it.
                int span = Math.Clamp(spans[column], 1, Math.Max(1, columns - used));
                used += span;
                if (span > 1)
                {
                    target.Format.GridSpan = span;
                }

                if (cell.IsCoveredVertically)
                {
                    target.Format.VerticalMerge = VerticalMerge.Continue;
                    continue;
                }

                if (cell.RowSpan > 1)
                {
                    target.Format.VerticalMerge = VerticalMerge.Restart;
                }

                if (cell.Element.Element(A + "txBody") is not null)
                {
                    WriteCellText(target, slide, cell.Element.Element(A + "txBody")!);
                }

                if (!target.Paragraphs.Any())
                {
                    target.AddParagraph();
                }
            }

            above = spans;
        }

        if (PptxNames.Bool(source.Element.Element(A + "tblPr"), "firstRow", fallback: false))
        {
            table.Rows[0].Format.IsHeader = true;
        }
    }

    /// <summary>A table cell's paragraphs, which take their bullets from the cell's own text body alone.</summary>
    private void WriteCellText(BlockContainer body, SlideBase page, XElement textBody)
    {
        List<XElement> bodies = [textBody];
        Numbering numbered = new();
        foreach (XElement p in textBody.Elements(A + "p"))
        {
            WriteParagraph(body, page, p, bodies, null, null, numbered);
        }
    }

    /// <summary>Excel's longest number format code; a longer one counts as General.</summary>
    private const int MaxFormatLength = 255;

    /// <summary>The most cells a chart's table takes: its rows stop there.</summary>
    private const int MaxChartCells = 1_000_000;

    /// <summary>The most cells the tables of all a deck's charts take together.</summary>
    private const int MaxDeckChartCells = 2_000_000;

    /// <summary>A chart as its title and a table of its data: a row per category, a column per series.</summary>
    private void WriteChart(BlockContainer body, GraphicFrame frame)
    {
        Chart? chart;
        try
        {
            chart = frame.Chart;
        }
        catch (DocumentException)
        {
            chart = null;
        }

        if (chart is null)
        {
            return;
        }

        if (chart.ShownTitle() is { Length: > 0 } title)
        {
            body.AddParagraph(Clean(title)).Style = caption ??= (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Caption);
        }

        IReadOnlyList<ChartSeries> series = chart.Series;
        if (series.Count == 0)
        {
            return;
        }

        // A table of more series than Excel charts, or of far more cells than the file has points, stops short.
        if (series.Count > ChartRenderer.MaxDrawnSeries)
        {
            series = [.. series.Take(ChartRenderer.MaxDrawnSeries)];
        }

        IReadOnlyList<string?> categories = series.Select(s => Labels(s.Categories, chart.Date1904)).FirstOrDefault(l => l.Count > 0) ?? [];
        List<IReadOnlyList<string>> columns = [.. series.Select(s => Values(s.Values))];
        int rows = Math.Max(categories.Count, columns.Max(c => c.Count));

        // A chart that says how many points it has but holds none has no rows.
        if (categories.All(c => c is null) && columns.All(c => c.All(v => v.Length == 0)))
        {
            rows = 0;
        }

        int fit = Math.Max(Math.Min(MaxChartCells, MaxDeckChartCells - chartCells) / (series.Count + 1) - 1, 0);
        if (rows > fit)
        {
            rows = fit;
            chartsCut++;
        }

        chartCells += (rows + 1) * (series.Count + 1);
        Table table = body.AddTable(0, 0);
        Row header = table.AddRow();
        header.Format.IsHeader = true;
        header.AddCell().AddParagraph();
        foreach (ChartSeries one in series)
        {
            header.AddCell().AddParagraph(Clean(one.Name ?? ""));
        }

        for (int r = 0; r < rows; r++)
        {
            Row row = table.AddRow();
            row.AddCell().AddParagraph(r < categories.Count ? Clean(categories[r] ?? "") : (r + 1).ToString(CultureInfo.InvariantCulture));
            foreach (IReadOnlyList<string> column in columns)
            {
                row.AddCell().AddParagraph(r < column.Count ? column[r] : "");
            }
        }
    }

    /// <summary>A chart's category labels; numbers as their format code shows them, as on the chart's axis.</summary>
    private static IReadOnlyList<string?> Labels(ChartData data, bool date1904)
    {
        if (data.IsNumeric)
        {
            string? code = data.FormatCode;
            FormatSection[]? sections = code is null or "" or "General" || code.Length > MaxFormatLength ? null : FormatParser.Parse(code);
            return [.. data.PlottedNumbers().Select(n => n is { } value ? Label(value, sections, date1904) : null)];
        }

        return data.PlottedTextLevels() is [var innermost, ..] ? innermost : [];
    }

    private static string Label(double value, FormatSection[]? sections, bool date1904)
    {
        if (sections is null || !double.IsFinite(value) || FormatSections.Choose(sections, value) is not ({ } section, var keepSign))
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        string text = NumberFormatter.Format(section, keepSign ? value : Math.Abs(value), section.Culture ?? CultureInfo.InvariantCulture, date1904);

        // A fill character (*) has no column to fill here.
        for (int mark = text.IndexOf(FormatSections.FillMark, StringComparison.Ordinal); mark >= 0; mark = text.IndexOf(FormatSections.FillMark, StringComparison.Ordinal))
        {
            text = text.Remove(mark, Math.Min(2, text.Length - mark));
        }

        return Clean(text);
    }

    /// <summary>A series's values as the table's cells, read once.</summary>
    private static IReadOnlyList<string> Values(ChartData data)
    {
        if (data.IsNumeric)
        {
            return [.. data.PlottedNumbers().Select(n => n?.ToString(CultureInfo.InvariantCulture) ?? "")];
        }

        return [.. Labels(data, date1904: false).Select(t => Clean(t ?? ""))];
    }

    /// <summary>
    /// A SmartArt diagram's text as a bulleted list, by its data model: each node's and assistant's text at its depth in the
    /// diagram's tree, siblings in their order (ECMA-376 Part 1, 21.4.2 and 21.4.3.2).
    /// </summary>
    private void WriteDiagram(BlockContainer body, Slide slide, GraphicFrame frame)
    {
        PptxPackage package = deck.Package;
        XElement? ids = frame.Element.Element(A + "graphic")?.Element(A + "graphicData")?.Element(Dgm + "relIds");
        if ((string?)ids?.Attribute(R + "dm") is not { } dm || package.Target(slide.PartName, dm) is not { } part)
        {
            return;
        }

        XElement root;
        try
        {
            root = package.Xml(part).Root;
        }
        catch (DocumentException)
        {
            return;
        }

        DocumentList list = bulleted ??= document.Lists.AddBulleted();
        foreach ((XElement point, int depth) in InTreeOrder(root))
        {
            if ((string?)point.Attribute("type") is not (null or "node" or "asst") || point.Element(Dgm + "t") is not { } text)
            {
                continue;
            }

            foreach (XElement p in text.Elements(A + "p"))
            {
                if (Text(p).Trim().Length == 0)
                {
                    continue;
                }

                Paragraph paragraph = body.AddParagraph();
                paragraph.Format.List = list;
                paragraph.Format.ListLevel = Math.Clamp(depth - 1, 0, 8);
                WriteRuns(paragraph, part.Name, p);
            }
        }
    }

    /// <summary>
    /// A data model's points, each before its children and with its depth, by its <c>parOf</c> connections: children by
    /// <c>srcOrd</c>. Points without a parent start trees in the order of the points; those in a circle of connections follow.
    /// </summary>
    private static IEnumerable<(XElement Point, int Depth)> InTreeOrder(XElement root)
    {
        List<XElement> points = [.. root.Element(Dgm + "ptLst")?.Elements(Dgm + "pt") ?? []];
        Dictionary<string, XElement> byId = new(StringComparer.Ordinal);
        foreach (XElement point in points)
        {
            if ((string?)point.Attribute("modelId") is { } id)
            {
                byId.TryAdd(id, point);
            }
        }

        Dictionary<XElement, List<(long Order, XElement Child)>> children = [];
        HashSet<XElement> parented = [];
        foreach (XElement connection in root.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn") ?? [])
        {
            if ((string?)connection.Attribute("type") is null or "parOf" && (string?)connection.Attribute("srcId") is { } source
                && (string?)connection.Attribute("destId") is { } destination && byId.TryGetValue(source, out XElement? parent)
                && byId.TryGetValue(destination, out XElement? child) && parented.Add(child))
            {
                if (!children.TryGetValue(parent, out List<(long, XElement)>? of))
                {
                    children[parent] = of = [];
                }

                of.Add((PptxNames.Long(connection, "srcOrd") ?? 0, child));
            }
        }

        HashSet<XElement> visited = [];
        Stack<(XElement Point, int Depth)> open = new();
        foreach (XElement start in points.Where(p => !parented.Contains(p)).Concat(points))
        {
            if (visited.Contains(start))
            {
                continue;
            }

            open.Push((start, 0));
            while (open.TryPop(out (XElement Point, int Depth) next))
            {
                if (!visited.Add(next.Point))
                {
                    continue;
                }

                yield return next;
                if (children.TryGetValue(next.Point, out List<(long Order, XElement Child)>? of))
                {
                    // Pushed last first; a stable sort keeps the connections' order where srcOrd is the same.
                    foreach ((long _, XElement child) in of.OrderBy(c => c.Order).Reverse())
                    {
                        open.Push((child, next.Depth + 1));
                    }
                }
            }
        }
    }

    private List<ConversionWarning> Warnings()
    {
        List<ConversionWarning> found = [];
        if (oleObjects > 0)
        {
            found.Add(new ConversionWarning(ConversionWarningKind.DrawingDropped, "Embedded objects (OLE) are left out.", oleObjects));
        }

        if (plainNumberings > 0)
        {
            found.Add(new ConversionWarning(ConversionWarningKind.FormattingDropped, "Numbering in a script or shape a document's lists do not have is written with digits.", plainNumberings));
        }

        if (media > 0)
        {
            found.Add(new ConversionWarning(ConversionWarningKind.MediaDropped, "Video and sound are left out; their poster pictures are kept.", media));
        }

        if (chartsCut > 0)
        {
            found.Add(new ConversionWarning(ConversionWarningKind.TableSimplified, "Charts' tables stop short of their data: a document takes no more cells of them.", chartsCut));
        }

        if (pictures > 0)
        {
            found.Add(new ConversionWarning(ConversionWarningKind.PictureDropped, "Pictures with no image, or in a format a document cannot hold, are left out; their alternative text is kept.", pictures));
        }

        return found;
    }

    /// <summary>A text body's text on one line: its paragraphs and line breaks joined by spaces.</summary>
    private static string OneLine(TextBody body)
    {
        StringBuilder text = new();
        foreach (TextParagraph paragraph in body.Paragraphs)
        {
            string line = Text(paragraph.Element).Trim();
            if (line.Length > 0)
            {
                text.Append(text.Length > 0 ? " " : "").Append(line);
            }
        }

        return text.ToString();
    }

    /// <summary>A paragraph's text, line breaks as spaces.</summary>
    internal static string Text(XElement p)
    {
        StringBuilder text = new();
        foreach (XElement child in p.Elements())
        {
            if (child.Name == A + "br")
            {
                text.Append(' ');
            }
            else if (child.Name == A + "r" || child.Name == A + "fld")
            {
                text.Append(Clean((string?)child.Element(A + "t") ?? ""));
            }
            else if (MathOf(child) is { } math)
            {
                text.Append(MathText(math));
            }
        }

        return text.ToString();
    }

    /// <summary>An equation in a paragraph (<c>a14:m</c>), on its own or as the choice of markup compatibility that holds one.</summary>
    private static XElement? MathOf(XElement child)
    {
        if (child.Name == PptxNames.A14 + "m")
        {
            return child;
        }

        return child.Name.LocalName == "AlternateContent" ? child.Descendants(PptxNames.A14 + "m").FirstOrDefault() : null;
    }

    /// <summary>
    /// An equation's text in a line (Office Math, ECMA-376 Part 1, 22.1): its runs' text in order, an n-ary operator's sign
    /// before its terms, and a space between a fraction's numerator and denominator and between equations.
    /// </summary>
    private static string MathText(XElement math)
    {
        StringBuilder text = new();
        Walk(math);
        return text.ToString().Trim();

        void Walk(XElement element)
        {
            foreach (XElement child in element.Elements())
            {
                if (child.Name.Namespace != M)
                {
                    continue;
                }

                switch (child.Name.LocalName)
                {
                    case "t":
                        text.Append(Clean(child.Value));
                        break;
                    case "nary":
                        text.Append((string?)child.Element(M + "naryPr")?.Element(M + "chr")?.Attribute(M + "val") ?? "\u222B");
                        Walk(child);
                        break;
                    case "den":
                    case "oMath" when text.Length > 0:
                        text.Append(' ');
                        Walk(child);
                        break;
                    case "naryPr" or "fPr" or "radPr" or "sSupPr" or "sSubPr" or "dPr" or "accPr" or "funcPr" or "ctrlPr" or "oMathParaPr":
                        break;
                    default:
                        Walk(child);
                        break;
                }
            }
        }
    }

    /// <summary>Text with the vertical tab PowerPoint keeps for a soft line break, and other control characters, as spaces.</summary>
    private static string Clean(string text)
    {
        if (!text.Any(char.IsControl))
        {
            return text;
        }

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = char.IsControl(source[i]) && source[i] != '\t' ? ' ' : source[i];
            }
        });
    }
}
