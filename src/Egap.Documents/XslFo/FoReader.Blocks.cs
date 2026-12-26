using System.Globalization;
using System.Text;

using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.XslFo;

/// <summary>The walk from blocks to paragraphs, and from text to runs.</summary>
internal sealed partial class FoReader
{
    /// <summary>
    /// A story being filled (a section's body, a header, a cell, a note, a text box): its open paragraph, what waits for the
    /// next one, and where its indents are measured from.
    /// </summary>
    private sealed class Flow(BlockContainer container, double width)
    {
        /// <summary>The story the blocks go into; a span="all" block moves the main flow into a section of its own.</summary>
        public BlockContainer Container { get; set; } = container;

        /// <summary>The width of the reference area the flow fills, in points, which percentages of widths are of.</summary>
        public double Width { get; set; } = width;

        /// <summary>The start-indent at the story's own start edge: paragraph indents are the blocks' start-indents less this.</summary>
        public double Origin { get; init; }

        /// <summary>The end-indent at the story's own end edge.</summary>
        public double EndOrigin { get; init; }

        /// <summary>
        /// What is added to every indent: a header's regions span the page's content rectangle, which is wider than the body's
        /// margins the model places headers between.
        /// </summary>
        public double ShiftLeft { get; init; }

        public double ShiftRight { get; init; }

        /// <summary>Whether this is static content (a header, footer or margin box).</summary>
        public bool Static { get; init; }

        /// <summary>The section a main flow fills; null for other stories.</summary>
        public Section? Section { get; set; }

        /// <summary>The columns of the main flow's pages.</summary>
        public int Columns { get; set; } = 1;

        /// <summary>The columns the body takes at the first page break, when the first page has others.</summary>
        public int? LaterColumns { get; set; }

        public Paragraph? Current { get; set; }

        /// <summary>The inlines new content goes to: the open paragraph's, or a link's in it.</summary>
        public NodeCollection<Inline>? Target { get; set; }

        /// <summary>The link the target belongs to.</summary>
        public LinkSpec? TargetLink { get; set; }

        /// <summary>The run text was last added to, and the properties and state it was made with.</summary>
        public (Run Run, FoStyle Style, InlineState State)? LastRun { get; set; }

        /// <summary>Space waiting to go before the next paragraph.</summary>
        public double PendingSpace { get; set; }

        /// <summary>A break waiting to go before the next paragraph.</summary>
        public BreakKind? PendingBreak { get; set; }

        /// <summary>Ids waiting to become bookmarks at the start of the next paragraph.</summary>
        public List<string> PendingIds { get; } = [];

        /// <summary>Floats waiting for a paragraph to anchor them.</summary>
        public List<Inline> PendingFloats { get; } = [];

        /// <summary>Page markers (class and text) waiting for the next paragraph, which starts the block they belong to.</summary>
        public List<(string Class, string Text, int Table)>? PendingMarkers { get; set; }

        /// <summary>Whether the open line holds a leader that fills it.</summary>
        public bool FilledLine { get; set; }

        /// <summary>Whether a collapsible space is dropped here: at a line's start or after a space.</summary>
        public bool AtLineStart { get; set; } = true;

        /// <summary>The frame the open paragraph was made for.</summary>
        public Frame? CurrentFrame { get; set; }
    }

    /// <summary>A block whose inline content makes paragraphs: its properties, and the paragraphs made in it and in the blocks it holds.</summary>
    private sealed class Frame(FoStyle style, Frame? parent)
    {
        public FoStyle Style { get; } = style;

        public Frame? Parent { get; } = parent;

        public List<Paragraph> Paragraphs { get; } = [];

        /// <summary>Whether a paragraph of this block's own text was made, so text-indent is used up.</summary>
        public bool Started { get; set; }

        /// <summary>The background the block's paragraphs are shaded with: its own, or the enclosing block's.</summary>
        public Shading? Background { get; init; }
    }

    /// <summary>A link's target: an address outside the document or an id in it.</summary>
    private sealed record LinkSpec(string? Address, string? Anchor);

    /// <summary>What an inline passes on to the text in it beyond its inherited properties: decorations, background, baseline shift and link.</summary>
    private readonly record struct InlineState(bool Underline, bool Overline, bool Strike, Rgba8? Background, double Shift, LinkSpec? Link);

    // ---- The walk ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The content of a formatting object: text and inline objects go into the paragraphs of <paramref name="frame"/> (text
    /// outside any block is ignored white space), blocks into the flow.
    /// </summary>
    private void Content(FoElement parent, FoStyle style, Flow flow, Frame? frame, InlineState state = default, int depth = 0)
    {
        if (depth > options.Limits.MaxDepth)
        {
            return;
        }

        foreach (object child in parent.Children)
        {
            if (child is string text)
            {
                if (frame is not null)
                {
                    AddText(text, style, flow, frame, state);
                }
                else if (!string.IsNullOrWhiteSpace(text))
                {
                    // Text straight in a flow or a cell belongs to no block; it is read as one.
                    AddText(text, style, flow, new Frame(style, null), state);
                }
            }
            else
            {
                Element((FoElement)child, style, flow, frame, state, depth + 1);
            }
        }
    }

    private void Element(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        ElementContent(element, parentStyle, flow, frame, state, depth);
        MarkIfCited(element, flow);
    }

    /// <summary>Marks where an element ends when a fo:page-number-citation-last cites it.</summary>
    private void MarkIfCited(FoElement element, Flow flow)
    {
        if (lastCited.Count > 0 && element.Attribute("id")?.Trim() is { Length: > 0 } id && lastCited.Contains(id))
        {
            MarkEnd(id, flow);
        }
    }

    /// <summary>A hidden bookmark where a cited element ends, in the paragraph its content ended in, for its last page.</summary>
    private void MarkEnd(string id, Flow flow)
    {
        string name = LastPagePrefix + id;
        Paragraph? last = flow.Current ?? LastParagraphOf(flow.Container);
        if (last is null || !bookmarkNames.Add(name))
        {
            return;
        }

        last.Inlines.Add(new BookmarkStart(document, name));
        last.Inlines.Add(new BookmarkEnd(document, name));
    }

    /// <summary>The last paragraph under a node in document order, looked for from its end.</summary>
    private static Paragraph? LastParagraphOf(Node node)
    {
        for (int i = node.ChildCount - 1; i >= 0; i--)
        {
            if (LastParagraphOf(node.GetChild(i)) is { } found)
            {
                return found;
            }
        }

        return node as Paragraph;
    }

    private void ElementContent(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        if (!element.IsFo)
        {
            UnknownElement(element);
            return;
        }

        switch (element.LocalName)
        {
            case "block":
                Block(element, parentStyle, flow, frame, state, depth);
                return;
            case "block-container":
                BlockContainerElement(element, parentStyle, flow, frame, state, depth);
                return;
            case "table-and-caption":
                TableAndCaption(element, parentStyle, flow, frame, state, depth);
                return;
            case "table":
                Table(element, parentStyle, flow, frame, state, depth);
                return;
            case "list-block":
                ListBlock(element, parentStyle, flow, frame, state, depth);
                return;
            case "marker":
                Marker(element, flow);
                return;
            case "title":
                return;
            case "retrieve-marker":
                RetrieveMarker(element, parentStyle, flow, frame, state, depth);
                return;
            case "retrieve-table-marker":
                RetrieveMarker(element, parentStyle, flow, frame, state, depth, table: true);
                return;
            case "change-bar-begin":
                ChangeBarBegin(element, parentStyle, flow);
                return;
            case "change-bar-end":
                activeBars.Remove(element.Attribute("change-bar-class")?.Trim() ?? "");
                return;
            case "index-page-citation-list" or "index-range-begin" or "index-range-end" or "scaling-value-citation":
                Warn(ConversionWarningKind.FieldsFlattened, $"Index citations ({element}), left out");
                return;
            case "initial-property-set":
                Warn(ConversionWarningKind.FormattingDropped, "First-line formatting (fo:initial-property-set)");
                return;
            case "multi-switch":
                // The first case is the one shown at first (XSL 1.1, 6.9.3), and paged media shows nothing else.
                if (element.FirstFo("multi-case") is { } shown)
                {
                    FoStyle switchStyle = StyleOf(element, parentStyle, flow.Width);
                    AddId(element, flow, frame is not null && flow.Current is not null);
                    Content(shown, StyleOf(shown, switchStyle, flow.Width), flow, frame, state, depth);
                }

                return;
            case "multi-properties":
                {
                    FoStyle multi = StyleOf(element, parentStyle, flow.Width);
                    foreach (FoElement wrapper in element.Fo("wrapper"))
                    {
                        Element(wrapper, multi, flow, frame, state, depth + 1);
                    }

                    return;
                }
        }

        if (frame is null && IsInline(element))
        {
            // An inline straight in a flow or a cell: a block of its own, as a formatter makes an anonymous one.
            frame = new Frame(parentStyle, null);
        }

        switch (element.LocalName)
        {
            case "wrapper" or "multi-toggle" or "multi-case" or "folio-prefix" or "folio-suffix" or "index-key-reference":
                {
                    // A wrapper only passes its properties on (XSL 1.1, 6.13.12).
                    FoStyle style = StyleOf(element, parentStyle, flow.Width);
                    AddId(element, flow, frame is not null);
                    Content(element, style, flow, frame, frame is null ? state : Decorate(style, state), depth);
                    return;
                }

            case "inline" or "bidi-override":
                InlineElement(element, parentStyle, flow, frame!, state, depth);
                return;
            case "basic-link":
                BasicLink(element, parentStyle, flow, frame!, state, depth);
                return;
            case "character":
                {
                    FoStyle style = StyleOf(element, parentStyle, flow.Width);
                    AddId(element, flow, true);
                    if (element.Attribute("character") is { Length: > 0 } character)
                    {
                        AddText(character, style, flow, frame!, Decorate(style, state), literal: true);
                    }

                    return;
                }

            case "page-number":
                PageNumber(element, parentStyle, flow, frame!, state);
                return;
            case "page-number-citation" or "page-number-citation-last":
                PageCitation(element, parentStyle, flow, frame!, state);
                return;
            case "leader":
                Leader(element, parentStyle, flow, frame!, state);
                return;
            case "external-graphic":
                ExternalGraphic(element, parentStyle, flow, frame!, state);
                return;
            case "instream-foreign-object":
                ForeignObject(element, parentStyle, flow, frame!, state);
                return;
            case "footnote":
                FootnoteElement(element, parentStyle, flow, frame!, state, depth);
                return;
            case "float":
                FloatElement(element, parentStyle, flow, frame, state, depth);
                return;
            case "inline-container":
                InlineContainer(element, parentStyle, flow, frame!, state, depth);
                return;
            default:
                UnknownElement(element);
                return;
        }
    }

    private static bool IsInline(FoElement element) => element.LocalName is "inline" or "bidi-override" or "basic-link" or "character" or "page-number"
        or "page-number-citation" or "page-number-citation-last" or "leader" or "external-graphic" or "instream-foreign-object" or "footnote"
        or "inline-container";

    // ---- Blocks -----------------------------------------------------------------------------------------------------

    private void Block(FoElement element, FoStyle parentStyle, Flow flow, Frame? outer, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        Close(flow);
        if (outer is not null && outer.Paragraphs.Count > 0)
        {
            outer.Started = true;
        }

        bool span = SpanAll(style, flow);
        BreakBefore(style, flow);
        if (NeedsBox(element, style))
        {
            BoxedBlock(element, style, flow, outer, state, depth);
            if (span)
            {
                EndSpan(flow);
            }

            return;
        }

        Border? top = style.Border(FoEdge.Before);
        Border? bottom = style.Border(FoEdge.After);
        Border? start = style.Border(FoEdge.Start);
        Border? end = style.Border(FoEdge.End);
        double paddingBefore = style.Padding(FoEdge.Before);
        double paddingAfter = style.Padding(FoEdge.After);
        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.Before)) + (top is null ? paddingBefore : 0);
        AddId(element, flow, false);
        Frame frame = new(style, outer) { Background = Background(style) ?? outer?.Background };
        BlockContainer started = flow.Container;
        int firstBlock = flow.Container.Blocks.Count;
        Paragraph? before = firstBlock > 0 ? flow.Container.Blocks[firstBlock - 1] as Paragraph : null;
        Content(element, style, flow, frame, Decorate(style, state with { Background = null }), depth);
        Close(flow);
        if (flow.Container != started)
        {
            // A page break started a section with other columns: what the block made there starts at its top.
            firstBlock = 0;
        }

        if (StructureRole(style) is { } role)
        {
            document.StructureRoles ??= new(ReferenceEqualityComparer.Instance);
            foreach (Paragraph paragraph in frame.Paragraphs)
            {
                document.StructureRoles[paragraph] = role;
            }
        }

        // keep-together on a block of several paragraphs keeps them on one page, as a group.
        if (style.Has("keep-together") || style.Has("keep-together.within-page") || style.Has("keep-together.within-column"))
        {
            if (style.Keeps("keep-together") && flow.Container.Blocks.Count - firstBlock > 1)
            {
                Group(flow.Container.Blocks, firstBlock);
            }
        }

        if (frame.Paragraphs.Count > 0)
        {
            if (top is not null)
            {
                frame.Paragraphs[0].Format.BorderTop = top with { Space = paddingBefore };
            }

            if (bottom is not null)
            {
                frame.Paragraphs[^1].Format.BorderBottom = bottom with { Space = paddingAfter };
            }

            // conditionality="retain" closes the box at a break inside a paragraph; the default, discard, leaves it open.
            (bool, bool, bool) kept = (top is not null && Retains(style, "before"), bottom is not null && Retains(style, "after"), false);
            if (kept != default)
            {
                foreach (Paragraph paragraph in frame.Paragraphs)
                {
                    paragraph.RetainedBorders = kept;
                }
            }

            // clear starts the block below the floats on the sides it names.
            int clear = style.Keyword("clear") switch
            {
                "left" => 1,
                "right" => 2,
                "start" or "inside" => style.RightToLeft ? 2 : 1,
                "end" or "outside" => style.RightToLeft ? 1 : 2,
                "both" => 3,
                _ => 0,
            };
            if (clear != 0)
            {
                (document.Clears ??= [])[frame.Paragraphs[0]] = clear;
            }

            if (WordSpaceShrink(style) is float shrink)
            {
                document.SpaceShrinks ??= new(ReferenceEqualityComparer.Instance);
                foreach (Paragraph paragraph in frame.Paragraphs)
                {
                    document.SpaceShrinks[paragraph] = shrink;
                }
            }

            // Space before is dropped at the top of a page unless kept there, as a margin's is.
            if (style.Keyword("space-before.conditionality") == "retain" || style.SpaceFromMargin(FoEdge.Before))
            {
                Paragraph first = frame.Paragraphs[0];
                first.RetainedBorders = first.RetainedBorders with { Space = true };
            }

            Border? left = style.RightToLeft ? end : start;
            Border? right = style.RightToLeft ? start : end;
            foreach (Paragraph paragraph in frame.Paragraphs)
            {
                if (left is not null)
                {
                    paragraph.Format.BorderLeft = left with { Space = style.Padding(style.RightToLeft ? FoEdge.End : FoEdge.Start) };
                }

                if (right is not null)
                {
                    paragraph.Format.BorderRight = right with { Space = style.Padding(style.RightToLeft ? FoEdge.Start : FoEdge.End) };
                }
            }

            if (style.Keeps("keep-with-next"))
            {
                frame.Paragraphs[^1].Format.KeepWithNext = true;
            }
        }
        else if (top is not null || bottom is not null)
        {
            // An empty block with a border (a rule): one empty paragraph that shows it.
            Paragraph rule = NewParagraph(flow, frame);
            rule.Format.BorderBottom = (bottom ?? top)! with { Space = 0 };
            rule.Format.LineSpacingRule = LineSpacingRule.Exactly;
            rule.Format.LineSpacing = 0.01;
            Close(flow);
        }

        if (style.Keeps("keep-with-previous") && before is not null)
        {
            before.Format.KeepWithNext = true;
        }

        flow.PendingSpace = Collapse(flow.PendingSpace, (bottom is null ? paddingAfter : 0) + style.Space(FoEdge.After));
        BreakAfter(style, flow);
        if (span)
        {
            EndSpan(flow);
        }
    }

    /// <summary>
    /// Whether a block is drawn as a box around its blocks: a block container with a size or decorations, or a block whose
    /// background or borders frame blocks, tables or lists inside it, which paragraph borders and shading cannot show.
    /// </summary>
    private static bool NeedsBox(FoElement element, FoStyle style)
    {
        bool decorated = Background(style) is not null || style.Border(FoEdge.Before) is not null || style.Border(FoEdge.After) is not null
            || style.Border(FoEdge.Start) is not null || style.Border(FoEdge.End) is not null;
        if (element.Is("block-container"))
        {
            return decorated || style.Length("inline-progression-dimension") is not null || style.Length("width") is not null
                || style.Length("block-progression-dimension") is not null || style.Length("height") is not null;
        }

        return decorated && element.Elements.Any(e => e.IsFo && e.LocalName is "block" or "block-container" or "table" or "table-and-caption" or "list-block");
    }

    /// <summary>A block container (XSL 1.1, 6.5.3): a block whose size and position it may set itself.</summary>
    private void BlockContainerElement(FoElement element, FoStyle parentStyle, Flow flow, Frame? outer, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        if (style.Keyword("absolute-position") is "absolute" or "fixed")
        {
            PositionedContainer(element, style, flow, outer, state, depth);
            return;
        }

        if (Orientation(style) != 0)
        {
            TurnedContainer(element, style, flow, state, depth);
            return;
        }

        Block(element, parentStyle, flow, outer, state, depth);
    }

    /// <summary>reference-orientation as a turn of 0, 90, 180 or 270 degrees anticlockwise; other values are 0.</summary>
    private static int Orientation(FoStyle style) => style.Get("reference-orientation") is [{ IsNumeric: true } turn, ..]
        ? turn.Number switch
        {
            90 or -270 => 90,
            180 or -180 => 180,
            270 or -90 => 270,
            _ => 0,
        }
        : 0;

    /// <summary>display-align as the vertical alignment of a box's content.</summary>
    private static VerticalAlignment DisplayAlign(FoStyle style) => style.Keyword("display-align") switch
    {
        "center" => VerticalAlignment.Center,
        "after" => VerticalAlignment.Bottom,
        _ => VerticalAlignment.Top,
    };

    /// <summary>
    /// A block container whose content is turned (reference-orientation): a text box in a paragraph of its own, of the
    /// width and height it gives, its content laid out across the turned frame and drawn turned.
    /// </summary>
    private void TurnedContainer(FoElement element, FoStyle style, Flow flow, InlineState state, int depth)
    {
        Close(flow);
        BreakBefore(style, flow);
        bool broke = BreakHere(flow, style);
        Shape box = TurnedBox(element, style, flow.Width, state, depth, out _);
        Paragraph paragraph = new(document);
        paragraph.Format.SpaceBefore = broke && !KeepsSpaceBefore(style) ? 0 : Math.Max(0, Collapse(flow.PendingSpace, style.Space(FoEdge.Before)));
        paragraph.Format.LineSpacing = 1;
        paragraph.Format.LineSpacingRule = LineSpacingRule.Multiple;

        // A tiny mark keeps the line's depth below the box to almost nothing, so the box takes only its own height.
        paragraph.MarkFormat.Size = 1;
        paragraph.Format.LeftIndent = Math.Max(0, style.StartIndent - flow.Origin + flow.ShiftLeft);
        paragraph.Inlines.Add(box);
        flow.Container.Blocks.Add(paragraph);
        flow.PendingSpace = style.Space(FoEdge.After);
        AddId(element, flow, false);
        BreakAfter(style, flow);
    }

    /// <summary>
    /// The text box a block container makes: its size (from width and height, which are the turned frame's; with the content
    /// turned a quarter, a missing height is the available width), its borders, padding and background, and its content
    /// in the frame turned by reference-orientation and placed by display-align.
    /// </summary>
    private Shape TurnedBox(FoElement element, FoStyle style, double available, InlineState state, int depth, out bool fits)
    {
        int turn = Orientation(style);
        bool sideways = turn is 90 or 270;
        // The sizes are the turned frame's, as FOP reads them: a quarter turn puts the width down the page.
        double? across = style.Length("inline-progression-dimension") ?? style.Length("width");
        double? down = style.Length("block-progression-dimension") ?? style.Length("height");
        double padX = style.Padding(FoEdge.Start) + style.Padding(FoEdge.End), padY = style.Padding(FoEdge.Before) + style.Padding(FoEdge.After);
        double frameWidth = Math.Clamp(across ?? (sideways ? 144 : available), 1, 14400);
        fits = down is null && !sideways;
        double frameHeight = Math.Clamp(down ?? (sideways ? available : 12), 1, 14400);
        double w = (sideways ? frameHeight : frameWidth) + padX;
        double h = (sideways ? frameWidth : frameHeight) + padY;
        Shape box = new(document, ShapeKind.Rectangle, w, h)
        {
            Fill = Background(style)?.Fill,
            Outline = style.Border(FoEdge.Before),
            TextInsets = (style.Padding(FoEdge.Start), style.Padding(FoEdge.Before), style.Padding(FoEdge.End), style.Padding(FoEdge.After)),
            FitToText = fits,
            TextVerticalAlignment = DisplayAlign(style),
        };
        box.TextOrientation = turn;
        TextBoxStory story = box.AddTextBox();
        FoStyle inner = style.Within(frameWidth);
        Flow inside = new(story, frameWidth);
        Content(element, inner, inside, new Frame(inner, null), state with { Background = null }, depth);
        Finish(inside);
        return box;
    }

    /// <summary>
    /// A block drawn as a box: its blocks in a group whose box has the block's borders, padding and background, and the
    /// width it asks for. Inside, indents are measured from the box's content edges.
    /// </summary>
    private void BoxedBlock(FoElement element, FoStyle style, Flow flow, Frame? outer, InlineState state, int depth)
    {
        Close(flow);
        bool container = element.Is("block-container");
        double width = flow.Width;
        double startEdge = style.StartIndent - style.Padding(FoEdge.Start) - style.BorderWidth(FoEdge.Start);
        double endEdge = style.EndIndent - style.Padding(FoEdge.End) - style.BorderWidth(FoEdge.End);
        double marginStart = startEdge - flow.Origin + (style.RightToLeft ? flow.ShiftRight : flow.ShiftLeft);
        double marginEnd = endEdge - flow.EndOrigin + (style.RightToLeft ? flow.ShiftLeft : flow.ShiftRight);
        Border? start = style.Border(FoEdge.Start);
        Border? end = style.Border(FoEdge.End);
        TableWidth boxWidth = TableWidth.Auto;
        double? given = style.Length("inline-progression-dimension") ?? style.Length("width");
        if (given is > 0)
        {
            // A container's width is its content's; the box's takes in its padding and borders.
            double content = container ? given.Value : given.Value - style.Padding(FoEdge.Start) - style.Padding(FoEdge.End) - style.BorderWidth(FoEdge.Start) - style.BorderWidth(FoEdge.End);
            boxWidth = TableWidth.Points(content + style.Padding(FoEdge.Start) + style.Padding(FoEdge.End) + style.BorderWidth(FoEdge.Start) + style.BorderWidth(FoEdge.End));
        }

        double minHeight = 0;
        if ((style.Length("block-progression-dimension") ?? style.Length("height")) is > 0 and double height)
        {
            minHeight = height + style.Padding(FoEdge.Before) + style.Padding(FoEdge.After) + style.BorderWidth(FoEdge.Before) + style.BorderWidth(FoEdge.After);
            if (style.Keyword("overflow") is "hidden" or "error-if-overflow")
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Block containers that clip their content, shown in full");
            }
        }

        bool broke = BreakHere(flow, style);
        BoxStyle box = new()
        {
            MarginTop = broke && !KeepsSpaceBefore(style) ? 0 : Math.Max(0, Collapse(flow.PendingSpace, style.Space(FoEdge.Before))),
            MarginLeft = style.RightToLeft ? marginEnd : marginStart,
            MarginRight = style.RightToLeft ? marginStart : marginEnd,
            PaddingTop = style.Padding(FoEdge.Before) + style.UnseenBorderWidth(FoEdge.Before),
            PaddingBottom = style.Padding(FoEdge.After) + style.UnseenBorderWidth(FoEdge.After),
            PaddingLeft = style.Padding(style.RightToLeft ? FoEdge.End : FoEdge.Start) + style.UnseenBorderWidth(style.RightToLeft ? FoEdge.End : FoEdge.Start),
            PaddingRight = style.Padding(style.RightToLeft ? FoEdge.Start : FoEdge.End) + style.UnseenBorderWidth(style.RightToLeft ? FoEdge.Start : FoEdge.End),
            BorderTop = style.Border(FoEdge.Before),
            BorderBottom = style.Border(FoEdge.After),
            BorderLeft = style.RightToLeft ? end : start,
            BorderRight = style.RightToLeft ? start : end,
            Background = Background(style) is { } shading ? shading.Fill : null,
            Width = boxWidth,
            MinHeight = minHeight,
            ContentAlignment = container ? DisplayAlign(style) : VerticalAlignment.Top,
        };
        flow.PendingSpace = 0;

        // Inside a container, a reference area of its own, start-indent is measured from its content edge; inside a block's
        // box from the edge the block's content starts at.
        double innerWidth = Math.Max(1, boxWidth.Unit == WidthUnit.Points ? boxWidth.Value - box.Horizontal : width - box.MarginsX - box.Horizontal);
        FoStyle innerStyle = container ? style.Within(innerWidth) : style;
        Flow inside = new(flow.Container, container ? innerWidth : width)
        {
            Origin = container ? 0 : style.StartIndent,
            EndOrigin = container ? 0 : style.EndIndent,
            Static = flow.Static,
            Section = null,
        };
        inside.PendingIds.AddRange(flow.PendingIds);
        flow.PendingIds.Clear();
        AddId(element, inside, false);
        int first = flow.Container.Blocks.Count;
        Paragraph? before = first > 0 ? flow.Container.Blocks[first - 1] as Paragraph : null;
        Frame frame = new(innerStyle, null);
        Content(element, innerStyle, inside, frame, Decorate(style, state with { Background = null }), depth);
        Close(inside);
        if (inside.PendingFloats.Count > 0 || inside.PendingIds.Count > 0)
        {
            Finish(inside);
        }

        // A break after the last block inside comes after the box.
        flow.PendingBreak = inside.PendingBreak;

        ContentControl group = new(document) { Box = box };
        group.Properties.Kind = ContentControlKind.Group;
        if (style.Keeps("keep-together"))
        {
            group.Paging = new GroupPaging { KeepTogether = true };
        }

        MoveFrom(flow.Container.Blocks, first, group.Blocks);
        if (group.Blocks.Count == 0)
        {
            group.Blocks.Add(new Paragraph(document));
        }

        // With no border or padding between them, the box's space and its first or last block's space are adjacent and
        // resolve into one (XSL 1.1, 4.3.1), outside the box's background as CSS collapses margins.
        if (!container && box.BorderTop is null && box.PaddingTop <= 0 && group.Blocks[0] is Paragraph { Format.SpaceBefore: > 0 } opening)
        {
            group.Box = box with { MarginTop = Collapse(box.MarginTop, opening.Format.SpaceBefore.Value) };
            opening.Format.SpaceBefore = 0;
        }

        bool openBottom = !container && box.BorderBottom is null && box.PaddingBottom <= 0;
        if (!openBottom && inside.PendingSpace > 0 && group.Blocks[^1] is Paragraph last)
        {
            last.Format.SpaceAfter = (last.Format.SpaceAfter ?? 0) + inside.PendingSpace;
        }

        flow.Container.Blocks.Add(group);
        if (style.Keeps("keep-with-previous") && before is not null)
        {
            before.Format.KeepWithNext = true;
        }

        flow.PendingSpace = openBottom ? Collapse(Math.Max(0, inside.PendingSpace), style.Space(FoEdge.After)) : style.Space(FoEdge.After);
        BreakAfter(style, flow);
    }

    /// <summary>
    /// An absolutely positioned block container: a text box floating over the page at the offsets it gives, from the page
    /// (fixed) or from the region it is in (absolute).
    /// </summary>
    private void PositionedContainer(FoElement element, FoStyle style, Flow flow, Frame? outer, InlineState state, int depth)
    {
        bool page = style.Keyword("absolute-position") == "fixed";
        double region = flow.Width;
        Shape box = TurnedBox(element, style, region, state, depth, out _);

        // left and top place the box's outer edge; right and bottom count from the region's far edges.
        double left = style.Length("left") ?? 0;
        double top = style.Length("top") ?? 0;
        if (style.Length("right") is { } right && style.Length("left") is null)
        {
            left = (page ? sectionGeometry?.Width ?? region : region) - right - box.Width;
        }

        if (style.Length("bottom") is { } bottom && style.Length("top") is null)
        {
            double tall = sectionGeometry is { } geometry
                ? (page ? geometry.Height : geometry.Height - geometry.MarginTop - geometry.MarginBottom - geometry.BodyTop - geometry.BodyBottom)
                : 0;
            top = tall > 0 ? tall - bottom - box.Height : top;
        }

        box.Floating = new FloatingPlacement
        {
            HorizontalAnchor = page ? HorizontalAnchor.Page : HorizontalAnchor.Margin,
            HorizontalOffset = left,
            VerticalAnchor = page ? VerticalAnchor.Page : VerticalAnchor.Margin,
            VerticalOffset = top,
            Wrap = WrapMode.InFrontOfText,
            DistanceLeft = 0,
            DistanceRight = 0,
        };
        if (flow.Current is not null && outer is not null)
        {
            Target(flow, outer, state.Link).Add(box);
        }
        else
        {
            flow.PendingFloats.Add(box);
        }
    }

    /// <summary>The change bars begun and not yet ended, by class: each marks the paragraphs made until it ends.</summary>
    private readonly Dictionary<string, ChangeBar> activeBars = new(StringComparer.Ordinal);

    /// <summary>
    /// fo:change-bar-begin (XSL 1.1, 6.13.1): a bar of its class beside the paragraph it starts in and each one after, until
    /// the fo:change-bar-end of its class. A bar of style none (the initial value) is not drawn.
    /// </summary>
    private void ChangeBarBegin(FoElement element, FoStyle parentStyle, Flow flow)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        string name = element.Attribute("change-bar-class")?.Trim() ?? "";
        string barStyle = style.Keyword("change-bar-style") ?? "none";
        if (barStyle is "none" or "hidden" || activeBars.Count >= 16)
        {
            return;
        }

        double width = style.Get("change-bar-width") switch
        {
            [{ Kind: FoValueKind.Name, Text: "thin" }, ..] => 0.5,
            [{ Kind: FoValueKind.Name, Text: "thick" }, ..] => 2,
            [{ IsNumeric: true } value, ..] => Math.Clamp(value.Resolve(0), 0.1, 72),
            [{ Kind: FoValueKind.Name, Text: "medium" }, ..] => 1,
            _ => 6,
        };
        ChangeBar bar = new(style.Color("change-bar-color") ?? style.Color("color") ?? new Rgba8(0, 0, 0, 255), width,
            Math.Clamp(style.Length("change-bar-offset") ?? 6, -720, 720), style.Keyword("change-bar-placement") ?? "start",
            barStyle is "dotted" or "dashed" or "double" ? barStyle : "solid");
        activeBars[name] = bar;
        if (flow.Current is { } current)
        {
            List<ChangeBar> bars = (document.ChangeBars ??= []).TryGetValue(current, out List<ChangeBar>? existing) ? existing : document.ChangeBars[current] = [];
            bars.Add(bar);
        }
    }

    /// <summary>
    /// How far word-spacing (XSL 1.1, 7.17.8) lets a justified line's spaces shrink, as a share of a space (taken as a quarter
    /// of the font size): its optimum less its minimum. Null for normal, which shrinks as the document's default does.
    /// </summary>
    private static float? WordSpaceShrink(FoStyle style)
    {
        if (style.Component("word-spacing", "optimum") is not [{ IsNumeric: true } optimum, ..]
            || style.Component("word-spacing", "minimum", "optimum") is not [{ IsNumeric: true } minimum, ..])
        {
            return null;
        }

        double space = style.FontSize / 4;
        return (float)Math.Clamp((optimum.Resolve(style.FontSize) - minimum.Resolve(style.FontSize)) / space, 0, 1);
    }

    /// <summary>Whether a block keeps its border or padding on one edge at breaks (conditionality="retain").</summary>
    private static bool Retains(FoStyle style, string edge)
        => style.Keyword($"border-{edge}-width.conditionality") == "retain" || style.Keyword($"padding-{edge}.conditionality") == "retain";

    /// <summary>Moves the blocks from <paramref name="first"/> on into a group kept on one page.</summary>
    private void Group(NodeCollection<Block> blocks, int first)
    {
        ContentControl group = new(document) { Paging = new GroupPaging { KeepTogether = true } };
        group.Properties.Kind = ContentControlKind.Group;
        MoveFrom(blocks, first, group.Blocks);
        blocks.Add(group);
    }

    /// <summary>Moves the blocks from <paramref name="first"/> on to the end of <paramref name="to"/>.</summary>
    private static void MoveFrom(NodeCollection<Block> from, int first, NodeCollection<Block> to)
    {
        // Taken from the end, so that the blocks left behind them are not renumbered each time.
        Block[] moved = new Block[from.Count - first];
        for (int i = moved.Length - 1; i >= 0; i--)
        {
            moved[i] = from[first + i];
            from.RemoveAt(first + i);
        }

        foreach (Block block in moved)
        {
            to.Add(block);
        }
    }

    /// <summary>The background colour of an object, as shading, or null.</summary>
    private static Shading? Background(FoStyle style)
    {
        if (style.Raw("background-image") is { } image && image != "none")
        {
            // Reported once per kind by the caller's warnings; images behind text are not drawn.
            _ = image;
        }

        return style.Color("background-color") is { } color ? Shading.Solid(DocumentColor.FromRgb(color)) : null;
    }

    private static double Collapse(double pending, double space)
    {
        return space >= 0 ? Math.Max(pending, space) : pending + space;
    }

    private void BreakBefore(FoStyle style, Flow flow)
    {
        switch (style.Keyword("break-before"))
        {
            case "page" or "odd-page" or "even-page":
                flow.PendingBreak = BreakKind.Page;
                if (style.Keyword("break-before") != "page")
                {
                    Warn(ConversionWarningKind.LayoutApproximated, "Breaks to an odd or even page, made page breaks");
                }

                break;
            case "column":
                flow.PendingBreak ??= BreakKind.Column;
                break;
        }

        if (style.Raw("background-image") is { } image && image != "none")
        {
            Warn(ConversionWarningKind.FormattingDropped, "Background images");
        }
    }

    /// <summary>
    /// Makes a waiting break before a table, a box or a turned container, none of which takes one itself: in an empty
    /// paragraph of no height before it. True when a break was waiting.
    /// </summary>
    private bool BreakHere(Flow flow, FoStyle style)
    {
        if (flow.PendingBreak is null || flow.Static)
        {
            return false;
        }

        if (flow.PendingBreak == BreakKind.Page && flow.LaterColumns is null && flow.Section is { } section && flow.Container == section.Body
            && section.Body.Blocks.Count == 0)
        {
            // Nothing stands before it in this section: the section itself starts the page.
            if (section.PageSetup.SectionStart == SectionStart.Continuous)
            {
                section.PageSetup.SectionStart = SectionStart.NewPage;
            }

            flow.PendingBreak = null;
            return true;
        }

        // Space, ids and markers waiting belong to what follows.
        double space = flow.PendingSpace;
        List<string> ids = [.. flow.PendingIds];
        List<Inline> floats = [.. flow.PendingFloats];
        List<(string Class, string Text, int Table)>? pageMarkers = flow.PendingMarkers;
        flow.PendingSpace = 0;
        flow.PendingIds.Clear();
        flow.PendingFloats.Clear();
        flow.PendingMarkers = null;
        Paragraph anchor = NewParagraph(flow, new Frame(style, null));
        anchor.Format.SpaceBefore = 0;
        anchor.Format.LineSpacingRule = LineSpacingRule.Exactly;
        anchor.Format.LineSpacing = 0.01;
        anchor.Format.BorderTop = null;
        anchor.Format.Shading = null;
        anchor.MarkFormat.Size = 1;
        breakAnchors.Add(anchor);
        Close(flow);
        flow.PendingSpace = space;
        flow.PendingIds.AddRange(ids);
        flow.PendingFloats.AddRange(floats);
        flow.PendingMarkers = pageMarkers;
        return true;
    }

    /// <summary>The paragraphs <see cref="BreakHere"/> made, which hold nothing of their own.</summary>
    private readonly HashSet<Paragraph> breakAnchors = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether space before an object stays at the top of a page.</summary>
    private static bool KeepsSpaceBefore(FoStyle style) =>
        style.Keyword("space-before.conditionality") == "retain" || style.SpaceFromMargin(FoEdge.Before);

    private static void BreakAfter(FoStyle style, Flow flow)
    {
        switch (style.Keyword("break-after"))
        {
            case "page" or "odd-page" or "even-page":
                flow.PendingBreak = BreakKind.Page;
                break;
            case "column":
                flow.PendingBreak ??= BreakKind.Column;
                break;
        }
    }

    /// <summary>
    /// A block with span="all" in a flow of several columns: the columns before it end in a continuous section of their own,
    /// and the block goes into a one-column continuous section; true when one was started.
    /// </summary>
    private bool SpanAll(FoStyle style, Flow flow)
    {
        // A span at the page break where later pages take other columns spans those.
        bool breaks = style.Keyword("break-before") is "page" or "odd-page" or "even-page";
        int columns = flow.LaterColumns is { } later && breaks ? later : flow.Columns;
        if (flow.Section is null || columns < 2 || style.Keyword("span") != "all" || style.Parent?.Element.Is("flow") != true)
        {
            return false;
        }

        Section section = NewSection(flow.Section, 1);
        if (columns != flow.Columns)
        {
            section.PageSetup.SectionStart = SectionStart.NewPage;
            TakeLaterGeometry(section, flow);
            flow.Columns = columns;
            flow.LaterColumns = null;
        }

        flow.Section = section;
        flow.Container = section.Body;
        currentSection = section;
        return true;
    }

    /// <summary>After a span="all" block: the flow goes on in a continuous section with the page's columns.</summary>
    private void EndSpan(Flow flow)
    {
        Close(flow);
        Section section = NewSection(flow.Section!, flow.Columns);
        flow.Section = section;
        flow.Container = section.Body;
        currentSection = section;
    }

    private Section NewSection(Section previous, int columns)
    {
        if (previous.Body.Blocks.Count == 0)
        {
            previous.Body.AddParagraph();
        }

        Section section = document.AddSection();
        section.MarkerScope = previous.MarkerScope;
        section.NoteSeparator = previous.NoteSeparator;
        section.PageTurn = previous.PageTurn;
        section.PageSetup.CopyRaw(previous.PageSetup);
        section.PageSetup.SectionStart = SectionStart.Continuous;
        section.PageSetup.PageNumberStart = null;
        section.PageSetup.DifferentFirstPage = null;
        if (columns > 1 && sectionGeometry is { } page)
        {
            section.PageSetup.ColumnCount = columns;
            section.PageSetup.ColumnSpacing = page.ColumnGap;
            section.PageSetup.EqualColumnWidths = true;
        }
        else
        {
            section.PageSetup.ColumnCount = null;
            section.PageSetup.ColumnSpacing = null;
            section.PageSetup.EqualColumnWidths = null;
        }

        return section;
    }

    /// <summary>An element's id: a bookmark at the next paragraph's start, or at the current position in a line.</summary>
    private void AddId(FoElement element, Flow flow, bool inline)
    {
        if (element.Attribute("id")?.Trim() is not { Length: > 0 } id || !bookmarkNames.Add(id))
        {
            return;
        }

        if (inline && flow.Current is not null && flow.Target is not null)
        {
            flow.Target.Add(new BookmarkStart(document, id));
        }
        else
        {
            flow.PendingIds.Add(id);
        }
    }

    // ---- Paragraphs ---------------------------------------------------------------------------------------------------

    /// <summary>The open paragraph's inlines (or a link's in it), opening a paragraph when there is none.</summary>
    private NodeCollection<Inline> Target(Flow flow, Frame frame, LinkSpec? link)
    {
        if (flow.Current is null)
        {
            NewParagraph(flow, frame);
        }

        if (link != flow.TargetLink)
        {
            if (link is null)
            {
                flow.Target = flow.Current!.Inlines;
            }
            else
            {
                Hyperlink hyperlink = new(document) { Address = link.Address, Anchor = link.Anchor };
                flow.Current!.Inlines.Add(hyperlink);
                flow.Target = hyperlink.Inlines;
            }

            flow.TargetLink = link;
            flow.LastRun = null;
        }

        return flow.Target!;
    }

    private Paragraph NewParagraph(Flow flow, Frame frame)
    {
        if (flow.PendingBreak == BreakKind.Page && !flow.Static && flow.Section is { } current && flow.Container == current.Body)
        {
            if (flow.LaterColumns is { } later)
            {
                // The first page break of a sequence whose later pages have other columns starts a section with them.
                Section next = NewSection(current, later);
                next.PageSetup.SectionStart = SectionStart.NewPage;
                TakeLaterGeometry(next, flow);
                flow.Section = next;
                flow.Container = next.Body;
                flow.Columns = later;
                flow.LaterColumns = null;
                flow.PendingBreak = null;
                currentSection = next;
            }
            else if (current.Body.Blocks.Count == 0)
            {
                // A page break at the start of a section: a continuous one (that a span="all" block began) starts on a new
                // page instead, and one that starts on a new page already needs no break.
                if (current.PageSetup.SectionStart == SectionStart.Continuous)
                {
                    current.PageSetup.SectionStart = SectionStart.NewPage;
                }

                flow.PendingBreak = null;
            }
        }

        Paragraph paragraph = new(document);
        flow.Container.Blocks.Add(paragraph);
        if (activeBars.Count > 0)
        {
            (document.ChangeBars ??= [])[paragraph] = [.. activeBars.Values];
        }

        if (flow.PendingMarkers is { } pendingMarkers)
        {
            paragraph.PageMarkers = pendingMarkers;
            flow.PendingMarkers = null;
        }

        flow.Current = paragraph;
        flow.Target = paragraph.Inlines;
        flow.TargetLink = null;
        flow.LastRun = null;
        flow.AtLineStart = true;
        flow.FilledLine = false;
        flow.CurrentFrame = frame;

        FoStyle style = frame.Style;
        ParagraphFormat format = paragraph.Format;
        format.SpaceBefore = Math.Max(0, flow.PendingSpace);
        flow.PendingSpace = 0;
        bool rtl = style.RightToLeft;
        string align = style.Keyword("text-align") ?? "start";
        format.Alignment = Alignment(align, rtl);
        if (format.Alignment == ParagraphAlignment.Justify && style.Keyword("text-align-last") == "justify")
        {
            format.Alignment = ParagraphAlignment.Distribute;
        }

        format.LeftIndent = style.StartIndent - flow.Origin + (rtl ? flow.ShiftRight : flow.ShiftLeft);
        format.RightIndent = style.EndIndent - flow.EndOrigin + (rtl ? flow.ShiftLeft : flow.ShiftRight);
        if (!frame.Started && style.Length("text-indent") is { } indent && indent != 0)
        {
            format.FirstLineIndent = indent;
        }

        frame.Started = true;
        double line = style.LineHeight;
        double size = style.FontSize;
        format.LineSpacingRule = line < size * 1.1 ? LineSpacingRule.Exactly : LineSpacingRule.AtLeastCentered;
        format.LineSpacing = Math.Max(0.5, line);
        if (rtl)
        {
            format.Bidi = true;
        }

        if (style.Keeps("keep-together"))
        {
            format.KeepTogether = true;
        }

        format.WidowControl = (style.Number("widows") ?? 2) >= 2 || (style.Number("orphans") ?? 2) >= 2;
        hyphenated.Add((paragraph, style.Keyword("hyphenate") == "true"));
        if (style.Keyword("hyphenate") == "true")
        {
            if (style.Number("hyphenation-push-character-count") is { } after and >= 1)
            {
                format.HyphenationMinAfter = (int)Math.Min(after, 32);
            }

            if (style.Number("hyphenation-remain-character-count") is { } before and >= 1)
            {
                format.HyphenationMinBefore = (int)Math.Min(before, 32);
            }

            if (style.Keyword("hyphenation-character") is { Length: > 0 } hyphen && hyphen != "‐")
            {
                format.HyphenCharacter = hyphen;
            }
        }

        if (frame.Background is { } shading)
        {
            format.Shading = shading;
        }

        if (flow.PendingBreak is { } pending)
        {
            if (pending == BreakKind.Page)
            {
                format.PageBreakBefore = true;
            }
            else
            {
                paragraph.Inlines.Add(new Break(document, BreakKind.Column));
            }

            flow.PendingBreak = null;
        }

        paragraph.MarkFormat.ShareRaw(RunFormatOf(style));
        for (Frame? f = frame; f is not null; f = f.Parent)
        {
            f.Paragraphs.Add(paragraph);
        }

        foreach (string id in flow.PendingIds)
        {
            paragraph.Inlines.Add(new BookmarkStart(document, id));
        }

        flow.PendingIds.Clear();
        if (flow.PendingFloats.Count > 0)
        {
            foreach (Inline floating in flow.PendingFloats)
            {
                paragraph.Inlines.Add(floating);
            }

            flow.PendingFloats.Clear();
        }

        return paragraph;
    }

    private static ParagraphAlignment Alignment(string align, bool rtl) => align switch
    {
        "center" => ParagraphAlignment.Center,
        "end" or "outside" => ParagraphAlignment.Right,
        "right" => rtl ? ParagraphAlignment.Left : ParagraphAlignment.Right,
        "left" => rtl ? ParagraphAlignment.Right : ParagraphAlignment.Left,
        "justify" => ParagraphAlignment.Justify,
        _ => ParagraphAlignment.Left,
    };

    /// <summary>Ends the open paragraph: collapsible white space at its end is dropped.</summary>
    private static void Close(Flow flow)
    {
        if (flow.Current is not { } paragraph)
        {
            return;
        }

        TrimEnd(paragraph.Inlines);
        if (paragraph.Format.LineSpacingRule == LineSpacingRule.Exactly && paragraph.Format.LineSpacing > 0.01
            && paragraph.Inlines.Any(i => i is Picture or Shape or Island))
        {
            // A line height below the font's would cut a picture: the line grows to it, as a formatter's line does.
            paragraph.Format.LineSpacingRule = LineSpacingRule.AtLeastCentered;
        }

        flow.Current = null;
        flow.Target = null;
        flow.TargetLink = null;
        flow.LastRun = null;
        flow.AtLineStart = true;
        flow.CurrentFrame = null;
    }

    private static void TrimEnd(NodeCollection<Inline> inlines)
    {
        for (int i = inlines.Count - 1; i >= 0; i--)
        {
            switch (inlines[i])
            {
                case Run run:
                    string trimmed = run.Text.TrimEnd(' ');
                    if (trimmed.Length > 0)
                    {
                        run.Text = trimmed;
                        return;
                    }

                    run.Remove();
                    continue;
                case Hyperlink link:
                    TrimEnd(link.Inlines);
                    return;
                case BookmarkStart:
                    continue;
                default:
                    return;
            }
        }
    }

    /// <summary>At the end of a story: ids and floats still waiting go in its last paragraph, and an empty story gets one paragraph.</summary>
    private void Finish(Flow flow)
    {
        Close(flow);
        if (flow.Container.Blocks.Count == 0 || flow.PendingIds.Count > 0 || flow.PendingFloats.Count > 0)
        {
            Paragraph last = flow.Container.Blocks.Count > 0 && flow.Container.Blocks[^1] is Paragraph p ? p : flow.Container.AddParagraph();
            foreach (string id in flow.PendingIds)
            {
                last.Inlines.Add(new BookmarkStart(document, id));
            }

            foreach (Inline floating in flow.PendingFloats)
            {
                last.Inlines.Add(floating);
            }

            flow.PendingIds.Clear();
            flow.PendingFloats.Clear();
        }

        if (flow.PendingSpace > 0 && flow.Container.Blocks[^1] is Paragraph final && !flow.Static)
        {
            final.Format.SpaceAfter = (final.Format.SpaceAfter ?? 0) + flow.PendingSpace;
        }

        flow.PendingSpace = 0;
    }

    // ---- Text -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Text in a line, white space handled as XSL says (7.16.7, 7.16.8, 7.16.12): line feeds kept as line breaks, turned into
    /// spaces or dropped; runs of spaces collapsed; spaces at the start and end of lines dropped.
    /// </summary>
    private void AddText(string text, FoStyle style, Flow flow, Frame frame, InlineState state, bool literal = false)
    {
        string linefeed = style.Keyword("linefeed-treatment") ?? "treat-as-space";
        bool collapse = style.Keyword("white-space-collapse") != "false";
        string treatment = style.Keyword("white-space-treatment") ?? "ignore-if-surrounding-linefeed";
        string transform = style.Keyword("text-transform") ?? "none";
        StringBuilder buffer = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n' && !literal)
            {
                switch (linefeed)
                {
                    case "preserve":
                        if (treatment is "ignore-if-surrounding-linefeed" or "ignore-if-before-linefeed" or "ignore")
                        {
                            TrimTrailingSpaces(buffer);
                        }

                        Emit(buffer, style, flow, frame, state, transform);
                        if (flow.Current is null || flow.Target is null)
                        {
                            Target(flow, frame, state.Link);
                        }
                        else
                        {
                            TrimEnd(flow.Target);
                        }

                        flow.Target!.Add(new Break(document, BreakKind.Line));
                        flow.FilledLine = false;
                        flow.LastRun = null;
                        flow.AtLineStart = true;
                        continue;
                    case "ignore":
                        continue;
                    case "treat-as-zero-width-space":
                        buffer.Append('​');
                        continue;
                    default:
                        c = ' ';
                        break;
                }
            }

            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (treatment == "ignore" || (treatment == "ignore-if-after-linefeed" && flow.AtLineStart && buffer.Length == 0))
                {
                    continue;
                }

                bool keep = treatment == "preserve";
                if (!keep && collapse && (flow.AtLineStart || (buffer.Length > 0 && buffer[^1] == ' ')))
                {
                    continue;
                }

                if (!keep && flow.AtLineStart && buffer.Length == 0 && treatment != "ignore-if-before-linefeed")
                {
                    continue;
                }

                buffer.Append(' ');
                flow.AtLineStart = collapse && !keep;
                continue;
            }

            buffer.Append(c);
            flow.AtLineStart = false;
        }

        Emit(buffer, style, flow, frame, state, transform);
    }

    private static void TrimTrailingSpaces(StringBuilder buffer)
    {
        while (buffer.Length > 0 && buffer[^1] == ' ')
        {
            buffer.Length--;
        }
    }

    /// <summary>Adds the buffered text as a run, or to the last run when it has the same look.</summary>
    private void Emit(StringBuilder buffer, FoStyle style, Flow flow, Frame frame, InlineState state, string transform)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        string text = buffer.ToString();
        buffer.Clear();

        // Text that may not wrap (wrap-option="no-wrap", keep-together.within-line) keeps its spaces from breaking the line.
        if (style.Keyword("wrap-option") == "no-wrap" || style.Get("keep-together.within-line") is [var within, ..] && !within.IsName("auto"))
        {
            text = text.Replace(' ', '\u00A0');
        }

        text = transform switch
        {
            "lowercase" => text.ToLower(Culture(style)),
            "capitalize" => Capitalize(text, flow),
            _ => text,
        };
        NodeCollection<Inline> target = Target(flow, frame, state.Link);
        if (flow.LastRun is { } last && ReferenceEquals(last.Style, style) && last.State == state && target.Count > 0 && ReferenceEquals(target[^1], last.Run))
        {
            last.Run.Text += text;
            return;
        }

        Run run = new(document, text);
        run.Format.ShareRaw(RunFormatOf(style));
        ApplyState(run.Format, state);
        target.Add(run);
        flow.LastRun = (run, style, state);
    }

    private static string Capitalize(string text, Flow flow)
    {
        StringBuilder result = new(text.Length);
        bool start = flow.Target is not { Count: > 0 } target || target[^1] is not Run { Text: [.., not ' '] };
        foreach (char c in text)
        {
            result.Append(start && char.IsLetter(c) ? char.ToUpperInvariant(c) : c);
            start = char.IsWhiteSpace(c);
        }

        return result.ToString();
    }

    private static CultureInfo Culture(FoStyle style)
    {
        try
        {
            return style.Keyword("language") is { Length: 2 or 3 } language && language != "none" ? CultureInfo.GetCultureInfo(language) : CultureInfo.InvariantCulture;
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>The decorations and background an inline object passes on to the text in it (text-decoration is not inherited, but it decorates what the object holds).</summary>
    private static InlineState Decorate(FoStyle style, InlineState state)
    {
        if (style.Get("text-decoration") is { Count: > 0 } values && !style.Element.Is("flow"))
        {
            foreach (FoValue value in values)
            {
                state = value.Text switch
                {
                    "underline" => state with { Underline = true },
                    "no-underline" => state with { Underline = false },
                    "overline" => state with { Overline = true },
                    "no-overline" => state with { Overline = false },
                    "line-through" => state with { Strike = true },
                    "no-line-through" => state with { Strike = false },
                    "none" => state with { Underline = false, Overline = false, Strike = false },
                    _ => state,
                };
            }
        }

        if (!style.Element.Is("block") && !style.Element.Is("block-container") && style.Color("background-color") is { } background)
        {
            state = state with { Background = background };
        }

        // A baseline shift moves the inline and everything in it.
        double shift = Shift(style);
        return shift == 0 ? state : state with { Shift = state.Shift + shift };
    }

    // ---- Run formatting ---------------------------------------------------------------------------------------------

    /// <summary>The run format for text with these properties: font, size, weight, style, colour, spacing and language.</summary>
    private RunFormat RunFormatOf(FoStyle style)
    {
        if (style.RunFormat is { } known)
        {
            return known;
        }

        RunFormat format = new();
        format.ReserveShareSlot();
        string family = FontFamily(style);
        format.FontAscii = family;
        format.FontHighAnsi = family;
        format.FontEastAsia = family;
        format.FontComplexScript = family;
        double size = Math.Round(style.FontSize * 2, MidpointRounding.AwayFromZero) / 2;
        format.Size = size;
        format.SizeComplexScript = size;
        bool bold = style.Get("font-weight") switch
        {
            [{ Kind: FoValueKind.Name, Text: "bold" or "bolder" }, ..] => true,
            [{ Kind: FoValueKind.Number } weight, ..] => weight.Number >= 600,
            _ => false,
        };
        if (bold)
        {
            format.Bold = true;
            format.BoldComplexScript = true;
        }

        if (style.Keyword("font-style") is "italic" or "oblique" or "backslant")
        {
            format.Italic = true;
            format.ItalicComplexScript = true;
        }

        if (style.Keyword("font-variant") == "small-caps")
        {
            format.SmallCaps = true;
        }

        if (style.Keyword("text-transform") == "uppercase")
        {
            format.AllCaps = true;
        }

        if (style.Color("color") is { } color && !(color.R == 0 && color.G == 0 && color.B == 0))
        {
            format.Color = DocumentColor.FromRgb(color);
        }

        if (style.Get("letter-spacing") is [{ IsNumeric: true } letter, ..] && letter.Number != 0)
        {
            format.Spacing = letter.Resolve(style.FontSize);
        }

        if (style.Get("word-spacing") is [{ IsNumeric: true } word, ..] && word.Number != 0)
        {
            format.WordSpacing = word.Resolve(style.FontSize);
        }

        if (style.Keyword("language") is { Length: 2 or 3 } language && language != "none")
        {
            format.Language = style.Keyword("country") is { Length: 2 } country && country != "none"
                ? $"{language.ToLowerInvariant()}-{country.ToUpperInvariant()}"
                : language.ToLowerInvariant();
        }

        if (style.Keyword("visibility") is "hidden" or "collapse")
        {
            format.Hidden = true;
        }

        style.RunFormat = format;
        return format;
    }

    /// <summary>The decorations, background and baseline shift that the enclosing inlines give a run.</summary>
    private static void ApplyState(RunFormat format, InlineState state)
    {
        if (state.Underline)
        {
            format.Underline = UnderlineStyle.Single;
        }

        if (state.Overline)
        {
            format.Overline = true;
        }

        if (state.Strike)
        {
            format.Strikethrough = true;
        }

        if (state.Background is { } background)
        {
            format.Shading = Shading.Solid(DocumentColor.FromRgb(background));
        }

        if (state.Shift != 0)
        {
            format.Position = Math.Round(state.Shift * 2) / 2;
        }
    }

    /// <summary>
    /// How far an inline object's own baseline-shift raises its text (XSL 1.1, 7.14.3): super and sub by a third and a fifth
    /// of the parent's font size, a length as given, a percentage of the line height.
    /// </summary>
    private static double Shift(FoStyle style)
    {
        if (!style.Has("baseline-shift"))
        {
            return 0;
        }

        double parentSize = style.Parent?.FontSize ?? style.FontSize;
        return style.Get("baseline-shift") switch
        {
            [{ Kind: FoValueKind.Name, Text: "super" }, ..] => parentSize / 3,
            [{ Kind: FoValueKind.Name, Text: "sub" }, ..] => -parentSize / 5,
            [{ IsNumeric: true } length, ..] => length.Resolve(style.LineHeight),
            _ => 0,
        };
    }

    /// <summary>
    /// The first family of font-family, read from its text so names with spaces stay whole; the generic families mapped to
    /// fonts. The rest of a list is kept as the document's hint for a font that is not there.
    /// </summary>
    private string FontFamily(FoStyle style)
    {
        for (FoStyle? s = style; s is not null; s = s.Parent)
        {
            if (s.Raw("font-family") is { } raw && raw != "inherit")
            {
                string? family = null;
                int at = 0;
                while (at <= raw.Length && family is null)
                {
                    int comma = raw.IndexOf(',', at);
                    int end = comma < 0 ? raw.Length : comma;
                    string name = raw[at..end].Trim().Trim('\'', '"').Trim();
                    at = end + 1;
                    if (name.Length > 0)
                    {
                        family = Generic(name);
                    }
                }

                if (family is not null)
                {
                    if (at < raw.Length)
                    {
                        HintFonts(family, raw[at..]);
                    }

                    return family;
                }
            }
        }

        return SansSerif;
    }

    private static string Generic(string name) => name.ToLowerInvariant() switch
    {
        "serif" or "times" => Serif,
        "sans-serif" or "sansserif" or "helvetica" or "cursive" or "fantasy" or "system-ui" => SansSerif,
        "monospace" or "courier" => Monospace,
        _ => name,
    };

    /// <summary>
    /// What the layout takes when <paramref name="family"/> is not there: the list's next font, then a font of the kind its
    /// generic family names. The model holds one of each.
    /// </summary>
    private void HintFonts(string family, string rest)
    {
        string? alternate = null, kind = null;
        bool more = false;
        foreach (string part in rest.Split(','))
        {
            string name = part.Trim().Trim('\'', '"').Trim();
            string? generic = name.ToLowerInvariant() switch
            {
                "serif" => "roman",
                "sans-serif" => "swiss",
                "monospace" => "modern",
                _ => null,
            };
            if (generic is not null)
            {
                kind ??= generic;
                continue;
            }

            if (name.Length == 0 || string.Equals(name = Generic(name), family, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (alternate is null)
            {
                alternate = name;
            }
            else if (!string.Equals(name, alternate, StringComparison.OrdinalIgnoreCase))
            {
                more = true;
            }
        }

        if (more)
        {
            Warn(ConversionWarningKind.FormattingDropped, "Font family lists past their second font and generic family");
        }

        if (alternate is not null || kind is not null)
        {
            document.FontHints.TryAdd(family, (alternate, kind));
        }
    }
}
