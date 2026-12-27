using System.Globalization;
using System.Net;
using System.Text;

using Egami.Pixels;

namespace Egap.Documents.Html;

/// <summary>
/// Writes the model as semantic HTML5 (Phase 6 Build Plan task 26, design Q16): headings, paragraphs, lists, tables, links
/// and pictures; one style sheet with a class per style the document uses and inline styles only for direct formatting;
/// pictures as data URLs or through the caller's callback; the page setup and simple headers and footers as @page rules.
/// </summary>
internal sealed partial class HtmlWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly Document document;
    private readonly HtmlSaveOptions options;
    private readonly WarningCollector warnings = new();
    private readonly StringBuilder body = new();

    // Inside a hyperlink's <a>: an anchor there would nest links, which HTML does not allow.
    private int linkDepth;
    private readonly List<Footnote> notes = [];
    private readonly HashSet<Style> used = [];
    private readonly Dictionary<Style, string> classNames = [];
    private readonly HashSet<string> classesTaken = new(StringComparer.Ordinal);

    // Inside a table that runs right to left, where what runs left to right says so; whether a row was marked as changed.
    private bool insideRightToLeft;
    private bool markedRows;

    // Markup view: each author's place in the palette, the authors whose colours the style sheet needs, and the change
    // whose ins or del element is open.
    private readonly bool markup;
    private readonly Dictionary<ParagraphStyle, ParagraphFormat> styleFormats = [];
    private bool? anyStyleRightToLeft;
    private Dictionary<string, int>? authors;
    private SortedSet<int>? authorsUsed;
    private Revision? openRevision;

    private HtmlWriter(Document document, HtmlSaveOptions options)
    {
        this.document = document;
        this.options = options;
        markup = options.RevisionView == RevisionView.Markup;
    }

    public static string Write(Document document, HtmlSaveOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Write(document, options, null, null, out warnings);
    }

    /// <summary>
    /// Writes a page of only <paramref name="blocks"/> when given (an EPUB chapter), with <paramref name="extraCss"/> (such as
    /// @font-face rules) at the top of its style sheet.
    /// </summary>
    internal static string Write(Document document, HtmlSaveOptions options, IReadOnlyList<Block>? blocks, string? extraCss, out IReadOnlyList<ConversionWarning> warnings)
    {
        if (options.RevisionView == RevisionView.Original && blocks is null && document.Revisions.Count > 0)
        {
            // The original is the document with every change rejected: a copy, so the caller's document keeps its changes.
            document = document.Clone();
            document.Revisions.RejectAll();
        }

        HtmlWriter writer = new(document, options);
        string html = writer.WriteDocument(blocks, extraCss);
        warnings = writer.warnings.ToList();
        return html;
    }

    private string WriteDocument(IReadOnlyList<Block>? blocks, string? extraCss)
    {
        if (blocks is not null)
        {
            WriteBlocks(blocks, 0);
        }
        else
        {
            foreach (Section section in document.Sections)
            {
                if (section != document.Sections[0])
                {
                    body.Append("<hr style=\"break-before: page; visibility: hidden; margin: 0\">\n");
                }

                WriteBlocks(section.Body.Blocks, 0);
            }
        }

        WriteNotes();
        StringBuilder html = new();
        string? language = document.Styles.DefaultRunFormat.Language;
        html.Append("<!DOCTYPE html>\n<html").Append(language is null ? "" : $" lang=\"{Attribute(language)}\"").Append(">\n<head>\n<meta charset=\"utf-8\">\n");
        if (document.Properties.Title is { Length: > 0 } title)
        {
            html.Append("<title>").Append(Text(title)).Append("</title>\n");
        }

        if (document.Properties.Author is { Length: > 0 } author)
        {
            html.Append("<meta name=\"author\" content=\"").Append(Attribute(author)).Append("\">\n");
        }

        html.Append("<style>\n").Append(extraCss).Append(StyleSheet()).Append("</style>\n</head>\n<body>\n").Append(body).Append("</body>\n</html>\n");
        return html.ToString();
    }

    // ---- Style sheet --------------------------------------------------------------------------------------------------

    private string StyleSheet()
    {
        StringBuilder css = new();
        if (options.WritePageSetup && document.Sections.Count > 0)
        {
            PageSetup setup = document.Sections[0].PageSetup;
            css.Append("@page {");
            if (setup.PageWidth is { } width && setup.PageHeight is { } height)
            {
                css.Append(Invariant, $" size: {Points(width)} {Points(height)};");
            }

            css.Append(Invariant, $" margin: {Points(setup.MarginTop ?? 72)} {Points(setup.MarginRight ?? 72)} {Points(setup.MarginBottom ?? 72)} {Points(setup.MarginLeft ?? 72)};");
            (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields = Fields();
            Section first = document.Sections[0];
            HeaderFooterBoxes(first, css, fields);
            css.Append(" }\n");
            FirstPageBoxes(first, css, fields);
            EvenPageBoxes(first, css, fields);
            if (document.Sections.Skip(1).Any(s => Differs(s, setup)))
            {
                warnings.Add(ConversionWarningKind.PageLayoutDropped, "the page setup, headers and footers of later sections");
            }
        }

        // The style classes carry everything; the browser's own heading and paragraph defaults are reset.
        css.Append("p, h1, h2, h3, h4, h5, h6, li, pre { margin: 0; }\nh1, h2, h3, h4, h5, h6 { font-size: inherit; font-weight: inherit; }\n");
        css.Append("ul, ol { margin: 0; }\ntable { border-collapse: collapse; }\ntd, th { vertical-align: top; text-align: inherit; font-weight: inherit; }\n");
        List<(string, string)> body = RunCss(document.Styles.DefaultRunFormat, null);
        if (document.Settings.AutoHyphenation)
        {
            body.Add(("hyphens", "auto"));
        }

        if (document.PageColor is { } pageColor && Color(pageColor) is { } background)
        {
            body.Add(("background-color", background));
        }

        css.Append("body {").Append(Declarations(body)).Append(" }\n");
        if (markedRows)
        {
            css.Append("tr.egap-row-deleted > * { text-decoration: line-through; }\ntr.egap-row-inserted > * { text-decoration: underline; }\n");
        }

        if (authorsUsed is not null)
        {
            css.Append(".egap-format-change { text-decoration: underline dotted; }\n");
            foreach (int author in authorsUsed)
            {
                Rgba8 color = Layout.ParagraphBridge.AuthorColors[author % Layout.ParagraphBridge.AuthorColors.Length];
                css.Append(Invariant, $".egap-author-{author + 1} {{ color: #{color.R:x2}{color.G:x2}{color.B:x2}; text-decoration-color: #{color.R:x2}{color.G:x2}{color.B:x2}; }}\n");
            }
        }

        foreach (Style style in used.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            List<(string, string)> declarations = style switch
            {
                ParagraphStyle p => [.. StyleParagraphCss(Merged(p, s => (s as ParagraphStyle)?.ParagraphFormat, document.Styles.DefaultParagraphFormat)), .. RunCss(Merged(p, s => (s as ParagraphStyle)?.RunFormat, null), null)],
                CharacterStyle c => RunCss(Merged(c, s => (s as CharacterStyle)?.RunFormat, null), null),
                _ => [],
            };
            css.Append('.').Append(ClassOf(style)).Append(" {").Append(Declarations(declarations)).Append(" }\n");
        }

        return css.ToString();
    }

    /// <summary>A style's format with what its BasedOn chain sets beneath it, the first set value winning.</summary>
    private static T Merged<T>(Style style, Func<Style, T?> formatOf, T? defaults)
        where T : FormatBase, new()
    {
        T merged = new();
        foreach (Style link in style.BasedOnChain().Reverse())
        {
            if (formatOf(link) is { } format)
            {
                merged.Apply(format);
            }
        }

        if (defaults is not null)
        {
            T withDefaults = new();
            withDefaults.Apply(defaults);
            withDefaults.Apply(merged);
            return withDefaults;
        }

        return merged;
    }

    private string ClassOf(Style style)
    {
        if (!classNames.TryGetValue(style, out string? name))
        {
            StringBuilder clean = new(style is ParagraphStyle ? "p-" : "c-");
            foreach (char c in style.Id)
            {
                clean.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
            }

            name = clean.ToString();
            for (int i = 2; !classesTaken.Add(name); i++)
            {
                name = clean.ToString() + "-" + i.ToString(Invariant);
            }

            classNames[style] = name;
        }

        return name;
    }

    /// <summary>The kinds of the document's fields and the nodes of its page number results, which counters stand for.</summary>
    private (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) Fields()
    {
        Dictionary<FieldStart, FieldKind> kinds = [];
        HashSet<Node> pageResults = [];
        foreach (Field field in document.GetFields())
        {
            kinds[field.Start] = field.Kind;
            if (field.Kind is FieldKind.Page or FieldKind.NumPages or FieldKind.SectionPages)
            {
                pageResults.UnionWith(field.ResultNodes);
            }
        }

        return (kinds, pageResults);
    }

    private static readonly (HeaderFooterKind Primary, HeaderFooterKind First, HeaderFooterKind Even, MarginBoxPosition Position)[] RunningStories =
    [
        (HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderFirst, HeaderFooterKind.HeaderEven, MarginBoxPosition.TopCenter),
        (HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterFirst, HeaderFooterKind.FooterEven, MarginBoxPosition.BottomCenter),
    ];

    private void HeaderFooterBoxes(Section section, StringBuilder css, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields)
    {
        foreach ((HeaderFooterKind kind, _, _, MarginBoxPosition position) in RunningStories)
        {
            if (section.HeadersFooters[kind] is not { } story || section.MarginBoxes[position] is not null)
            {
                continue;
            }

            // A header or footer of text and page numbers becomes a margin box; anything more is left out.
            string text = StoryContent(story, fields);
            if (text.Length > 0)
            {
                css.Append(' ').Append('@').Append(BoxName(position)).Append(" { content: ").Append(text).Append("; }");
            }
        }

        foreach (MarginBox box in section.MarginBoxes.Where(b => !b.FirstPage))
        {
            MarginBoxRule(box, fields, css);
        }
    }

    /// <summary>A header's or footer's text as a CSS content value, with a warning for what a margin box cannot hold.</summary>
    private string StoryContent(HeaderFooter story, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields)
    {
        if (story.Descendants<Picture>().Any() || story.Descendants<Table>().Any())
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped, "pictures and tables in headers and footers");
        }

        return ContentOf(story, fields);
    }

    /// <summary>The first page's own margin boxes, header and footer, as an @page :first rule.</summary>
    private void FirstPageBoxes(Section section, StringBuilder css, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields)
    {
        StringBuilder rules = new();
        foreach (MarginBox box in section.MarginBoxes.Where(b => b.FirstPage))
        {
            MarginBoxRule(box, fields, rules);
        }

        if (section.PageSetup.DifferentFirstPage == true)
        {
            OtherPageStories(section, rules, fields, first: true);
        }

        if (rules.Length > 0)
        {
            css.Append("@page :first {").Append(rules).Append(" }\n");
        }
    }

    /// <summary>The even pages' header and footer, as an @page :left rule.</summary>
    private void EvenPageBoxes(Section section, StringBuilder css, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields)
    {
        if (!document.Settings.EvenAndOddHeaders)
        {
            return;
        }

        StringBuilder rules = new();
        OtherPageStories(section, rules, fields, first: false);
        if (rules.Length > 0)
        {
            css.Append("@page :left {").Append(rules).Append(" }\n");
        }
    }

    private void OtherPageStories(Section section, StringBuilder rules, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields, bool first)
    {
        foreach ((HeaderFooterKind primary, HeaderFooterKind firstKind, HeaderFooterKind evenKind, MarginBoxPosition position) in RunningStories)
        {
            // A margin box of the style sheet's own stands where the header or footer would.
            if (section.MarginBoxes.Any(b => b.Position == position && (!b.FirstPage || first)))
            {
                continue;
            }

            string text = section.HeadersFooters[first ? firstKind : evenKind] is { } story ? StoryContent(story, fields) : "";
            if (text.Length > 0 || section.HeadersFooters[primary] is { } shown && ContentOf(shown, fields).Length > 0)
            {
                rules.Append(" @").Append(BoxName(position)).Append(" { content: ").Append(text.Length > 0 ? text : "none").Append("; }");
            }
        }
    }

    /// <summary>Whether a later section has pages unlike the first one's, which the one page rule does not say.</summary>
    private static bool Differs(Section section, PageSetup first)
    {
        PageSetup setup = section.PageSetup;
        return setup.PageWidth != first.PageWidth || setup.PageHeight != first.PageHeight
            || (setup.MarginTop ?? 72) != (first.MarginTop ?? 72) || (setup.MarginRight ?? 72) != (first.MarginRight ?? 72)
            || (setup.MarginBottom ?? 72) != (first.MarginBottom ?? 72) || (setup.MarginLeft ?? 72) != (first.MarginLeft ?? 72)
            || section.HeadersFooters.Any(h => h.Descendants<Run>().Any() || h.Descendants<Picture>().Any())
            || section.MarginBoxes.Any();
    }

    private void MarginBoxRule(MarginBox box, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields, StringBuilder css)
    {
        string text = ContentOf(box, fields);
        css.Append(" @").Append(BoxName(box.Position)).Append(" { content: ").Append(text.Length > 0 ? text : box.Blocks.Count > 0 ? "\"\"" : "none").Append(';');
        if (box.Paragraphs.FirstOrDefault() is { } paragraph && paragraph.Format.Alignment is { } alignment && alignment != MarginBox.DefaultAlignment(box.Position))
        {
            css.Append(" text-align: ").Append(alignment switch
            {
                ParagraphAlignment.Center => "center",
                ParagraphAlignment.Right => "right",
                ParagraphAlignment.Justify => "justify",
                _ => "left",
            }).Append(';');
        }

        if (RunningParagraphs(box).Skip(1).Any() || text.Contains("\\A", StringComparison.Ordinal))
        {
            // The paragraphs are joined by line feeds, which break lines only where white space is kept.
            css.Append(" white-space: pre;");
        }

        if (box.Paragraphs.SelectMany(p => p.Inlines).OfType<Run>().FirstOrDefault() is { } run)
        {
            css.Append(Declarations(RunCss(run.Format, null)));
        }

        css.Append(" }");
        if (box.Descendants<Picture>().Any() || box.Descendants<Table>().Any())
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped, "pictures and tables in margin boxes");
        }
    }

    /// <summary>A story's text and page numbers as a CSS content value, paragraphs joined by line breaks.</summary>
    private string ContentOf(Story story, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields)
    {
        StringBuilder content = new();
        bool firstParagraph = true;
        foreach (Paragraph paragraph in RunningParagraphs(story))
        {
            int before = content.Length;
            if (!firstParagraph)
            {
                content.Append(" \"\\A\"");
            }

            int joined = content.Length;
            Stack<bool> open = new();
            int code = 0;
            FieldWalk(paragraph.Inlines, content, fields, open, ref code);

            // A deleted paragraph with nothing left to show does not leave its line.
            if (!markup && paragraph.MarkRevision is { Removes: true } && content.Length == joined)
            {
                content.Length = before;
                continue;
            }

            firstParagraph = false;
        }

        return content.ToString().Trim();
    }

    /// <summary>A story's paragraphs, those of its content controls included; its tables are not ones a page rule holds.</summary>
    private static IEnumerable<Paragraph> RunningParagraphs(Story story)
    {
        Stack<Block> blocks = new(story.Blocks.Reverse());
        while (blocks.TryPop(out Block? block))
        {
            if (block is Paragraph paragraph)
            {
                yield return paragraph;
            }
            else if (block is ContentControl control)
            {
                foreach (Block inner in control.Blocks.Reverse())
                {
                    blocks.Push(inner);
                }
            }
        }
    }

    private static string BoxName(MarginBoxPosition position) => position switch
    {
        MarginBoxPosition.TopLeftCorner => "top-left-corner",
        MarginBoxPosition.TopLeft => "top-left",
        MarginBoxPosition.TopCenter => "top-center",
        MarginBoxPosition.TopRight => "top-right",
        MarginBoxPosition.TopRightCorner => "top-right-corner",
        MarginBoxPosition.RightTop => "right-top",
        MarginBoxPosition.RightMiddle => "right-middle",
        MarginBoxPosition.RightBottom => "right-bottom",
        MarginBoxPosition.BottomRightCorner => "bottom-right-corner",
        MarginBoxPosition.BottomRight => "bottom-right",
        MarginBoxPosition.BottomCenter => "bottom-center",
        MarginBoxPosition.BottomLeft => "bottom-left",
        MarginBoxPosition.BottomLeftCorner => "bottom-left-corner",
        MarginBoxPosition.LeftBottom => "left-bottom",
        MarginBoxPosition.LeftMiddle => "left-middle",
        _ => "left-top",
    };

    /// <summary>
    /// A header's inlines as a CSS content value: strings, with PAGE and NUMPAGES fields as counters. <paramref name="open"/>
    /// holds the open fields, true while in one's code: a field without a separator is all code, and ends at its end mark.
    /// </summary>
    private void FieldWalk(NodeCollection<Inline> inlines, StringBuilder content, (Dictionary<FieldStart, FieldKind> Kinds, HashSet<Node> PageResults) fields,
        Stack<bool> open, ref int code)
    {
        foreach (Inline inline in inlines)
        {
            // Outside the marked view, what a tracked change removes is not there, as in the body.
            if (!markup && inline.Revision is { } revision)
            {
                warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
                if (revision.Removes)
                {
                    continue;
                }
            }

            switch (inline)
            {
                case FieldStart start:
                    open.Push(true);
                    code++;
                    FieldKind kind = fields.Kinds.GetValueOrDefault(start);
                    if (kind == FieldKind.Page)
                    {
                        content.Append(" counter(page)");
                    }
                    else if (kind is FieldKind.NumPages or FieldKind.SectionPages)
                    {
                        content.Append(" counter(pages)");
                    }

                    break;
                case FieldSeparator when open.Count > 0 && open.Peek():
                    open.Pop();
                    open.Push(false);
                    code--;
                    break;
                case FieldEnd when open.Count > 0:
                    if (open.Pop())
                    {
                        code--;
                    }

                    break;
                case Ruby or Footnote or Island when code == 0:
                    warnings.Add(ConversionWarningKind.PageLayoutDropped, "notes, ruby annotations and equations in headers and footers");
                    if (inline is Ruby ruby)
                    {
                        FieldWalk(ruby.Inlines, content, fields, open, ref code);
                    }

                    break;
                case CompositeInline composite:
                    FieldWalk(composite.Inlines, content, fields, open, ref code);
                    break;
                case Run run when code == 0 && !fields.PageResults.Contains(run) && !run.GetEffectiveFormat().Hidden:
                    content.Append(' ').Append(CssQuote(Printable(run.Text)));
                    break;
                case Break { Kind: BreakKind.Line } when code == 0:
                    content.Append(" \"\\A\"");
                    break;
                case Tab when code == 0:
                    content.Append(" \"  \"");
                    break;
            }
        }
    }

    // ---- Blocks -------------------------------------------------------------------------------------------------------

    private void WriteBlocks(IEnumerable<Block> blocks, int depth)
    {
        List<Paragraph> list = [];
        foreach (Block block in blocks)
        {
            if (block is Paragraph { ListLabel: not null } item)
            {
                list.Add(item);
                continue;
            }

            FlushList(list, depth);
            switch (block)
            {
                case Paragraph paragraph:
                    WriteParagraph(paragraph);
                    WritePositioned(depth);
                    break;
                case Table table:
                    WriteTable(table, depth);
                    break;
                case ContentControl { Box: { } box } group:
                    WriteBoxed(group, box, depth);
                    break;
                case ContentControl control:
                    warnings.Add(ConversionWarningKind.ContentControlsDropped, "content controls, written as their content");
                    WriteBlocks(control.Blocks, depth);
                    break;
                case FlexContainer flex:
                    WriteFlex(flex, depth);
                    break;
                case GridContainer grid:
                    WriteGrid(grid, depth);
                    break;
                case BlockIsland island when island.Format == "html":
                    body.Append(RawMarkup(island.Markup)).Append('\n');
                    break;
                case BlockIsland island:
                    warnings.Add(ConversionWarningKind.DrawingDropped, "equations, charts and other kept objects");
                    if (island.GetText() is { Length: > 0 } islandText)
                    {
                        body.Append("<p>").Append(Text(islandText)).Append("</p>\n");
                    }

                    break;
            }
        }

        FlushList(list, depth);
    }

    private void WriteParagraph(Paragraph paragraph)
    {
        ResolvedParagraphFormat effective = paragraph.GetEffectiveFormat();
        string tag = effective.OutlineLevel is >= 0 and < 6 ? "h" + (effective.OutlineLevel + 1).ToString(Invariant) : "p";
        if (paragraph.Extensions.Get<HtmlExtension>(HtmlExtension.Format) is { Tag: "pre" or "blockquote" or "address" or "figcaption" } extension && tag == "p")
        {
            tag = extension.Tag == "pre" ? "p" : extension.Tag;
        }

        body.Append('<').Append(tag);
        List<(string, string)> direct = DirectCss(paragraph, effective.Bidi);
        KeepSpaces(paragraph, direct);
        Attributes(paragraph, direct, paragraph.Style ?? document.Styles.GetDefault(StyleType.Paragraph), effective.Bidi);
        body.Append('>');
        int before = body.Length;
        WriteInlines(paragraph.Inlines);
        if (body.Length == before)
        {
            // An empty paragraph keeps its line, as it does in Word.
            body.Append("<br>");
        }

        body.Append("</").Append(tag).Append(">\n");
    }

    /// <summary>
    /// Keeps white space as it is where a browser would collapse it away: spaces at a line's start and spaces side by side.
    /// </summary>
    private static void KeepSpaces(Paragraph paragraph, List<(string, string)> css)
    {
        bool lineStart = true, space = false;
        Stack<bool> fields = new();
        int fieldCode = 0;
        if (Collapses(paragraph.Inlines, ref lineStart, ref space, ref fieldCode))
        {
            css.Add(("white-space", "pre-wrap"));
        }

        bool Collapses(NodeCollection<Inline> inlines, ref bool lineStart, ref bool space, ref int fieldCode)
        {
            for (int i = 0; i < inlines.Count; i++)
            {
                switch (inlines[i])
                {
                    case FieldStart:
                        fields.Push(true);
                        fieldCode++;
                        break;
                    case FieldSeparator when fields.Count > 0 && fields.Peek():
                        fields.Pop();
                        fields.Push(false);
                        fieldCode--;
                        break;
                    case FieldEnd when fields.Count > 0:
                        if (fields.Pop())
                        {
                            fieldCode--;
                        }

                        break;
                    case Run run when fieldCode == 0:
                        foreach (char c in run.Text)
                        {
                            if (c == ' ' && (lineStart || space))
                            {
                                return true;
                            }

                            space = c == ' ';
                            lineStart = c == '\n';
                        }

                        break;
                    case Break:
                        (lineStart, space) = (true, false);
                        break;
                    case Hyperlink link:
                        if (Collapses(link.Inlines, ref lineStart, ref space, ref fieldCode))
                        {
                            return true;
                        }

                        break;
                    case InlineContentControl control:
                        if (Collapses(control.Inlines, ref lineStart, ref space, ref fieldCode))
                        {
                            return true;
                        }

                        break;
                    case Picture or Tab or Footnote or Ruby:
                        (lineStart, space) = (false, false);
                        break;
                }
            }

            return false;
        }
    }

    /// <summary>The class, the id of a bookmark starting the paragraph, and the direct formatting as a style attribute.</summary>
    private void Attributes(Paragraph? paragraph, List<(string, string)> direct, Style? style, bool rightToLeft)
    {
        if (style is not null)
        {
            used.Add(style);
            body.Append(" class=\"").Append(ClassOf(style)).Append('"');
        }

        if (rightToLeft)
        {
            body.Append(" dir=\"rtl\"");
        }
        else if (insideRightToLeft)
        {
            body.Append(" dir=\"ltr\"");
        }

        // Only a bookmark at the paragraph's start is its id; one further in is written in place, as an anchor.
        if (paragraph is { Inlines: [BookmarkStart bookmark, ..] })
        {
            body.Append(" id=\"").Append(Attribute(bookmark.Name)).Append('"');
        }

        if (direct.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(direct).Trim())).Append('"');
        }
    }

    private void FlushList(List<Paragraph> items, int depth)
    {
        if (items.Count == 0)
        {
            return;
        }

        // Each open list: the number HTML would give its next item, which a label that differs says outright.
        Stack<(int Level, string Tag, List List, int Next)> open = new();
        foreach (Paragraph item in items)
        {
            ResolvedParagraphFormat format = item.GetEffectiveFormat();
            int level = format.ListLevel;
            ListLevel definition = format.List!.Definition.Levels[Math.Clamp(level, 0, 8)];
            string tag = definition.NumberStyle == NumberStyle.Bullet ? "ul" : "ol";
            int number = item.ListLabel!.Value;
            while (open.Count > 0 && (open.Peek().Level > level || (open.Peek().Level == level && (open.Peek().Tag != tag || open.Peek().List != format.List))))
            {
                body.Append("</li></").Append(open.Pop().Tag).Append(">\n");
            }

            if (open.Count == 0 || open.Peek().Level < level)
            {
                body.Append('<').Append(tag);
                List<(string, string)> listCss = [("list-style-type", ListStyle(definition.NumberStyle, definition.LevelText))];
                if (tag == "ol" && number != 1)
                {
                    body.Append(Invariant, $" start=\"{number}\"");
                }

                if (format.Bidi || insideRightToLeft)
                {
                    body.Append(format.Bidi ? " dir=\"rtl\"" : " dir=\"ltr\"");
                }

                body.Append(" style=\"").Append(Attribute(Declarations(listCss).Trim())).Append("\">\n");
                open.Push((level, tag, format.List, number));
            }
            else
            {
                body.Append("</li>\n");
            }

            body.Append("<li");
            (int Level, string Tag, List List, int Next) current = open.Pop();
            if (tag == "ol" && number != current.Next)
            {
                body.Append(Invariant, $" value=\"{number}\"");
            }

            open.Push(current with { Next = number + 1 });
            List<(string, string)> direct = DirectCss(item, format.Bidi);
            // The list indents its items itself, from the side they start on.
            direct.RemoveAll(format.Bidi ? d => d.Item1 is "margin-right" or "text-indent" : d => d.Item1 is "margin-left" or "text-indent");
            // White space is kept around the item's own text only: on the item it would reach the lists nested in it, and
            // make lines of the line feeds between their tags.
            int own = direct.Count;
            KeepSpaces(item, direct);
            string? spaces = null;
            if (direct.Count > own)
            {
                spaces = Declarations(direct[own..]).Trim();
                direct.RemoveRange(own, direct.Count - own);
            }

            Attributes(item, direct, item.Style ?? document.Styles.GetDefault(StyleType.Paragraph), format.Bidi);
            body.Append('>');
            if (spaces is not null)
            {
                body.Append("<span style=\"").Append(spaces).Append("\">");
            }

            WriteInlines(item.Inlines);
            if (spaces is not null)
            {
                body.Append("</span>");
            }

            // A text box anchored in the item goes inside it, as it goes after a plain paragraph.
            WritePositioned(depth + 1);
        }

        while (open.Count > 0)
        {
            body.Append("</li></").Append(open.Pop().Tag).Append(">\n");
        }

        items.Clear();
    }

    private static string ListStyle(NumberStyle style, string text)
    {
        return style switch
        {
            NumberStyle.Bullet => text switch
            {
                "o" => "circle",
                "▪" or "■" or "" => "square",
                _ => "disc",
            },
            NumberStyle.LowerLetter => "lower-alpha",
            NumberStyle.UpperLetter => "upper-alpha",
            NumberStyle.LowerRoman => "lower-roman",
            NumberStyle.UpperRoman => "upper-roman",
            NumberStyle.DecimalZero => "decimal-leading-zero",
            NumberStyle.None => "none",
            _ => "decimal",
        };
    }

    private void WriteTable(Table table, int depth)
    {
        TableFormat format = table.GetEffectiveFormat();
        // The final view shows the changes accepted: a deleted row is no longer there.
        List<Row> shown = new(table.Rows.Count);
        foreach (Row row in table.Rows)
        {
            if (!markup && row.Revision is { } revision)
            {
                warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
                if (revision.Removes)
                {
                    continue;
                }
            }

            shown.Add(row);
        }

        if (shown.Count == 0 && table.Rows.Count > 0)
        {
            return;
        }

        // A right-to-left table has its columns from the right, and the model's left and right are its start and end.
        bool rightToLeft = format.Bidi == true;
        string start = rightToLeft ? "right" : "left";
        List<(string, string)> css = [];
        if (format.Width is { Unit: WidthUnit.Percent } percent)
        {
            css.Add(("width", percent.Value.ToString("0.##", Invariant) + "%"));
        }
        else if (format.Width is { Unit: WidthUnit.Points } points && points.Value > 0)
        {
            css.Add(("width", Points(points.Value)));
        }

        if (format.Position is { } position)
        {
            // A floating table floats to the side it sits on, keeping its distance from the text as a margin.
            bool right = position.HorizontalAlignment is FloatingAlignment.End or FloatingAlignment.Outside;
            css.Add(("float", right ? "right" : "left"));
            double gap = right ? position.DistanceLeft : position.DistanceRight;
            if (gap > 0)
            {
                css.Add((right ? "margin-left" : "margin-right", Points(gap)));
            }

            if (position.DistanceBottom > 0)
            {
                css.Add(("margin-bottom", Points(position.DistanceBottom)));
            }
        }
        else if (format.Alignment == TableAlignment.Center)
        {
            css.Add(("margin-left", "auto"));
            css.Add(("margin-right", "auto"));
        }
        else if (format.Indent is { } indent && indent != 0)
        {
            css.Add(("margin-" + start, Points(indent)));
        }

        AddBorders(css, format.BorderTop, rightToLeft ? format.BorderLeft : format.BorderRight, format.BorderBottom, rightToLeft ? format.BorderRight : format.BorderLeft);
        body.Append("<table");
        if (rightToLeft || insideRightToLeft)
        {
            body.Append(rightToLeft ? " dir=\"rtl\"" : " dir=\"ltr\"");
        }

        if (css.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(css).Trim())).Append('"');
        }

        body.Append(">\n");
        bool outer = insideRightToLeft;
        insideRightToLeft = rightToLeft;
        int headerRows = shown.TakeWhile(r => r.Format.IsHeader == true).Count();
        // By grid column, the last row a cell written above reaches.
        Dictionary<int, int> covered = [];
        for (int r = 0; r < shown.Count; r++)
        {
            if (r == 0 && headerRows > 0)
            {
                body.Append("<thead>\n");
            }

            if (r == headerRows && headerRows > 0)
            {
                body.Append("</thead>\n<tbody>\n");
            }

            Row row = shown[r];
            WriteRowStart(row);
            int column = Math.Max(0, row.Format.GridBefore ?? 0);
            if (column > 0)
            {
                // The row starts further in, after columns no cell of it is in.
                body.Append("<td");
                if (column > 1)
                {
                    body.Append(Invariant, $" colspan=\"{column}\"");
                }

                body.Append(" style=\"border: none; padding: 0\"></td>");
            }

            for (int c = 0; c < row.Cells.Count; c++)
            {
                Cell cell = row.Cells[c];
                int span = cell.Format.GridSpan ?? 1;
                // A cell that continued a merge from a row left out stands for itself.
                if (cell.Format.VerticalMerge == VerticalMerge.Continue
                    && (shown.Count == table.Rows.Count || covered.GetValueOrDefault(column, -1) >= r))
                {
                    column += span;
                    continue;
                }

                string tag = r < headerRows ? "th" : "td";
                body.Append('<').Append(tag);
                if (span > 1)
                {
                    body.Append(Invariant, $" colspan=\"{span}\"");
                }

                int rows = cell.Format.VerticalMerge is VerticalMerge.Restart or VerticalMerge.Continue ? RowSpan(shown, r, column) : 1;
                if (rows > 1)
                {
                    body.Append(Invariant, $" rowspan=\"{rows}\"");
                    covered[column] = r + rows - 1;
                }

                // Which of its sides are at the table's edge, as the layout picks its borders.
                List<(string, string)> cellCss = CellCss(cell, format, (r == 0, c == row.Cells.Count - 1, r + rows >= shown.Count, c == 0));
                if (cellCss.Count > 0)
                {
                    body.Append(" style=\"").Append(Attribute(Declarations(cellCss).Trim())).Append('"');
                }

                body.Append('>');
                WriteBlocks(cell.Blocks, depth + 1);
                body.Append("</").Append(tag).Append('>');
                column += span;
            }

            body.Append("</tr>\n");
        }

        if (headerRows > 0)
        {
            body.Append(headerRows == shown.Count ? "</thead>\n" : "</tbody>\n");
        }

        body.Append("</table>\n");
        insideRightToLeft = outer;
    }

    /// <summary>The row's start tag; in the markup view, a changed row says so.</summary>
    private void WriteRowStart(Row row)
    {
        if (!markup || row.Revision is not { } revision)
        {
            body.Append("<tr>");
            return;
        }

        markedRows = true;
        body.Append("<tr class=\"").Append(revision.Removes ? "egap-row-deleted " : "egap-row-inserted ").Append(AuthorClass(revision.Author))
            .Append("\" data-author=\"").Append(Attribute(revision.Author)).Append("\">");
    }

    private static int RowSpan(List<Row> shown, int row, int column)
    {
        int rows = 1;
        for (int r = row + 1; r < shown.Count; r++)
        {
            int at = Math.Max(0, shown[r].Format.GridBefore ?? 0);
            Cell? below = null;
            foreach (Cell cell in shown[r].Cells)
            {
                if (at == column)
                {
                    below = cell;
                    break;
                }

                at += cell.Format.GridSpan ?? 1;
            }

            if (below?.Format.VerticalMerge != VerticalMerge.Continue)
            {
                break;
            }

            rows++;
        }

        return rows;
    }

    private List<(string, string)> CellCss(Cell cell, TableFormat table, (bool Top, bool Right, bool Bottom, bool Left) edge)
    {
        CellFormat format = cell.GetEffectiveFormat();
        List<(string, string)> css = [];
        Border? borderTop = format.BorderTop ?? (edge.Top ? table.BorderTop : table.BorderInsideHorizontal);
        Border? borderRight = format.BorderRight ?? (edge.Right ? table.BorderRight : table.BorderInsideVertical);
        Border? borderBottom = format.BorderBottom ?? (edge.Bottom ? table.BorderBottom : table.BorderInsideHorizontal);
        Border? borderLeft = format.BorderLeft ?? (edge.Left ? table.BorderLeft : table.BorderInsideVertical);
        bool rightToLeft = table.Bidi == true;
        AddBorders(css, borderTop, rightToLeft ? borderLeft : borderRight, borderBottom, rightToLeft ? borderRight : borderLeft);
        double top = format.MarginTop ?? table.CellMarginTop ?? 0;
        double right = format.MarginRight ?? table.CellMarginRight ?? document.Settings.WordCompatibility.DefaultCellMargin;
        double bottom = format.MarginBottom ?? table.CellMarginBottom ?? 0;
        double left = format.MarginLeft ?? table.CellMarginLeft ?? document.Settings.WordCompatibility.DefaultCellMargin;
        css.Add(("padding", $"{Points(top)} {Points(rightToLeft ? left : right)} {Points(bottom)} {Points(rightToLeft ? right : left)}"));
        if ((format.Shading ?? table.Shading) is { } shading && Color(shading.Fill) is { } fill)
        {
            css.Add(("background-color", fill));
        }

        if (format.VerticalAlignment is VerticalAlignment.Center or VerticalAlignment.Bottom)
        {
            css.Add(("vertical-align", format.VerticalAlignment == VerticalAlignment.Center ? "middle" : "bottom"));
        }

        if (format.Width is { Unit: WidthUnit.Points } width && width.Value > 0)
        {
            css.Add(("width", Points(width.Value)));
        }
        else if (format.Width is { Unit: WidthUnit.Percent } percent)
        {
            css.Add(("width", percent.Value.ToString("0.##", Invariant) + "%"));
        }

        return css;
    }

    // ---- Inlines ------------------------------------------------------------------------------------------------------

    private void WriteInlines(NodeCollection<Inline> inlines)
    {
        int fieldCode = 0;
        Stack<bool> fields = new();
        // Inside a hyperlink or control the marks start afresh, so elements nest; its own change is marked around it.
        Revision? outer = openRevision;
        openRevision = null;
        foreach (Inline inline in inlines)
        {
            if (markup)
            {
                Revision? wanted = inline.Revision == outer ? null : inline.Revision;
                if (wanted != openRevision)
                {
                    MarkRevision(wanted);
                }
            }
            else if (inline.Revision is { } revision)
            {
                warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
                if (revision.Removes)
                {
                    continue;
                }
            }

            if (fieldCode > 0 && inline is not (FieldStart or FieldSeparator or FieldEnd))
            {
                continue;
            }

            switch (inline)
            {
                case Run { FormatRevision: { } change } run when markup && run.Text.Length > 0:
                    body.Append("<span class=\"egap-format-change ").Append(AuthorClass(change.Author)).Append("\" data-author=\"").Append(Attribute(change.Author))
                        .Append("\" title=\"").Append(Attribute(OldFormatting(change))).Append("\">");
                    WriteRun(run);
                    body.Append("</span>");
                    break;
                case Run run:
                    WriteRun(run);
                    break;
                case Tab:
                    body.Append("<span style=\"white-space: pre\">\t</span>");
                    break;
                case Break b:
                    if (b.Kind == BreakKind.Line)
                    {
                        body.Append("<br>");
                    }
                    else
                    {
                        body.Append("<br style=\"break-after: ").Append(b.Kind == BreakKind.Column ? "column" : "page").Append("\">");
                    }

                    break;
                case Hyperlink link:
                    string href = link.Address is { } address ? address + (link.Anchor is { } a ? "#" + a : "") : "#" + link.Anchor;
                    body.Append("<a");
                    if (ScriptLinks.IsScript(href))
                    {
                        warnings.Add(ConversionWarningKind.FormattingDropped, ScriptAddresses);
                    }
                    else
                    {
                        body.Append(" href=\"").Append(Attribute(href)).Append('"');
                    }

                    if (link.Tooltip is { } tooltip)
                    {
                        body.Append(" title=\"").Append(Attribute(tooltip)).Append('"');
                    }

                    body.Append('>');
                    linkDepth++;
                    WriteInlines(link.Inlines);
                    linkDepth--;
                    body.Append("</a>");
                    break;
                case Ruby ruby:
                    WriteRuby(ruby);
                    break;
                case InlineContentControl control:
                    warnings.Add(ConversionWarningKind.ContentControlsDropped, "content controls, written as their content");
                    WriteInlines(control.Inlines);
                    break;
                case Picture picture:
                    WritePicture(picture);
                    break;
                case BookmarkStart bookmark when inlines.IndexOf(bookmark) > 0 || bookmark.Parent is not Paragraph:
                    body.Append(linkDepth > 0 ? "<span id=\"" : "<a id=\"").Append(Attribute(bookmark.Name)).Append(linkDepth > 0 ? "\"></span>" : "\"></a>");
                    break;
                case Footnote note:
                    notes.Add(note);
                    string number = notes.Count.ToString(Invariant);
                    if (linkDepth > 0)
                    {
                        // The mark stays inside the hyperlink; the note's back link still finds it by id.
                        body.Append("<sup id=\"fnref").Append(number).Append("\">").Append(Text(note.Mark)).Append("</sup>");
                    }
                    else
                    {
                        body.Append("<sup><a href=\"#fn").Append(number).Append("\" id=\"fnref").Append(number).Append("\">").Append(Text(note.Mark)).Append("</a></sup>");
                    }

                    break;
                case Comment:
                    warnings.Add(ConversionWarningKind.CommentsDropped, "comments");
                    break;
                case Island island when island.Format == "html":
                    body.Append(RawMarkup(island.Markup));
                    break;
                case Island { Kind: IslandKind.Math } island when Documents.OfficeMath.MathIslands.Tree(island) is { } equation:
                    // MathML Core, which browsers draw; the namespace declaration is allowed on math in HTML.
                    body.Append(Documents.OfficeMath.MathMLWriter.ToText(equation));
                    break;
                case Island island:
                    warnings.Add(ConversionWarningKind.DrawingDropped, "equations, charts and other kept objects" + (island.Text.Length > 0 ? ", written as their text" : ""));
                    body.Append(Text(island.Text));
                    break;
                case Shape shape when IsPositioned(shape):
                    positioned.Add(shape);
                    break;
                case Shape shape:
                    if (shape.TextBox is { } story)
                    {
                        warnings.Add(ConversionWarningKind.DrawingDropped, "shapes, with text boxes written as their text");
                        foreach (Paragraph paragraph in story.Paragraphs)
                        {
                            body.Append("<span>");
                            WriteInlines(paragraph.Inlines);
                            body.Append("</span> ");
                        }
                    }
                    else
                    {
                        warnings.Add(ConversionWarningKind.DrawingDropped, "shapes");
                    }

                    break;
                case FieldStart:
                    fieldCode++;
                    fields.Push(true);
                    warnings.Add(ConversionWarningKind.FieldsFlattened, "fields, written as their results");
                    break;
                case FieldSeparator when fields.Count > 0:
                    fields.Pop();
                    fields.Push(false);
                    fieldCode--;
                    break;
                case FieldEnd when fields.Count > 0:
                    if (fields.Pop())
                    {
                        fieldCode--;
                    }

                    break;
            }
        }

        if (openRevision is not null)
        {
            MarkRevision(null);
        }

        openRevision = outer;
    }

    /// <summary>Closes the open ins or del element, if any, and opens one for <paramref name="revision"/>, if any.</summary>
    private void MarkRevision(Revision? revision)
    {
        if (openRevision is { } open)
        {
            body.Append(open.Removes ? "</del>" : "</ins>");
        }

        openRevision = revision;
        if (revision is null)
        {
            return;
        }

        body.Append(revision.Removes ? "<del" : "<ins").Append(" class=\"").Append(AuthorClass(revision.Author)).Append("\" data-author=\"").Append(Attribute(revision.Author)).Append('"');
        if (revision.Date is { } date)
        {
            body.Append(" datetime=\"").Append(date.ToString("yyyy-MM-dd'T'HH:mm:sszzz", Invariant)).Append('"');
        }

        body.Append('>');
    }

    /// <summary>The class that colours an author's changes, egap-author-1 for the first author of the document's changes.</summary>
    private string AuthorClass(string author)
    {
        authors ??= Layout.ParagraphBridge.AuthorOrder(document);
        if (!authors.TryGetValue(author, out int index))
        {
            index = authors.Count;
            authors[author] = index;
        }

        index %= Layout.ParagraphBridge.AuthorColors.Length;
        (authorsUsed ??= []).Add(index);
        return "egap-author-" + (index + 1).ToString(Invariant);
    }

    /// <summary>The formatting before a format change, in words: "Formatted. Was: bold, 12 pt, Arial".</summary>
    private static string OldFormatting(FormatRevision change)
    {
        List<string> parts = [];
        if (change.OldFormat is RunFormat old)
        {
            Add(old.Bold, "bold");
            Add(old.Italic, "italic");
            Add(old.Strikethrough, "strikethrough");
            if (old.Underline is { } underline)
            {
                parts.Add(underline == UnderlineStyle.None ? "not underlined" : "underlined");
            }

            if (old.Size is { } size)
            {
                parts.Add(size.ToString("0.#", Invariant) + " pt");
            }

            if (old.FontAscii is { } font)
            {
                parts.Add(font);
            }

            if (old.Color is { } color && color.Rgb is { } rgb)
            {
                parts.Add($"colour #{rgb.R:x2}{rgb.G:x2}{rgb.B:x2}");
            }
        }

        return "Formatted. Was: " + (parts.Count == 0 ? "no direct formatting" : string.Join(", ", parts));

        void Add(bool? value, string name)
        {
            if (value is { } set)
            {
                parts.Add(set ? name : "not " + name);
            }
        }
    }

    private void WriteRun(Run run)
    {
        if (run.Text.Length == 0)
        {
            return;
        }

        List<(string, string)> css = RunCss(run.Format, run.Style);
        if (run.Style is { } style)
        {
            used.Add(style);
        }

        bool bold = run.Format.Bold == true && !css.Exists(c => c.Item1 == "font-weight" && c.Item2 != "bold");
        bool italic = run.Format.Italic == true;
        css.RemoveAll(c => (bold && c == ("font-weight", "bold")) || (italic && c == ("font-style", "italic")));
        string? tag = run.Format.VerticalPosition switch
        {
            VerticalTextPosition.Superscript => "sup",
            VerticalTextPosition.Subscript => "sub",
            _ => null,
        };
        css.RemoveAll(c => tag is not null && c.Item1 == "vertical-align");
        string text = Text(run.Text);
        if (bold)
        {
            text = "<strong>" + text + "</strong>";
        }

        if (italic)
        {
            text = "<em>" + text + "</em>";
        }

        if (tag is not null)
        {
            text = $"<{tag}>{text}</{tag}>";
        }

        if (css.Count == 0 && run.Style is null)
        {
            body.Append(text);
            return;
        }

        body.Append("<span");
        if (run.Style is { } characterStyle)
        {
            body.Append(" class=\"").Append(ClassOf(characterStyle)).Append('"');
        }

        if (css.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(css).Trim())).Append('"');
        }

        body.Append('>').Append(text).Append("</span>");
    }

    private void WritePicture(Picture picture)
    {
        (double cropLeft, double cropTop, double cropRight, double cropBottom) = picture.Crop;
        bool cut = PictureCrop.Cuts(picture);
        if (cut && PictureCrop.LeavesNothing(picture))
        {
            warnings.Add(ConversionWarningKind.PictureDropped, "pictures cropped away whole");
            return;
        }

        string? url = options.ImageWriter?.Invoke(picture);
        // A writer of this library's own cuts the pictures it stores.
        bool whole = cut && url is not null && !options.CutsPictures;
        if (url is null && options.EmbedImages && picture.Image.Bytes.Length > 0)
        {
            ImageData image = Layout.PictureDrawers.Viewable(picture.Image, picture.Document);
            if (cut)
            {
                ImageData? shown = PictureCrop.Cut(image, picture);
                whole = shown is null;
                image = shown ?? image;
            }

            url = $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Bytes.Span)}";
        }

        if (url is null)
        {
            url = picture.SourceUrl;
            whole = cut;
        }

        if (url is null)
        {
            warnings.Add(ConversionWarningKind.PictureDropped, "pictures without an address (give HtmlSaveOptions.ImageWriter or EmbedImages)");
            return;
        }

        body.Append("<img src=\"").Append(Attribute(url)).Append("\" alt=\"").Append(Attribute(picture.Description ?? "")).Append('"');
        if (whole)
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "cropping of pictures that could not be cut, written whole");
        }

        if (picture.Title is { } title)
        {
            body.Append(" title=\"").Append(Attribute(title)).Append('"');
        }

        // A size of 0 is the picture's own (one not loaded), which CSS says by saying nothing.
        List<(string, string)> css = [];
        double width = picture.Width, height = picture.Height;
        if (cropLeft < 0 || cropTop < 0 || cropRight < 0 || cropBottom < 0)
        {
            // A negative crop leaves part of the picture's box empty, which margins do.
            double spanX = 1 - cropLeft - cropRight, spanY = 1 - cropTop - cropBottom;
            foreach ((string side, double part, double size) in ((string, double, double)[])
                [("left", -cropLeft / spanX, width), ("top", -cropTop / spanY, height), ("right", -cropRight / spanX, width), ("bottom", -cropBottom / spanY, height)])
            {
                if (part > 0 && size > 0)
                {
                    css.Add(("margin-" + side, Points(part * size)));
                }
            }

            width *= (1 - Math.Max(0, cropLeft) - Math.Max(0, cropRight)) / spanX;
            height *= (1 - Math.Max(0, cropTop) - Math.Max(0, cropBottom)) / spanY;
        }

        if (width > 0)
        {
            css.Add(("width", Points(width)));
        }

        if (height > 0)
        {
            css.Add(("height", Points(height)));
        }

        if (picture.Floating is { } floating)
        {
            css.Add(("float", floating.HorizontalAlignment == FloatingAlignment.End ? "right" : "left"));
        }

        if (css.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(css).Trim())).Append('"');
        }

        body.Append('>');
    }

    private void WriteNotes()
    {
        if (notes.Count == 0)
        {
            return;
        }

        body.Append("<section class=\"footnotes\">\n<hr>\n<ol>\n");
        for (int i = 0; i < notes.Count; i++)
        {
            string number = (i + 1).ToString(Invariant);
            body.Append("<li id=\"fn").Append(number).Append("\">");
            foreach (Block block in notes[i].Story.Blocks)
            {
                if (block is Paragraph paragraph)
                {
                    WriteInlines(paragraph.Inlines);
                    body.Append(' ');
                    WritePositioned(1);
                }
                else
                {
                    WriteBlocks([block], 1);
                }
            }

            body.Append("<a href=\"#fnref").Append(number).Append("\">↩</a></li>\n");
        }

        body.Append("</ol>\n</section>\n");
    }

    // ---- CSS ----------------------------------------------------------------------------------------------------------

    /// <summary>Text from the document as a CSS string in double quotes.</summary>
    internal static string CssQuote(string text) => "\"" + CssEscape(text) + "\"";

    /// <summary>
    /// The inside of a CSS string: quotes, backslashes, control characters and the characters that mean something in HTML
    /// or XML around the style sheet written as CSS escapes, which read back as the same text.
    /// </summary>
    private static string CssEscape(string text)
    {
        int first = 0;
        while (first < text.Length && !MustEscape(text[first]))
        {
            first++;
        }

        // Most text needs none, and stays the string it is.
        if (first == text.Length)
        {
            return text;
        }

        StringBuilder escaped = new StringBuilder(text.Length).Append(text, 0, first);
        foreach (char c in text.AsSpan(first))
        {
            if (MustEscape(c))
            {
                AppendCssEscape(escaped, c);
            }
            else
            {
                escaped.Append(c);
            }
        }

        return escaped.ToString();

        static bool MustEscape(char c) => c is '"' or '\'' or '\\' or '<' or '>' or '&' || char.IsControl(c);
    }

    /// <summary>A name from the document as a CSS identifier; a plain name is written as it is.</summary>
    private static string CssIdentifier(string name)
    {
        StringBuilder identifier = new(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool digitFirst = char.IsAsciiDigit(c) && (i == 0 || (i == 1 && name[0] == '-'));
            if (!digitFirst && (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > '\u009f'))
            {
                identifier.Append(c);
            }
            else
            {
                AppendCssEscape(identifier, c);
            }
        }

        return identifier.ToString();
    }

    private static void AppendCssEscape(StringBuilder css, char c) => css.Append('\\').Append(((int)c).ToString("x", Invariant)).Append(' ');

    /// <summary>
    /// A ruby as <c>&lt;ruby&gt;</c>: its base, then its text in <c>&lt;rt&gt;</c> with its format and size, between
    /// <c>&lt;rp&gt;</c> parentheses for readers without ruby; its position and alignment as <c>ruby-position</c> and
    /// <c>ruby-align</c>.
    /// </summary>
    private void WriteRuby(Ruby ruby)
    {
        List<(string, string)> css = [];
        if (ruby.Position == RubyPosition.Under)
        {
            css.Add(("ruby-position", "under"));
        }

        if (ruby.Alignment != RubyAlignment.Center)
        {
            css.Add(("ruby-align", ruby.Alignment switch
            {
                RubyAlignment.Left => "start",
                RubyAlignment.DistributeLetter => "space-between",
                RubyAlignment.DistributeSpace => "space-around",
                _ => "end",
            }));
        }

        body.Append("<ruby");
        if (css.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(css).Trim())).Append('"');
        }

        body.Append('>');
        WriteInlines(ruby.Inlines);
        body.Append("<rp>(</rp><rt");
        List<(string, string)> text = RunCss(ruby.TextFormat, null);
        if (ruby.FontSize is { } size)
        {
            text.Add(("font-size", Points(size)));
        }

        if (text.Count > 0)
        {
            body.Append(" style=\"").Append(Attribute(Declarations(text).Trim())).Append('"');
        }

        body.Append('>').Append(Text(ruby.Text)).Append("</rt><rp>)</rp></ruby>");
    }

    private List<(string, string)> RunCss(RunFormat format, CharacterStyle? style)
    {
        _ = style;
        List<(string, string)> css = [];
        string? family = format.FontAscii ?? (format.ThemeFontAscii is { } theme ? document.Theme.GetFont(theme) : null);
        if (family is not null)
        {
            css.Add(("font-family", FontFamily(family)));
        }

        if (format.Size is { } size)
        {
            css.Add(("font-size", Points(size)));
        }

        if (format.Bold is { } bold)
        {
            css.Add(("font-weight", bold ? "bold" : "normal"));
        }

        if (format.Italic is { } italic)
        {
            css.Add(("font-style", italic ? "italic" : "normal"));
        }

        List<string> lines = [];
        if (format.Underline is { } underline)
        {
            lines.Add(underline == UnderlineStyle.None ? "" : "underline");
        }

        if (format.Strikethrough == true || format.DoubleStrikethrough == true)
        {
            lines.Add("line-through");
        }

        if (format.Overline == true)
        {
            lines.Add("overline");
        }

        if (lines.Count > 0)
        {
            string value = string.Join(' ', lines.Where(l => l.Length > 0));
            css.Add(("text-decoration", value.Length == 0 ? "none" : value));
        }

        if (format.Color is { } color && Color(color) is { } text)
        {
            css.Add(("color", text));
        }

        if (format.Shading is { } shading && Color(shading.Fill) is { } fill)
        {
            css.Add(("background-color", fill));
        }
        else if (format.Highlight is { } highlight && highlight != HighlightColor.None)
        {
            css.Add(("background-color", highlight.ToString().ToLowerInvariant() switch
            {
                "darkblue" => "darkblue",
                "darkcyan" => "darkcyan",
                "darkgreen" => "darkgreen",
                "darkmagenta" => "darkmagenta",
                "darkred" => "darkred",
                "darkyellow" => "olive",
                "darkgray" => "gray",
                "lightgray" => "lightgray",
                var named => named,
            }));
        }

        switch (format.VerticalPosition)
        {
            case VerticalTextPosition.Superscript:
                css.Add(("vertical-align", "super"));
                break;
            case VerticalTextPosition.Subscript:
                css.Add(("vertical-align", "sub"));
                break;
        }

        if (format.AllCaps == true)
        {
            css.Add(("text-transform", "uppercase"));
        }

        if (format.SmallCaps == true)
        {
            css.Add(("font-variant", "small-caps"));
        }

        if (format.Spacing is { } spacing && spacing != 0)
        {
            css.Add(("letter-spacing", Points(spacing)));
        }

        if (format.WordSpacing is { } wordSpacing && wordSpacing != 0)
        {
            css.Add(("word-spacing", Points(wordSpacing)));
        }

        if (format.Emphasis is { } emphasis)
        {
            css.Add(("text-emphasis", emphasis switch
            {
                EmphasisMark.Dot or EmphasisMark.UnderDot => "filled dot",
                EmphasisMark.Comma => "filled sesame",
                EmphasisMark.Circle => "open circle",
                _ => "none",
            }));
            if (emphasis == EmphasisMark.UnderDot)
            {
                css.Add(("text-emphasis-position", "under right"));
            }
        }

        if (format.CombineUpright is { } combine)
        {
            css.Add(("text-combine-upright", combine ? "all" : "none"));
        }

        if (format.Features is { Count: > 0 } features)
        {
            css.Add(("font-feature-settings", string.Join(", ", features.Select(f => $"'{CssEscape(f.Tag.TrimEnd())}' {f.Value.ToString(Invariant)}"))));
        }

        if (format.Hidden == true)
        {
            css.Add(("display", "none"));
        }

        return css;
    }

    private List<(string, string)> StyleParagraphCss(ParagraphFormat format) => ParagraphCss(format, format.Bidi == true);

    /// <summary>
    /// A paragraph's own formatting as CSS. Its style's class puts start and end on the sides the style's direction gives;
    /// where the paragraph runs the other way, the style's alignment and indents are said again on the paragraph's sides.
    /// </summary>
    private List<(string, string)> DirectCss(Paragraph paragraph, bool rightToLeft)
    {
        List<(string, string)> css = ParagraphCss(paragraph.Format, rightToLeft);
        // Where no style runs right to left, a left-to-right paragraph runs as its style does.
        if ((!rightToLeft && !(anyStyleRightToLeft ??= document.Styles.DefaultParagraphFormat.Bidi == true
                || document.Styles.Any(s => (s as ParagraphStyle)?.ParagraphFormat.Bidi == true)))
            || (paragraph.Style ?? document.Styles.GetDefault(StyleType.Paragraph)) is not ParagraphStyle style)
        {
            return css;
        }

        if (!styleFormats.TryGetValue(style, out ParagraphFormat? styled))
        {
            styleFormats[style] = styled = Merged(style, s => (s as ParagraphStyle)?.ParagraphFormat, document.Styles.DefaultParagraphFormat);
        }

        if ((styled.Bidi == true) == rightToLeft)
        {
            return css;
        }

        ParagraphFormat direct = paragraph.Format, moved = new();
        if (direct.Alignment is null)
        {
            moved.Alignment = styled.Alignment;
        }

        // Both sides are said, as the class's margin on the side that is now the other one must give way.
        if (styled.LeftIndent is not null || styled.RightIndent is not null)
        {
            if (direct.LeftIndent is null)
            {
                moved.LeftIndent = styled.LeftIndent ?? 0;
            }

            if (direct.RightIndent is null)
            {
                moved.RightIndent = styled.RightIndent ?? 0;
            }
        }

        css.AddRange(ParagraphCss(moved, rightToLeft));
        return css;
    }

    /// <summary>
    /// A paragraph format as CSS. The model's left and right are the paragraph's start and end: right to left, CSS's right
    /// and left.
    /// </summary>
    private List<(string, string)> ParagraphCss(ParagraphFormat format, bool rightToLeft)
    {
        (string start, string end, string startMargin, string endMargin) = rightToLeft
            ? ("right", "left", "margin-right", "margin-left")
            : ("left", "right", "margin-left", "margin-right");
        List<(string, string)> css = [];
        if (format.Bidi is { } bidi)
        {
            css.Add(("direction", bidi ? "rtl" : "ltr"));
        }

        if (format.Alignment is { } alignment)
        {
            css.Add(("text-align", alignment switch
            {
                ParagraphAlignment.Center => "center",
                ParagraphAlignment.Right => end,
                ParagraphAlignment.Justify or ParagraphAlignment.Distribute => "justify",
                _ => start,
            }));
        }

        if (format.LeftIndent is { } left)
        {
            css.Add((startMargin, Points(left)));
        }

        if (format.RightIndent is { } right)
        {
            css.Add((endMargin, Points(right)));
        }

        if (format.FirstLineIndent is { } first)
        {
            css.Add(("text-indent", Points(first)));
        }

        if (format.SpaceBefore is { } before)
        {
            css.Add(("margin-top", Points(before)));
        }

        if (format.SpaceAfter is { } after)
        {
            css.Add(("margin-bottom", Points(after)));
        }

        if (format.LineSpacing is { } spacing && format.LineSpacingRule is { } rule)
        {
            css.Add(("line-height", rule == LineSpacingRule.Multiple ? (spacing * 1.15).ToString("0.###", Invariant) : Points(spacing)));
        }

        if (format.MaxLines is int maxLines and > 0)
        {
            css.Add(("display", "-webkit-box"));
            css.Add(("-webkit-box-orient", "vertical"));
            css.Add(("-webkit-line-clamp", maxLines.ToString(Invariant)));
            css.Add(("overflow", "hidden"));
        }

        // Hyphenation: on for the document (on the body) unless the paragraph suppresses it.
        if (document.Settings.AutoHyphenation && format.SuppressAutoHyphens is bool suppress)
        {
            css.Add(("hyphens", suppress ? "manual" : "auto"));
        }

        if (format.HyphenCharacter is { } hyphen)
        {
            css.Add(("hyphenate-character", CssQuote(hyphen)));
        }

        if (format.HyphenationMinWordLength is not null || format.HyphenationMinBefore is not null || format.HyphenationMinAfter is not null)
        {
            static string Limit(int? value) => value?.ToString(Invariant) ?? "auto";
            css.Add(("hyphenate-limit-chars", $"{Limit(format.HyphenationMinWordLength)} {Limit(format.HyphenationMinBefore)} {Limit(format.HyphenationMinAfter)}"));
        }

        switch (format.LineFill)
        {
            case Egami.Fonts.Layout.LineFill.Optimal:
                css.Add(("text-wrap", "pretty"));
                break;
            case Egami.Fonts.Layout.LineFill.Balanced:
                css.Add(("text-wrap", "balance"));
                break;
        }

        switch (format.WordBreak)
        {
            case WordBreak.BreakAll:
                css.Add(("word-break", "break-all"));
                break;
            case WordBreak.KeepAll:
                css.Add(("word-break", "keep-all"));
                break;
            case WordBreak.Anywhere:
                css.Add(("overflow-wrap", "anywhere"));
                break;
        }

        AddBorders(css, format.BorderTop, format.BorderRight, format.BorderBottom, format.BorderLeft);
        foreach ((Border? border, string side) in (ReadOnlySpan<(Border?, string)>)[(format.BorderTop, "top"), (format.BorderBottom, "bottom"), (format.BorderLeft, "left"), (format.BorderRight, "right")])
        {
            if (border is { IsVisible: true, Space: > 0 })
            {
                css.Add(("padding-" + side, Points(border.Space)));
            }
        }

        if (format.Shading is { } shading && Color(shading.Fill) is { } fill)
        {
            css.Add(("background-color", fill));
        }

        if (format.PageBreakBefore == true)
        {
            css.Add(("break-before", "page"));
        }

        if (format.KeepWithNext == true)
        {
            css.Add(("break-after", "avoid"));
        }

        if (format.KeepTogether == true)
        {
            css.Add(("break-inside", "avoid"));
        }

        return css;
    }

    private void AddBorders(List<(string, string)> css, Border? top, Border? right, Border? bottom, Border? left)
    {
        foreach ((Border? border, string side) in (ReadOnlySpan<(Border?, string)>)[(top, "top"), (right, "right"), (bottom, "bottom"), (left, "left")])
        {
            if (border is not { IsVisible: true })
            {
                continue;
            }

            string style = border.Style switch
            {
                BorderStyle.Dotted => "dotted",
                BorderStyle.Dashed or BorderStyle.DashSmallGap or BorderStyle.DotDash or BorderStyle.DotDotDash => "dashed",
                BorderStyle.Double => "double",
                _ => "solid",
            };
            css.Add(("border-" + side, $"{Points(Math.Max(border.Width, style == "double" ? 2.25 : 0.25))} {style} {Color(border.Color) ?? "black"}"));
        }
    }

    private string? Color(DocumentColor color)
    {
        if (color.Kind == DocumentColorKind.Auto)
        {
            return null;
        }

        Rgba8 rgb = color.Resolve(document.Theme, new Rgba8(0, 0, 0, 255));
        return $"#{rgb.R:x2}{rgb.G:x2}{rgb.B:x2}";
    }

    private static string FontFamily(string family)
    {
        string quoted = family.Contains(' ', StringComparison.Ordinal) || family.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ? CssQuote(family.Replace("\"", "", StringComparison.Ordinal)) : family;
        string generic = family switch
        {
            "Courier New" or "Consolas" or "Lucida Console" or "Courier" => "monospace",
            "Times New Roman" or "Georgia" or "Cambria" or "Garamond" or "Book Antiqua" or "Palatino Linotype" => "serif",
            _ => "sans-serif",
        };
        return quoted + ", " + generic;
    }

    private static string Points(double points)
    {
        return Math.Round(points, 2).ToString("0.##", Invariant) + "pt";
    }

    private static string Declarations(List<(string Name, string Value)> declarations)
    {
        StringBuilder css = new();
        foreach ((string name, string value) in declarations)
        {
            css.Append(' ').Append(name).Append(": ").Append(value).Append(';');
        }

        return css.ToString();
    }

    private const string ScriptAddresses = "link addresses that run script";

    private string RawMarkup(string markup)
    {
        string kept = ScriptLinks.Remove(markup, out bool removed);
        if (removed)
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, ScriptAddresses);
        }

        return kept;
    }

    private static string Text(string text)
    {
        return WebUtility.HtmlEncode(Printable(text)).Replace("&#39;", "'", StringComparison.Ordinal);
    }

    /// <summary>Word's hyphen controls as Unicode's (U+001E non-breaking, U+001F optional); other control characters dropped.</summary>
    private static string Printable(string text)
    {
        if (!text.Any(c => char.IsControl(c) && c is not ('\t' or '\n')))
        {
            return text;
        }

        StringBuilder printable = new(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\u001E':
                    printable.Append('\u2011');
                    break;
                case '\u001F':
                    printable.Append('\u00AD');
                    break;
                case '\t' or '\n':
                    printable.Append(c);
                    break;
                default:
                    if (!char.IsControl(c))
                    {
                        printable.Append(c);
                    }

                    break;
            }
        }

        return printable.ToString();
    }

    private static string Attribute(string text)
    {
        return Printable(text).Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);
    }
}
