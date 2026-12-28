using System.Globalization;
using System.Text;

namespace Egap.Documents.Markdown;

/// <summary>
/// Writes the model as GitHub Flavored Markdown (Phase 6 design Q17) and says in warnings what Markdown cannot hold: colours,
/// fonts and sizes, merged cells, page layout, comments, drawings. Headings come from outline levels 1 to 6, code from the
/// HTML Preformatted and HTML Code styles or monospaced fonts, lists from their labels and levels.
/// </summary>
internal sealed class MarkdownWriter
{
    private static readonly HashSet<string> MonospaceFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Consolas", "Courier New", "Courier", "Cascadia Code", "Cascadia Mono", "Lucida Console", "Menlo", "Monaco", "Liberation Mono", "DejaVu Sans Mono",
    };

    /// <summary>The most block quotes inside each other that a paragraph's indent is written as.</summary>
    private const int MaxQuoteDepth = 32;

    /// <summary>The most columns a table's merged cells are written out to.</summary>
    private const int MaxSpannedColumns = 256;

    private readonly Document document;
    private readonly MarkdownSaveOptions options;
    private readonly WarningCollector warnings = new();
    private readonly List<Footnote> notes = [];
    private readonly StringBuilder output = new();

    // Text boxes met in the paragraph being written, written after it.
    private readonly List<TextBoxStory> textBoxes = [];

    // Markup view: the change whose mark is open, and the change marked around the inlines being written (a hyperlink's
    // text inside its mark), which they need not mark again.
    private Revision? openRevision;
    private Revision? outerRevision;

    private MarkdownWriter(Document document, MarkdownSaveOptions options)
    {
        this.document = document;
        this.options = options;
        images = new MarkdownImages(options, null, null);
    }

    /// <summary>Where pictures without an address go; replaced by one with a folder when writing to a file.</summary>
    private MarkdownImages images;

    /// <summary>The address for a picture: its own, the caller's image writer's, else as the image options say; null when left out.</summary>
    private string? PictureUrl(Picture picture)
    {
        return picture.SourceUrl ?? options.ImageWriter?.Invoke(picture) ?? images.UrlFor(picture, warnings.Add);
    }

    /// <summary>The document as Markdown; with <paramref name="path"/>, images go to a folder beside that file.</summary>
    public static string Write(Document document, MarkdownSaveOptions options, string? path, out IReadOnlyList<ConversionWarning> warnings)
    {
        if (options.RevisionView == RevisionView.Original && document.Revisions.Count > 0)
        {
            // The original is the document with every change rejected: a copy, so the caller's document keeps its changes.
            document = document.Clone();
            document.Revisions.RejectAll();
        }

        MarkdownWriter writer = new(document, options);
        if (path is not null)
        {
            string folderName = options.ImagesFolder ?? Path.GetFileNameWithoutExtension(path) + ".images";
            writer.images = new MarkdownImages(options, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, folderName), folderName.Replace('\\', '/'));
        }

        writer.WriteDocument();
        warnings = writer.warnings.ToList();
        return writer.output.ToString();
    }

    private void WriteDocument()
    {
        if (document.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format) is { Kind: "front-matter", Info: { } front })
        {
            output.Append("---\n").Append(front.TrimEnd('\n')).Append("\n---\n\n");
        }
        else if (options.WriteFrontMatter && (document.Properties.Title ?? document.Properties.Author) is not null)
        {
            output.Append("---\n");
            if (document.Properties.Title is { } title)
            {
                output.Append("title: ").Append(Yaml(title)).Append('\n');
            }

            if (document.Properties.Author is { } author)
            {
                output.Append("author: ").Append(Yaml(author)).Append('\n');
            }

            output.Append("---\n\n");
        }

        foreach (Section section in document.Sections)
        {
            if (section.HeadersFooters.Any(h => h.GetText().Trim('\r', ' ').Length > 0) || !section.PageSetup.IsEmpty || section.IndexInParent > 0)
            {
                warnings.Add(ConversionWarningKind.PageLayoutDropped, "headers, footers, sections and page setup");
            }

            List<string> lines = [];
            WriteBlocks(section.Body.Blocks, lines);
            AppendChunk(lines);
        }

        // Notes that hold notes are written as their numbers, so this loop ends.
        for (int i = 0; i < notes.Count; i++)
        {
            List<string> lines = [];
            WriteBlocks(notes[i].Story.Blocks, lines);
            List<string> note = [];
            for (int j = 0; j < lines.Count; j++)
            {
                note.Add(j == 0 ? $"[^{i + 1}]: {lines[j]}" : lines[j].Length == 0 ? "" : "    " + lines[j]);
            }

            AppendChunk(note.Count == 0 ? [$"[^{i + 1}]:"] : note);
        }

        while (output.Length > 1 && output[^1] == '\n' && output[^2] == '\n')
        {
            output.Length--;
        }
    }

    private void AppendChunk(List<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        // A "---" on the file's first line would open YAML front matter.
        if (output.Length == 0 && lines[0] == "---")
        {
            lines[0] = "***";
        }

        if (output.Length > 0 && !(output.Length >= 2 && output[^1] == '\n' && output[^2] == '\n'))
        {
            output.Append('\n');
        }

        foreach (string line in lines)
        {
            output.Append(line).Append('\n');
        }

        output.Append('\n');
    }

    /// <summary>One block ready to write: its containers (quotes and list items), its kind and its lines without prefixes.</summary>
    private sealed record OutBlock(IReadOnlyList<MarkdownFrame> Frames, string Kind, List<string> Lines);

    /// <summary>The blocks of one container as Markdown lines: each block is prefixed by its quotes and list items.</summary>
    private void WriteBlocks(IEnumerable<Block> blocks, List<string> lines)
    {
        List<OutBlock> collected = [];
        Collect([.. blocks], collected, new FrameState());
        Emit(collected, lines);
    }

    /// <summary>Works out containers for blocks that did not come from Markdown (a DOCX, say): lists from labels, quotes from styles.</summary>
    private sealed class FrameState
    {
        public MarkdownFrame?[] Items { get; } = new MarkdownFrame?[9];

        public List<MarkdownFrame> Quotes { get; } = [];

        public int NextId { get; set; } = 1_000_000;
    }

    private void Collect(List<Block> list, List<OutBlock> collected, FrameState state)
    {
        for (int i = 0; i < list.Count; i++)
        {
            Block block = list[i];
            if (block is Paragraph gone && IsGone(gone))
            {
                continue;
            }

            switch (block)
            {
                case Paragraph paragraph when IsCode(paragraph):
                    {
                        List<Paragraph> run = [paragraph];
                        while (i + 1 < list.Count && list[i + 1] is Paragraph next && IsCode(next) && next.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format) is null)
                        {
                            if (!IsGone(next))
                            {
                                run.Add(next);
                            }

                            i++;
                        }

                        List<string> code = [];
                        WriteCode(run, code, 0);
                        collected.Add(new OutBlock(FramesOf(paragraph, state), "code", code));
                        break;
                    }

                case Paragraph paragraph when paragraph.ListLabel is { } label:
                    // A numbered heading stays a heading, its number written as the start of its text.
                    collected.Add(paragraph.GetEffectiveFormat().OutlineLevel <= 5
                        ? new OutBlock(FramesOf(paragraph, state, heading: true), "h", NumberedHeading(paragraph, label))
                        : new OutBlock(FramesOf(paragraph, state), "item", InlineLines(paragraph, task: true)));
                    break;
                case Paragraph paragraph when options.CaptionsAsFigures && Figure(list, i) is { } figure:
                    collected.Add(new OutBlock(FramesOf(paragraph, state), "html", figure.Lines));
                    i = figure.Last;
                    break;
                case Paragraph paragraph when IsCaption(paragraph):
                    {
                        // A caption is an italic paragraph, above or below its picture as it sits in the document.
                        List<string> text = ParagraphLines(paragraph);
                        if (text.Count > 0 && text[0].Length > 0 && text[^1].Length > 0 && !char.IsWhiteSpace(text[0][0]) && !char.IsWhiteSpace(text[^1][^1]))
                        {
                            text[0] = "_" + text[0];
                            text[^1] += "_";
                        }

                        collected.Add(new OutBlock(FramesOf(paragraph, state), "p", text));
                        break;
                    }

                case Paragraph paragraph:
                    {
                        List<string> text = ParagraphLines(paragraph);
                        string kind = text is ["---"] ? "hr" : text is [{ } first] && first.StartsWith('#') && paragraph.GetEffectiveFormat().OutlineLevel <= 5 ? "h" : "p";
                        collected.Add(new OutBlock(FramesOf(paragraph, state), kind, text));
                        break;
                    }

                case Table table:
                    {
                        List<string> rows = [];
                        WriteTable(table, rows);
                        if (rows.Count > 0)
                        {
                            collected.Add(new OutBlock(FramesOf(table, state), "table", rows));
                        }
                        break;
                    }

                case BlockIsland island:
                    if (island.Format == "html")
                    {
                        collected.Add(new OutBlock(FramesOf(island, state), "html", [.. island.Markup.Split('\n')]));
                    }
                    else
                    {
                        warnings.Add(ConversionWarningKind.DrawingDropped, "kept blocks of other formats");
                    }

                    break;
                case ContentControl control:
                    warnings.Add(ConversionWarningKind.ContentControlsDropped, "content controls, written as their content");
                    Collect([.. control.Blocks], collected, state);
                    break;
                case FlexContainer flex:
                    // Markdown has no layout: the items' blocks one after another, in the order they are laid out.
                    warnings.Add(ConversionWarningKind.LayoutApproximated, "flex and grid containers, written as their items' content in order");
                    Collect([.. flex.Items.OrderBy(i => i.Order).SelectMany(i => i.Blocks)], collected, state);
                    break;
                case GridContainer grid:
                    warnings.Add(ConversionWarningKind.LayoutApproximated, "flex and grid containers, written as their items' content in order");
                    Collect([.. grid.Items.SelectMany(i => i.Blocks)], collected, state);
                    break;
            }

            if (textBoxes.Count > 0)
            {
                CollectTextBoxes(collected, state);
            }
        }
    }

    /// <summary>
    /// Whether a paragraph is not in the text written: deleted as a tracked change with all it holds, in the final view, or
    /// hidden with all it holds.
    /// </summary>
    private bool IsGone(Paragraph paragraph)
    {
        bool deleted = AcceptsChanges && paragraph.MarkRevision is { Removes: true };
        bool hidden = paragraph.MarkFormat.Hidden == true;
        if ((!deleted && !hidden) || !HoldsNothingShown(paragraph.Inlines))
        {
            return false;
        }

        if (deleted)
        {
            warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
        }
        else
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "hidden text, left out");
        }

        return true;
    }

    private bool HoldsNothingShown(NodeCollection<Inline> inlines)
    {
        foreach (Inline inline in inlines)
        {
            bool nothing = (AcceptsChanges && inline.Revision is { Removes: true }) || inline switch
            {
                Run run => run.Text.Length == 0 || IsHidden(run),
                Hyperlink link => HoldsNothingShown(link.Inlines),
                BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd => true,
                _ => false,
            };
            if (!nothing)
            {
                return false;
            }
        }

        return true;
    }

    // Every view but the markup one writes the document as accepted; the original one is turned back before writing.
    private bool AcceptsChanges => options.RevisionView != RevisionView.Markup;

    /// <summary>
    /// Whether a run is hidden text, as formatting resolves it. The formatting is resolved only when a style or the defaults
    /// say anything of hiding, as in most documents none does.
    /// </summary>
    private bool IsHidden(Run run) => run.Format.Hidden ?? (StylesHide() && run.GetEffectiveFormat().Hidden);

    private bool? stylesHide;

    private bool StylesHide() => stylesHide ??= document.Styles.DefaultRunFormat.Hidden is not null || document.Styles.Any(style => style switch
    {
        ParagraphStyle paragraph => paragraph.RunFormat.Hidden is not null,
        CharacterStyle character => character.RunFormat.Hidden is not null,
        TableStyle table => table.RunFormat.Hidden is not null || Enum.GetValues<TableStyleRegion>().Any(r => table[r].RunFormat.Hidden is not null),
        _ => false,
    });

    /// <summary>
    /// The text boxes of the paragraph just collected, as blocks after it: each as plain blocks, or as a block quote when the
    /// options say so. A text box inside one is written after its own paragraph, the same way.
    /// </summary>
    private void CollectTextBoxes(List<OutBlock> collected, FrameState state)
    {
        TextBoxStory[] boxes = [.. textBoxes];
        textBoxes.Clear();
        foreach (TextBoxStory box in boxes)
        {
            if (options.TextBoxes != MarkdownTextBoxes.Quote)
            {
                Collect([.. box.Blocks], collected, state);
                continue;
            }

            List<OutBlock> inner = [];
            Collect([.. box.Blocks], inner, state);
            MarkdownFrame quote = new('Q', state.NextId++);
            collected.AddRange(inner.Select(b => b with { Frames = [quote, .. b.Frames] }));
        }
    }

    /// <summary>Whether the paragraph is a caption: Word's Caption style, which layout analysis gives captions too.</summary>
    private static bool IsCaption(Paragraph paragraph)
    {
        return paragraph.Style is { } style && (style.Id == "Caption" || string.Equals(style.Name, "caption", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The picture a paragraph holds alone, or null.</summary>
    private static Picture? SolePicture(Paragraph paragraph)
    {
        Picture? picture = null;
        foreach (Inline inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case Picture p when picture is null:
                    picture = p;
                    break;
                case Run { Text.Length: 0 } or BookmarkStart or BookmarkEnd:
                    break;
                default:
                    return null;
            }
        }

        return picture;
    }

    /// <summary>
    /// A picture and the caption just above or below it as an HTML figure, with the index of the last block it takes; null
    /// when the paragraph at <paramref name="i"/> starts no such pair or the picture is left out.
    /// </summary>
    private (List<string> Lines, int Last)? Figure(List<Block> list, int i)
    {
        if (list[i] is not Paragraph first || i + 1 >= list.Count || list[i + 1] is not Paragraph second)
        {
            return null;
        }

        (Picture? picture, Paragraph? caption) = IsCaption(first) ? (SolePicture(second), first) : IsCaption(second) ? (SolePicture(first), second) : (null, null);
        if (picture is null || caption is null || IsGone(first) || IsGone(second) || (AcceptsChanges && picture.Revision is { Removes: true })
            || HoldsNothingShown(caption.Inlines) || (picture.SourceUrl is null && images.Skips(picture)) || PictureUrl(picture) is not { } url)
        {
            return null;
        }

        // A line break as a character reference: a blank line would end the HTML block, and Markdown would show the rest.
        static string Encode(string text) => System.Net.WebUtility.HtmlEncode(text).ReplaceLineEndings("&#10;");
        string img = $"<img src=\"{Encode(url)}\" alt=\"{Encode(picture.Description ?? "")}\">";
        string figcaption = $"<figcaption>{Encode(ShownText(caption).Trim())}</figcaption>";
        List<string> lines = ["<figure>", .. caption == first ? (string[])[figcaption, img] : [img, figcaption], "</figure>"];
        return (lines, i + 1);
    }

    /// <summary>A paragraph's text as written where no inline formatting goes: without field codes, deleted and hidden text.</summary>
    private string ShownText(Paragraph paragraph)
    {
        StringBuilder text = new();
        Stack<bool> fields = new();
        int codes = 0;
        Add(paragraph.Inlines);
        return text.ToString();

        void Add(NodeCollection<Inline> inlines)
        {
            foreach (Inline inline in inlines)
            {
                if (AcceptsChanges && inline.Revision is { Removes: true })
                {
                    continue;
                }

                switch (inline)
                {
                    case FieldStart:
                        fields.Push(true);
                        codes++;
                        break;
                    case FieldSeparator when fields.Count > 0:
                        codes -= fields.Pop() ? 1 : 0;
                        fields.Push(false);
                        break;
                    case FieldEnd when fields.Count > 0:
                        codes -= fields.Pop() ? 1 : 0;
                        break;
                    case CompositeInline composite:
                        Add(composite.Inlines);
                        break;
                    case Run run when codes == 0 && !IsHidden(run):
                        text.Append(run.Text);
                        break;
                    case Run:
                    case Picture or Shape:
                        break;
                    case Comment:
                        warnings.Add(ConversionWarningKind.CommentsDropped, "comments");
                        break;
                    case Footnote note:
                        if (codes == 0)
                        {
                            text.Append(note.Mark);
                        }

                        break;
                    default:
                        if (codes == 0)
                        {
                            text.Append(inline.GetText());
                        }

                        break;
                }
            }
        }
    }

    private IReadOnlyList<MarkdownFrame> FramesOf(Block block, FrameState state, bool heading = false)
    {
        if (block.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format) is { } extension)
        {
            return extension.Frames;
        }

        Paragraph? paragraph = block as Paragraph;
        int depth = paragraph is null ? 0 : QuoteDepth(paragraph);
        while (state.Quotes.Count > depth)
        {
            state.Quotes.RemoveAt(state.Quotes.Count - 1);
        }

        while (state.Quotes.Count < depth)
        {
            state.Quotes.Add(new MarkdownFrame('Q', state.NextId++));
        }

        List<MarkdownFrame> frames = [.. state.Quotes];
        if (heading)
        {
            // A heading ends the lists before it, numbered or not.
            Array.Clear(state.Items);
            return frames;
        }

        if (paragraph?.ListLabel is { } label)
        {
            int level = label.Level;
            for (int i = 0; i < level; i++)
            {
                state.Items[i] ??= new MarkdownFrame('I', state.NextId++, "-", true, -1);
                frames.Add(state.Items[i]!);
            }

            // Lists from other formats are written tight: one paragraph per item is what they almost always hold.
            MarkdownFrame item = new('I', state.NextId++, Marker(paragraph, label), true, label.List.Id * 16 + level);
            state.Items[level] = item;
            Array.Clear(state.Items, level + 1, state.Items.Length - level - 1);
            frames.Add(item);
            return frames;
        }

        // A paragraph indented to a list level continues the item open at that level.
        if (paragraph?.Format.LeftIndent is double indent && indent > 0)
        {
            int level = Math.Clamp((int)Math.Round(indent / 36) - 1, 0, 8);
            if (state.Items[level] is not null)
            {
                for (int i = 0; i <= level; i++)
                {
                    frames.Add(state.Items[i] ?? new MarkdownFrame('I', state.NextId++, "-", true, -1));
                }

                return frames;
            }
        }

        Array.Clear(state.Items);
        return frames;
    }

    private static void Emit(List<OutBlock> blocks, List<string> lines)
    {
        IReadOnlyList<MarkdownFrame> open = [];
        OutBlock? previous = null;
        Dictionary<int, string> markers = [];
        Dictionary<int, (int List, char Char)> lastAtDepth = [];

        // An item opened by an empty paragraph waits for its marker line: the item's next block goes on it, as "1. ```".
        // A marker alone on its line with the block under it is valid CommonMark too, but parsers differ on it.
        int pendingMarker = -1;
        foreach (OutBlock block in blocks)
        {
            IReadOnlyList<MarkdownFrame> frames = block.Frames;
            int common = 0;
            while (common < open.Count && common < frames.Count && open[common].Id == frames[common].Id)
            {
                common++;
            }

            bool joins = pendingMarker >= 0 && common == frames.Count && open.Count == frames.Count && block.Lines.Count > 0;
            if (pendingMarker >= 0 && !joins)
            {
                lines.Add(Prefix(open, pendingMarker, isFirstLine: true, markers).TrimEnd());
            }

            if (previous is not null)
            {
                bool blank = true;
                int k = -1;
                for (int i = frames.Count - 1; i >= 0; i--)
                {
                    if (frames[i].Kind == 'I')
                    {
                        k = i;
                        break;
                    }
                }

                if (previous.Lines.Count == 0 && common == frames.Count && open.Count == frames.Count)
                {
                    // An item opened by an empty paragraph: its first block goes right under the marker.
                    blank = false;
                }
                else if (k >= 0)
                {
                    // The item both blocks are in, if any, is the innermost item frame they share.
                    int shared = -1;
                    for (int i = Math.Min(common, frames.Count) - 1; i >= 0; i--)
                    {
                        if (frames[i].Kind == 'I')
                        {
                            shared = i;
                            break;
                        }
                    }

                    if (k >= common)
                    {
                        bool sibling = common == k && open.Count > k && open[k].Kind == 'I' && open[k].List == frames[k].List;
                        bool firstNested = common == k && open.Count == k && k > 0 && frames[k - 1].Kind == 'I';
                        // Only a list that starts at 1 with text on its first line can follow text without a blank line.
                        bool interrupts = block.Lines.Count > 0 && frames[k].Marker is not [.., '.' or ')'] or ['1', _];
                        blank = sibling ? !frames[k].Tight
                            : firstNested ? (shared >= 0 && !frames[shared].Tight) || (!interrupts && previous.Lines.Count > 0 && previous.Kind is "item" or "p")
                            : true;
                    }
                    else
                    {
                        blank = !frames[k].Tight || (previous.Kind == "p" && block.Kind is "p" or "item")
                            || (previous.Kind == "item" && previous.Lines.Count > 0 && block.Kind == "p");
                    }
                }

                if (blank)
                {
                    // Only the containers both blocks share: a quote opened here starts after the blank line, so a quote
                    // that follows another stays a quote of its own.
                    lines.Add(Prefix(frames, common, isFirstLine: false, markers, count: common).TrimEnd());
                }
            }

            // A new list right after another at the same depth would join it: give it the other marker character.
            for (int i = common; i < frames.Count; i++)
            {
                MarkdownFrame frame = frames[i];
                if (frame.Kind != 'I')
                {
                    continue;
                }

                if (!markers.TryGetValue(frame.List, out string? chosen))
                {
                    string marker = frame.Marker;
                    if (lastAtDepth.TryGetValue(i, out (int List, char Char) last) && last.List != frame.List && last.Char == marker[^1])
                    {
                        marker = marker[^1] switch
                        {
                            '-' => "*",
                            '*' or '+' => "-",
                            '.' => marker[..^1] + ")",
                            _ => marker[..^1] + ".",
                        };
                    }

                    chosen = marker[^1].ToString();
                    markers[frame.List] = chosen;
                }

                lastAtDepth[i] = (frame.List, chosen[^1]);
            }

            int markerFrom = joins ? pendingMarker : common;
            pendingMarker = block.Lines.Count == 0 ? common : -1;
            for (int j = 0; j < block.Lines.Count; j++)
            {
                string prefix = Prefix(frames, markerFrom, j == 0, markers);

                // A rule on the marker line is written with underscores, so "- ---" is not read as a rule of its own.
                string line = block.Lines[j];
                if (block.Kind == "hr" && j == 0)
                {
                    // A "---" right under text would make that text a heading.
                    line = joins ? "___" : previous?.Kind is "item" or "p" && lines.Count > 0 && lines[^1].Trim(' ', '>').Length > 0 ? "***" : line;
                }

                lines.Add(line.Length == 0 ? prefix.TrimEnd() : prefix + line);
            }

            open = frames;
            previous = block;
        }

        if (pendingMarker >= 0)
        {
            lines.Add(Prefix(open, pendingMarker, isFirstLine: true, markers).TrimEnd());
        }
    }

    /// <summary>
    /// The prefix for a line: "> " per quote, and per list item its marker on the first line of a newly opened item, else
    /// spaces as wide as the marker. With <paramref name="count"/>, only the first that many frames.
    /// </summary>
    private static string Prefix(IReadOnlyList<MarkdownFrame> frames, int common, bool isFirstLine, Dictionary<int, string> markers, int count = int.MaxValue)
    {
        StringBuilder prefix = new();
        for (int i = 0; i < Math.Min(count, frames.Count); i++)
        {
            MarkdownFrame frame = frames[i];
            if (frame.Kind == 'Q')
            {
                prefix.Append("> ");
                continue;
            }

            string marker = frame.Marker;
            if (markers.TryGetValue(frame.List, out string? chosen) && chosen[^1] != marker[^1])
            {
                marker = marker[..^1] + chosen[^1];
            }

            prefix.Append(i >= common && isFirstLine ? marker + " " : new string(' ', marker.Length + 1));
        }

        return prefix.ToString();
    }

    private static int QuoteDepth(Paragraph paragraph)
    {
        if (paragraph.Style?.Id != "BlockQuote")
        {
            return 0;
        }

        // The indent is the file's to set, so the depth it stands for is bounded.
        return (int)Math.Clamp(Math.Round(paragraph.GetEffectiveFormat().LeftIndent / 36), 1, MaxQuoteDepth);
    }

    private static bool IsCode(Paragraph paragraph)
    {
        if (paragraph.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format) is { Kind: "code" })
        {
            return true;
        }

        return paragraph.ListLabel is null && paragraph.Style is { } style && style.BasedOnChain().Any(s => s.Id is "HTMLPreformatted" or "HTMLPreformattedChar" or "SourceCode" or "Code");
    }

    private string Marker(Paragraph paragraph, ListLabel label)
    {
        if (label.Format.NumberStyle == NumberStyle.Bullet)
        {
            char bullet = paragraph.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format)?.Marker is char c and ('-' or '*' or '+') ? c : '-';
            return bullet.ToString();
        }

        // The number is the list's count at this level, whatever the label makes of it; Markdown has only "3." and "3)".
        string number = Math.Clamp(label.Value, 0, 999_999_999).ToString(CultureInfo.InvariantCulture);
        if (!label.Text.AsSpan().TrimEnd(".)").SequenceEqual(number))
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "list labels, written as plain numbers");
        }

        char delimiter = paragraph.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format)?.Marker is ')' ? ')' : '.';
        return number + delimiter;
    }

    private List<string> ParagraphLines(Paragraph paragraph)
    {
        if (paragraph.Extensions.Get<MarkdownExtension>(MarkdownExtension.Format) is { Kind: "hr" } || IsRule(paragraph))
        {
            return ["---"];
        }

        int outline = paragraph.GetEffectiveFormat().OutlineLevel;
        List<string> text = InlineLines(paragraph, task: false);
        if (outline is >= 0 and <= 5)
        {
            string line = string.Join(" ", text.Select(l => l.EndsWith('\\') ? l[..^1] : l)).Trim();

            // A closing run of # would be read as the heading's closing sequence.
            int hashes = 0;
            while (hashes < line.Length && line[line.Length - 1 - hashes] == '#')
            {
                hashes++;
            }

            if (hashes > 0 && (hashes == line.Length || line[line.Length - 1 - hashes] is ' ' or '\t'))
            {
                line = line[..^hashes] + "\\" + line[^hashes..];
            }

            return [new string('#', outline + 1) + (line.Length > 0 ? " " + line : "")];
        }

        if (paragraph.Format.Alignment is ParagraphAlignment.Center or ParagraphAlignment.Right)
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "paragraph alignment");
        }

        return text;
    }

    private List<string> NumberedHeading(Paragraph paragraph, ListLabel label)
    {
        List<string> lines = ParagraphLines(paragraph);
        if (label.Format.NumberStyle == NumberStyle.Bullet || label.Text.Length == 0)
        {
            if (label.Text.Length > 0)
            {
                warnings.Add(ConversionWarningKind.FormattingDropped, "bullets on headings");
            }

            return lines;
        }

        if (lines is [{ } line] && line.StartsWith('#'))
        {
            int text = line.IndexOf(' ');
            string hashes = text < 0 ? line : line[..text];
            lines[0] = hashes + " " + Escape(label.Text, atLineStart: false) + (text < 0 ? "" : line[text..]);
        }

        return lines;
    }

    private static bool IsRule(Paragraph paragraph)
    {
        return paragraph.Inlines.Count == 0 && paragraph.Format.BorderBottom is { IsVisible: true } && paragraph.Format.BorderTop is null;
    }

    private void WriteCode(List<Paragraph> paragraphs, List<string> lines, int depth)
    {
        List<string> code = [];
        foreach (Paragraph paragraph in paragraphs)
        {
            StringBuilder line = new();
            foreach (Node node in paragraph.Descendants())
            {
                switch (node)
                {
                    case Run run when run.Revision is not { Removes: true } && !IsHidden(run):
                        line.Append(run.Text);
                        break;
                    case Tab:
                        line.Append('\t');
                        break;
                    case Break:
                        code.Add(line.ToString());
                        line.Clear();
                        break;
                }
            }

            code.Add(line.ToString());
        }

        string info = paragraphs[0].Extensions.Get<MarkdownExtension>(MarkdownExtension.Format)?.Info ?? "";
        char fenceChar = info.Contains('`') ? '~' : '`';
        int longest = code.Select(l => LongestRun(l, fenceChar)).DefaultIfEmpty(0).Max();
        string fence = new(fenceChar, Math.Max(3, longest + 1));
        string prefix = depth > 0 ? string.Concat(Enumerable.Repeat("> ", depth)) : "";
        lines.Add(prefix + fence + info);
        lines.AddRange(code.Select(l => prefix + l));
        lines.Add(prefix + fence);
    }

    private void WriteTable(Table table, List<string> lines)
    {
        List<List<string>> rows = [];
        List<ParagraphAlignment?> alignments = [];
        foreach (Row row in table.Rows)
        {
            if (AcceptsChanges && row.Revision is { Removes: true })
            {
                warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
                continue;
            }

            List<string> cells = [];
            Span(cells, row.Format.GridBefore ?? 0);
            foreach (Cell cell in row.Cells)
            {
                if (cell.Format.GridSpan > 1 || cell.Format.VerticalMerge is VerticalMerge.Restart or VerticalMerge.Continue)
                {
                    warnings.Add(ConversionWarningKind.MergedCellsSplit, "merged table cells");
                }

                List<string> parts = [];
                CellParts(cell.Blocks, parts, header: rows.Count == 0);

                if (parts.Count > 1)
                {
                    warnings.Add(ConversionWarningKind.TableSimplified, "paragraphs in table cells, joined with line breaks");
                }

                cells.Add(string.Join("<br>", parts.Where(p => p.Length > 0)).Replace("|", "\\|", StringComparison.Ordinal));
                int column = cells.Count - 1;
                while (alignments.Count <= column)
                {
                    alignments.Add(null);
                }

                if (rows.Count == 1 || (rows.Count == 0 && alignments[column] is null))
                {
                    alignments[column] = cell.Paragraphs.FirstOrDefault()?.Format.Alignment;
                }

                // A merged cell takes the columns it spans, so the cells after it stay under theirs.
                Span(cells, (cell.Format.GridSpan ?? 1) - 1);
            }

            rows.Add(cells);
        }

        if (rows.Count == 0)
        {
            return;
        }

        int columns = Math.Max(1, rows.Max(r => r.Count));
        foreach (List<string> row in rows)
        {
            while (row.Count < columns)
            {
                row.Add("");
            }
        }

        lines.Add("| " + string.Join(" | ", rows[0]) + " |");
        lines.Add("|" + string.Join("|", Enumerable.Range(0, columns).Select(c => (c < alignments.Count ? alignments[c] : null) switch
        {
            ParagraphAlignment.Center => ":-:",
            ParagraphAlignment.Right => "--:",
            ParagraphAlignment.Left => ":--",
            _ => "---",
        })) + "|");
        foreach (List<string> row in rows.Skip(1))
        {
            lines.Add("| " + string.Join(" | ", row) + " |");
        }
    }

    /// <summary>Empty cells for the grid columns a merged cell or a row's indent takes.</summary>
    private static void Span(List<string> cells, int columns)
    {
        for (int i = 0; i < columns && cells.Count < MaxSpannedColumns; i++)
        {
            cells.Add("");
        }
    }

    /// <summary>The text shown of a table or other block inside a cell, on one line.</summary>
    private string NestedText(Block block)
    {
        Paragraph[] nested = [.. block.Descendants<Paragraph>()];
        return nested.Length == 0
            ? block.GetText().Replace(ControlChar.ParagraphBreak, ' ')
            : string.Join(' ', nested.Where(n => !IsLeftOut(n, block) && !IsGone(n)).Select(ShownText));
    }

    /// <summary>
    /// Whether a paragraph inside <paramref name="outer"/> is not part of its text: a comment's or a note's, a text box's when
    /// text boxes are omitted, or in a table row or a text box deleted as a tracked change.
    /// </summary>
    private bool IsLeftOut(Paragraph paragraph, Block outer)
    {
        for (Node? node = paragraph.Parent; node is not null && node != outer.Parent; node = node.Parent)
        {
            if (node is Comment)
            {
                warnings.Add(ConversionWarningKind.CommentsDropped, "comments");
                return true;
            }

            if (node is Footnote || (node is Shape && options.TextBoxes == MarkdownTextBoxes.Omit)
                || (AcceptsChanges && node is Row { Revision.Removes: true } or Inline { Revision.Removes: true }))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A cell's blocks as parts of its one line; a paragraph's text boxes follow it as parts of their own.</summary>
    private void CellParts(NodeCollection<Block> blocks, List<string> parts, bool header)
    {
        foreach (Block block in blocks)
        {
            if (block is Paragraph p)
            {
                parts.Add(CellText(InlineLines(p, task: false, header, keepLastBreak: true)));
                if (textBoxes.Count > 0)
                {
                    TextBoxStory[] boxes = [.. textBoxes];
                    textBoxes.Clear();
                    foreach (TextBoxStory box in boxes)
                    {
                        CellParts(box.Blocks, parts, header);
                    }
                }
            }
            else
            {
                warnings.Add(ConversionWarningKind.TableSimplified, "nested tables and blocks in cells, written as text");
                parts.Add(Escape(NestedText(block).ReplaceLineEndings(" ").Trim(), atLineStart: false));
            }
        }
    }

    /// <summary>A paragraph's lines on the cell's one line: a line break as &lt;br&gt;, where a backslash would show.</summary>
    private static string CellText(List<string> lines)
    {
        if (lines.Count == 1)
        {
            return lines[0];
        }

        StringBuilder text = new();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (i == lines.Count - 1)
            {
                text.Append(line);
                break;
            }

            // An odd backslash at the end is the hard break's; an even one is the text's own.
            bool hard = (line.Length - line.AsSpan().TrimEnd('\\').Length) % 2 == 1;
            text.Append(hard ? line.AsSpan(0, line.Length - 1) : line).Append(hard ? "<br>" : " ");
        }

        return text.ToString();
    }

    // Inlines.

    /// <summary>The paragraph's inlines as Markdown, split into lines at line breaks (each ending with a backslash but the last).</summary>
    private List<string> InlineLines(Paragraph paragraph, bool task, bool header = false, bool keepLastBreak = false)
    {
        StringBuilder text = new();
        InlineState state = new() { Outer = (header, false, false) };
        bool first = true;
        foreach (Inline inline in paragraph.Inlines)
        {
            if (task && first && inline is InlineContentControl { Properties.Kind: ContentControlKind.CheckBox } box)
            {
                text.Append(box.Properties.IsChecked == true ? "[x] " : "[ ] ");
                first = false;
                state.SkipLeadingSpace = true;
                continue;
            }

            first = false;
            WriteInline(inline, text, state);
        }

        Finish(text, state);
        string result = text.ToString().TrimEnd(' ', '\t');

        // A backslash ending the paragraph is no line break but shows as a backslash, so breaks at the end are left out. An
        // even number of backslashes before the line feed are the text's own.
        while (!keepLastBreak && result.EndsWith('\n') && (result.Length - 1 - result.AsSpan(0, result.Length - 1).TrimEnd('\\').Length) % 2 == 1)
        {
            result = result[..^2].TrimEnd(' ', '\t');
        }

        if (result.Length == 0)
        {
            return [];
        }

        // White space at the start of the paragraph is part of its text only when written as character references.
        int leadingWhite = 0;
        while (leadingWhite < result.Length && result[leadingWhite] is ' ' or '\t')
        {
            leadingWhite++;
        }

        if (leadingWhite > 0)
        {
            result = string.Concat(result[..leadingWhite].Select(c => c == '\t' ? "&#9;" : "&#32;")) + result[leadingWhite..];
        }

        string[] lines = result.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = EscapeLineStart(lines[i].TrimStart(' ', '\t'));
        }

        return [.. lines];
    }

    /// <summary>Closes what is open at the end of a stretch of inlines: emphasis, then a change's mark.</summary>
    private void Finish(StringBuilder text, InlineState state)
    {
        state.Close(text);
        if (openRevision is { } open)
        {
            text.Append(CloseMark(open));
            openRevision = null;
        }

        state.UseTagsWhereMarkersFail(text);
    }

    private string OpenMark(Revision revision)
    {
        return (options.RevisionStyle, revision.Removes) switch
        {
            (MarkdownRevisionStyle.CriticMarkup, true) => "{--",
            (MarkdownRevisionStyle.CriticMarkup, false) => "{++",
            (_, true) => "<del>",
            _ => "<ins>",
        };
    }

    private string CloseMark(Revision revision)
    {
        return (options.RevisionStyle, revision.Removes) switch
        {
            (MarkdownRevisionStyle.CriticMarkup, true) => "--}",
            (MarkdownRevisionStyle.CriticMarkup, false) => "++}",
            (_, true) => "</del>",
            _ => "</ins>",
        };
    }

    private void WriteInline(Inline inline, StringBuilder text, InlineState state)
    {
        if (options.RevisionView == RevisionView.Markup)
        {
            // Inlines with the same change share one mark; emphasis closes at its edges, so marks and emphasis nest.
            Revision? wanted = inline.Revision == outerRevision ? null : inline.Revision;
            if (wanted != openRevision)
            {
                state.Close(text);
                if (openRevision is { } open)
                {
                    text.Append(CloseMark(open));
                }

                if (wanted is not null)
                {
                    text.Append(OpenMark(wanted));
                }

                openRevision = wanted;
            }
        }
        else if (inline.Revision is { } revision)
        {
            warnings.Add(ConversionWarningKind.ChangesAccepted, "tracked changes, written as if accepted");
            if (revision.Removes)
            {
                return;
            }
        }

        if (state.FieldCodeDepth > 0 && inline is not (FieldStart or FieldSeparator or FieldEnd))
        {
            return;
        }

        switch (inline)
        {
            case Run run when IsHidden(run):
                warnings.Add(ConversionWarningKind.FormattingDropped, "hidden text, left out");
                break;
            case Run run:
                WriteText(run, run.Text, text, state);
                break;
            case Tab:
                state.Close(text);
                text.Append('\t');
                break;
            case Break b:
                if (b.Kind == BreakKind.Line)
                {
                    state.Break(text);
                }
                else
                {
                    state.Close(text);
                    warnings.Add(ConversionWarningKind.PageLayoutDropped, "page and column breaks");
                    text.Append(' ');
                }

                break;
            case Hyperlink link when link.Inlines.Count > 0 && HoldsNothingShown(link.Inlines):
                warnings.Add(
                    link.Inlines.Any(i => i.Revision is { Removes: true }) ? ConversionWarningKind.ChangesAccepted : ConversionWarningKind.FormattingDropped,
                    link.Inlines.Any(i => i.Revision is { Removes: true }) ? "tracked changes, written as if accepted" : "hidden text, left out");
                break;
            case Hyperlink link:
                {
                    List<Run> linkRuns = [.. link.Descendants<Run>()];
                    (bool Bold, bool Italic, bool Strike, bool Code)[] linkFlags = [.. linkRuns.Select(Flags)];
                    bool shareBold = linkFlags.Length > 0 && linkFlags.All(x => x.Bold);
                    bool shareItalic = linkFlags.Length > 0 && linkFlags.All(x => x.Italic);
                    bool shareStrike = linkFlags.Length > 0 && linkFlags.All(x => x.Strike);
                    state.Set(text, shareBold, shareItalic, shareStrike, "");
                    StringBuilder inner = new();
                    InlineState innerState = new() { Outer = (shareBold, shareItalic, shareStrike) };
                    (Revision? savedOpen, Revision? savedOuter) = (openRevision, outerRevision);
                    (openRevision, outerRevision) = (null, savedOpen ?? savedOuter);
                    foreach (Inline child in link.Inlines)
                    {
                        WriteInline(child, inner, innerState);
                    }

                    Finish(inner, innerState);
                    (openRevision, outerRevision) = (savedOpen, savedOuter);
                    string destination = link.Address is { } address ? address + (link.Anchor is { } a ? "#" + a : "") : "#" + link.Anchor;
                    if (inner.ToString() == Escape(destination, atLineStart: false) && link.Address is not null && link.Tooltip is null && IsAutolink(destination))
                    {
                        text.Append('<').Append(destination).Append('>');
                    }
                    else
                    {
                        EscapeBang(text);
                        text.Append('[').Append(inner).Append("](").Append(Destination(destination)).Append(Title(link.Tooltip)).Append(')');
                    }

                    break;
                }

            case InlineContentControl control:
                warnings.Add(ConversionWarningKind.ContentControlsDropped, "content controls, written as their content");
                foreach (Inline child in control.Inlines)
                {
                    WriteInline(child, text, state);
                }

                break;
            case Ruby ruby:
                warnings.Add(ConversionWarningKind.FormattingDropped, "ruby, written as its base text");
                foreach (Inline child in ruby.Inlines)
                {
                    WriteInline(child, text, state);
                }

                break;
            case Picture picture:
                {
                    if (picture.SourceUrl is null && images.Skips(picture))
                    {
                        break;
                    }

                    if (picture.SourceUrl is null && options.ImageWriter is null && !options.EmbedImages && options.Images == MarkdownImageMode.Placeholders)
                    {
                        state.Close(text);
                        text.Append("<!-- image -->");
                        break;
                    }

                    string? url = PictureUrl(picture);
                    if (url is null)
                    {
                        break;
                    }

                    state.Close(text);
                    text.Append("![").Append(Escape(picture.Description ?? "", atLineStart: false)).Append("](").Append(Destination(url)).Append(Title(picture.Title)).Append(')');
                    break;
                }

            case Footnote note:
                state.Close(text);
                if (note.OwnerStory is NoteStory)
                {
                    text.Append(Escape(note.Mark, atLineStart: false));
                    break;
                }

                notes.Add(note);
                EscapeBang(text);
                text.Append("[^").Append(notes.Count.ToString(CultureInfo.InvariantCulture)).Append(']');
                break;
            case Comment:
                warnings.Add(ConversionWarningKind.CommentsDropped, "comments");
                break;
            case Island island when island.Format == "html":
                state.Close(text);
                text.Append(island.Markup);
                break;
            case Island island:
                warnings.Add(ConversionWarningKind.DrawingDropped, "equations, charts and other kept objects" + (island.Text.Length > 0 ? ", written as their text" : ""));
                WriteText(null, island.Text, text, state);
                break;
            case Shape { TextBox: { } box } when options.TextBoxes != MarkdownTextBoxes.Omit:
                warnings.Add(ConversionWarningKind.LayoutApproximated, "text boxes, written after their paragraph");
                textBoxes.Add(box);
                break;
            case Shape:
                warnings.Add(ConversionWarningKind.DrawingDropped, options.TextBoxes == MarkdownTextBoxes.Omit ? "shapes and text boxes" : "shapes");
                break;
            case FieldStart:
                state.FieldCodeDepth++;
                state.FieldCodes.Push(true);
                warnings.Add(ConversionWarningKind.FieldsFlattened, "fields, written as their results");
                break;
            case FieldSeparator when state.FieldCodes.Count > 0:
                state.FieldCodes.Pop();
                state.FieldCodes.Push(false);
                state.FieldCodeDepth--;
                break;
            case FieldEnd when state.FieldCodes.Count > 0:
                if (state.FieldCodes.Pop())
                {
                    state.FieldCodeDepth--;
                }

                break;
        }
    }

    /// <summary>A '!' just before a '[' of the writer's would make what follows an image, so it is escaped.</summary>
    private static void EscapeBang(StringBuilder text)
    {
        if (text.Length == 0 || text[^1] != '!')
        {
            return;
        }

        int backslashes = 0;
        while (backslashes < text.Length - 1 && text[text.Length - 2 - backslashes] == '\\')
        {
            backslashes++;
        }

        if (backslashes % 2 == 0)
        {
            text.Insert(text.Length - 1, '\\');
        }
    }

    /// <summary>
    /// Whether an address can be written as &lt;address&gt;: CommonMark's absolute URI, a scheme of 2 to 32 characters and ':'
    /// with no spaces, control characters or angle brackets after it.
    /// </summary>
    private static bool IsAutolink(string address)
    {
        int colon = address.IndexOf(':', StringComparison.Ordinal);
        if (colon is < 2 or > 32 || !char.IsAsciiLetter(address[0]))
        {
            return false;
        }

        for (int i = 1; i < colon; i++)
        {
            if (!char.IsAsciiLetterOrDigit(address[i]) && address[i] is not ('+' or '.' or '-'))
            {
                return false;
            }
        }

        return !address.AsSpan(colon + 1).ContainsAnyInRange('\0', ' ') && !address.AsSpan().ContainsAny('<', '>');
    }

    private void WriteText(Run? run, string value, StringBuilder text, InlineState state)
    {
        if (value.Length == 0)
        {
            return;
        }

        (bool bold, bool italic, bool strike, bool code) = run is null ? (false, false, false, false) : Flags(run);
        if (code)
        {
            // A code span from Markdown keeps its spaces (CommonMark's padding rule takes one off each side when both have
            // one); monospaced text from elsewhere keeps its spaces outside the span. Code right after code in the same
            // emphasis joins its span: two fences side by side would read as one span with the backticks in it.
            bool span = run!.Style?.BasedOnChain().Any(s => s.Id == "HTMLCode") == true;
            string inner = span ? value : value.Trim(' ');
            if (inner.Length == 0)
            {
                if (state.InCode)
                {
                    state.PendingSpace += value;
                }
                else
                {
                    state.Close(text);
                    text.Append(value);
                }

                return;
            }

            string before = span ? "" : value[..value.IndexOf(inner[0])];
            string after = span ? "" : value[(before.Length + inner.Length)..];
            state.Code(text, bold, italic, strike, before, inner);
            state.PendingSpace = after;
            return;
        }

        if (state.SkipLeadingSpace)
        {
            value = value.TrimStart(' ');
            state.SkipLeadingSpace = false;
            if (value.Length == 0)
            {
                return;
            }
        }

        // Spaces stay outside emphasis markers, which cannot sit next to white space.
        string trimmedStart = value.TrimStart(' ', '\t');
        string leading = value[..(value.Length - trimmedStart.Length)];
        string core = trimmedStart.TrimEnd(' ', '\t');
        string trailing = trimmedStart[core.Length..];
        if (core.Length == 0)
        {
            state.Close(text);
            text.Append(value);
            return;
        }

        state.Set(text, bold, italic, strike, leading);
        text.Append(Escape(core, atLineStart: false));
        state.PendingSpace = trailing;
    }

    private (bool Bold, bool Italic, bool Strike, bool Code) Flags(Run run)
    {
        RunFormat direct = run.Format;
        bool? bold = direct.Bold, italic = direct.Italic, strike = direct.Strikethrough;
        string? font = direct.FontAscii;
        bool codeStyle = false;
        for (Style? s = run.Style; s is not null; s = s.BasedOn)
        {
            RunFormat format = ((CharacterStyle)s).RunFormat;
            bold ??= format.Bold;
            italic ??= format.Italic;
            strike ??= format.Strikethrough;
            font ??= format.FontAscii;
            codeStyle |= s.Id is "HTMLCode" or "VerbatimChar" or "Code" or "InlineCode";
        }

        bool code = codeStyle || (font is not null && MonospaceFonts.Contains(font));
        if (direct.Color is not null || direct.Size is not null || direct.Highlight is not null || direct.Underline is not null and not UnderlineStyle.None || (direct.FontAscii is { } f && !MonospaceFonts.Contains(f)))
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "colours, fonts, sizes, underlines and highlights");
        }

        return (bold == true, italic == true, strike == true, code);
    }

    /// <summary>The markers open for the text written so far, closed and opened as formatting changes.</summary>
    private sealed class InlineState
    {
        private readonly List<(string Marker, int At)> open = [];

        /// <summary>The closed pairs of markers that CommonMark may not read as emphasis.</summary>
        private List<(int Open, int Close, string Marker)>? pairs;

        /// <summary>What waits to be written; made only for a paragraph that has any, as most have not.</summary>
        private Deferred? deferred;

        public bool InCode => deferred?.Code is not null;

        public string PendingSpace { get; set; } = "";

        public bool SkipLeadingSpace { get; set; }

        public int FieldCodeDepth { get; set; }

        public Stack<bool> FieldCodes { get; } = new();

        public (bool Bold, bool Italic, bool Strike) Outer { get; init; }

        private sealed class Deferred
        {
            /// <summary>The code span being gathered, written when something else follows: its first piece, and all of them once there are more.</summary>
            public string? Code;

            public StringBuilder? Joined;

            public (bool Bold, bool Italic, bool Strike) Flags;

            /// <summary>Line breaks met inside emphasis, written once it is known whether it closes before them.</summary>
            public string Break = "";
        }

        /// <summary>Adds code, to the span being gathered when its emphasis is the same.</summary>
        public void Code(StringBuilder text, bool bold, bool italic, bool strike, string leading, string value)
        {
            if (InCode && deferred!.Flags == (bold, italic, strike))
            {
                if (deferred.Joined is null or { Length: 0 })
                {
                    (deferred.Joined ??= new()).Append(deferred.Code);
                }

                deferred.Joined.Append(PendingSpace).Append(leading).Append(value);
                PendingSpace = "";
                return;
            }

            Set(text, bold, italic, strike, leading);
            deferred ??= new();
            deferred.Flags = (bold, italic, strike);
            deferred.Code = value;
        }

        /// <summary>A hard line break; spaces before it would be lost, so they go first.</summary>
        public void Break(StringBuilder text)
        {
            FlushCode(text);
            if (open.Count == 0)
            {
                text.Append(PendingSpace).Append("\\\n");
            }
            else
            {
                (deferred ??= new()).Break += PendingSpace + "\\\n";
            }

            PendingSpace = "";
        }

        private void WriteBreak(StringBuilder text)
        {
            if (deferred is { Break.Length: > 0 })
            {
                text.Append(deferred.Break);
                deferred.Break = "";
            }
        }

        private void FlushCode(StringBuilder text)
        {
            if (deferred?.Code is null)
            {
                return;
            }

            string value = (deferred.Joined is { Length: > 0 } ? deferred.Joined.ToString() : deferred.Code).Replace('\n', ' ');
            deferred.Code = null;
            deferred.Joined?.Clear();
            string fence = new('`', LongestRun(value, '`') + 1);
            bool padded = value.StartsWith('`') || value.EndsWith('`') || (value.Trim(' ').Length > 0 && value.StartsWith(' ') && value.EndsWith(' '));
            text.Append(fence).Append(padded ? " " : "").Append(value).Append(padded ? " " : "").Append(fence);
        }

        public void Set(StringBuilder text, bool bold, bool italic, bool strike, string leading)
        {
            FlushCode(text);
            bool wantStrike = strike && !Outer.Strike;
            bool wantBold = bold && !Outer.Bold;
            bool wantItalic = italic && !Outer.Italic;

            // Keep the open markers that are still wanted (as far as they nest), close the rest, then open what is missing.
            int keep = 0;
            while (keep < open.Count && open[keep].Marker switch { "~~" => wantStrike, "**" => wantBold, _ => wantItalic })
            {
                keep++;
            }

            // Markers that close do so before the break: after it they would not close.
            CloseTo(text, keep);
            WriteBreak(text);
            text.Append(PendingSpace).Append(leading);
            PendingSpace = "";
            Open(text, "~~", wantStrike);
            Open(text, "**", wantBold);
            Open(text, "*", wantItalic);
        }

        private void Open(StringBuilder text, string marker, bool wanted)
        {
            if (wanted && !IsOpen(marker))
            {
                open.Add((marker, text.Length));
                text.Append(marker);
            }
        }

        private bool IsOpen(string marker)
        {
            foreach ((string at, int _) in open)
            {
                if (at == marker)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether the pair about to close at the text's end may fail: its opening marker does, or a space or punctuation
        /// stands before the closing one, whose other side is not written yet.
        /// </summary>
        private static bool MayFail(StringBuilder text, int at, int length)
        {
            if (!CanOpen(text, at, length))
            {
                return true;
            }

            int end = text.Length;
            while (end > 0 && text[end - 1] == text[at] && !Escaped(text, end - 1))
            {
                end--;
            }

            int before = Before(text, end);
            return IsSpace(before) || IsPunctuation(before);
        }

        public void Close(StringBuilder text)
        {
            FlushCode(text);
            CloseTo(text, 0);
            WriteBreak(text);
            text.Append(PendingSpace);
            PendingSpace = "";
        }

        /// <summary>
        /// Writes a pair of markers as HTML tags where CommonMark would not read them as emphasis: a marker next to punctuation
        /// or a no-break space with a letter on its other side cannot open or close, as in "**注意：**请阅读". Called once all
        /// of the text the pairs are in is written.
        /// </summary>
        public void UseTagsWhereMarkersFail(StringBuilder text)
        {
            if (pairs is null)
            {
                return;
            }

            List<(int At, int Length, string Tag)>? edits = null;
            foreach ((int start, int end, string marker) in pairs)
            {
                if (CanOpen(text, start, marker.Length) && CanClose(text, end, marker.Length))
                {
                    continue;
                }

                string name = marker switch { "**" => "strong", "*" => "em", _ => "del" };
                (edits ??= []).Add((start, marker.Length, "<" + name + ">"));
                edits.Add((end, marker.Length, "</" + name + ">"));
            }

            pairs = null;
            if (edits is not null)
            {
                // From the end, so the places still to be edited do not move.
                edits.Sort((a, b) => b.At.CompareTo(a.At));
                foreach ((int at, int length, string tag) in edits)
                {
                    text.Remove(at, length).Insert(at, tag);
                }
            }
        }

        /// <summary>CommonMark's left-flanking rule for the whole run of the marker's character around it.</summary>
        private static bool CanOpen(StringBuilder text, int at, int length)
        {
            (int start, int end) = DelimiterRun(text, at, length);
            (int before, int after) = (Before(text, start), After(text, end));
            return !IsSpace(after) && (!IsPunctuation(after) || IsSpace(before) || IsStrictPunctuation(before));
        }

        private static bool CanClose(StringBuilder text, int at, int length)
        {
            (int start, int end) = DelimiterRun(text, at, length);
            (int before, int after) = (Before(text, start), After(text, end));
            return !IsSpace(before) && (!IsPunctuation(before) || IsSpace(after) || IsStrictPunctuation(after));
        }

        private static (int Start, int End) DelimiterRun(StringBuilder text, int at, int length)
        {
            char c = text[at];
            int start = at;
            int end = at + length;
            while (start > 0 && text[start - 1] == c && !Escaped(text, start - 1))
            {
                start--;
            }

            while (end < text.Length && text[end] == c)
            {
                end++;
            }

            return (start, end);
        }

        private static bool Escaped(StringBuilder text, int at)
        {
            int backslashes = 0;
            while (at - backslashes > 0 && text[at - 1 - backslashes] == '\\')
            {
                backslashes++;
            }

            return backslashes % 2 == 1;
        }

        /// <summary>The character before <paramref name="at"/>, or a space at the start of the text.</summary>
        private static int Before(StringBuilder text, int at)
        {
            if (at == 0)
            {
                return ' ';
            }

            char c = text[at - 1];
            return char.IsLowSurrogate(c) && at > 1 && char.IsHighSurrogate(text[at - 2]) ? char.ConvertToUtf32(text[at - 2], c) : c;
        }

        private static int After(StringBuilder text, int at)
        {
            if (at >= text.Length)
            {
                return ' ';
            }

            char c = text[at];
            return char.IsHighSurrogate(c) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]) ? char.ConvertToUtf32(c, text[at + 1]) : c;
        }

        private static bool IsSpace(int c) => c <= char.MaxValue && char.IsWhiteSpace((char)c);

        /// <summary>Punctuation to any CommonMark reader: Unicode punctuation and ASCII's.</summary>
        private static bool IsStrictPunctuation(int c) =>
            c < 128 ? char.IsPunctuation((char)c) || char.IsSymbol((char)c)
            : Rune.TryCreate(c, out Rune rune) && Rune.IsPunctuation(rune);

        /// <summary>Punctuation to some reader: later specifications count symbols too.</summary>
        private static bool IsPunctuation(int c) => Rune.TryCreate(c, out Rune rune) && (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune));

        private void CloseTo(StringBuilder text, int keep)
        {
            for (int i = open.Count - 1; i >= keep; i--)
            {
                (string marker, int at) = open[i];
                if (MayFail(text, at, marker.Length))
                {
                    (pairs ??= []).Add((at, text.Length, marker));
                }

                text.Append(marker);
                open.RemoveAt(i);
            }
        }
    }

    private static int LongestRun(string text, char c)
    {
        int longest = 0, current = 0;
        foreach (char ch in text)
        {
            current = ch == c ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        return longest;
    }

    /// <summary>Backslash-escapes what Markdown would read as markup.</summary>
    internal static string Escape(string text, bool atLineStart)
    {
        StringBuilder result = new(text.Length + 8);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            // An entity is at most 33 characters from '&' to ';', so no further is searched.
            bool entity = c == '&' && i + 2 < text.Length && (text[i + 1] == '#' || char.IsAsciiLetter(text[i + 1]))
                && text.AsSpan(i + 1, Math.Min(33, text.Length - i - 1)).Contains(';');
            if (c is '\n' or '\r')
            {
                result.Append(c == '\n' ? "&#10;" : "&#13;");
                continue;
            }

            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '~' or '|' || entity)
            {
                result.Append('\\');
            }

            result.Append(c);
        }

        return atLineStart ? EscapeLineStart(result.ToString()) : result.ToString();
    }

    /// <summary>Escapes what would start a block at the start of a line: headings, quotes, list markers, rules, setext underlines.</summary>
    private static string EscapeLineStart(string line)
    {
        if (line.Length == 0)
        {
            return line;
        }

        char c = line[0];

        // White space other than spaces and tabs (a no-break space, say) as a character reference: some readers trim it.
        if (char.IsWhiteSpace(c) && c is not ' ' and not '\t')
        {
            return "&#" + ((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture) + ";" + line[1..];
        }

        if (c is '#' or '+' or '-' or '=' or '>')
        {
            return "\\" + line;
        }

        int digits = 0;
        while (digits < line.Length && char.IsAsciiDigit(line[digits]))
        {
            digits++;
        }

        return digits > 0 && digits < line.Length && line[digits] is '.' or ')' ? line[..digits] + "\\" + line[digits..] : line;
    }

    private static string Destination(string url)
    {
        bool angle = url.Any(c => c is ' ' or '(' or ')' or '<' or '>' or '\n' || char.IsControl(c));
        if (!angle)
        {
            return url.Replace("\\", "\\\\", StringComparison.Ordinal);
        }

        return "<" + url.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("<", "\\<", StringComparison.Ordinal).Replace(">", "\\>", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal) + ">";
    }

    private static string Title(string? title)
    {
        // A title may run over lines but not hold a blank one, so its line breaks become spaces.
        return title is null ? "" : " \"" + title.ReplaceLineEndings(" ").Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static string Yaml(string value)
    {
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
