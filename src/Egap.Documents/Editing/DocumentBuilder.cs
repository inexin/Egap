namespace Egap.Documents;

/// <summary>
/// Writes into a document at a cursor (Phase 6 design Q3, as Aspose.Words' DocumentBuilder): text, paragraphs, breaks,
/// tables, pictures, fields, hyperlinks and bookmarks. The cursor sits in a paragraph, before an inline or at its end;
/// <see cref="Font"/> and <see cref="ParagraphFormat"/> give what is written its direct formatting.
/// </summary>
public sealed partial class DocumentBuilder
{
    // The PDF files InsertPdfPage read, by full path, for each document: one array per file, so the file is opened once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, Dictionary<string, byte[]>> PdfFiles = [];

    private readonly Stack<TableState> tables = new();
    private readonly Stack<(ContentControl Group, Paragraph Paragraph, Inline? Before)> groups = new();
    // The paragraph the cursor is in, and the section whose body gets one when the cursor first needs it.
    private Paragraph? cursorParagraph;
    private Section? end;
    private Inline? before;

    /// <summary>
    /// A builder with its cursor at the end of the document, adding a section and a paragraph when it has none. When the
    /// document ends with a table or a content control, the paragraph after it is added when the cursor is first used there.
    /// </summary>
    public DocumentBuilder(Document document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        MoveToDocumentEnd();
    }

    private Paragraph Cursor
    {
        get => cursorParagraph ??= end!.Body.AddParagraph();
        set => cursorParagraph = value;
    }

    /// <summary>The document being written.</summary>
    public Document Document { get; }

    /// <summary>Character formatting for the text written from now on; changing it does not change text already written.</summary>
    public RunFormat Font { get; } = new();

    /// <summary>
    /// Paragraph formatting the cursor's paragraph gets and new paragraphs take with them; changes apply to the current
    /// paragraph when <see cref="ApplyParagraphFormat"/> is called and to each paragraph started after that.
    /// </summary>
    public ParagraphFormat ParagraphFormat { get; } = new();

    /// <summary>The paragraph the cursor is in.</summary>
    public Paragraph CurrentParagraph => Cursor;

    /// <summary>The inline the cursor is before, or null at the end of the paragraph.</summary>
    public Inline? CurrentNode => before;

    /// <summary>The style of the cursor's paragraph; setting it restyles that paragraph.</summary>
    public ParagraphStyle? ParagraphStyle
    {
        get => Cursor.Style;
        set => Cursor.Style = value;
    }

    /// <summary>Gives the cursor's paragraph the builder's <see cref="ParagraphFormat"/>.</summary>
    public void ApplyParagraphFormat()
    {
        Cursor.Format.Apply(ParagraphFormat);
    }

    /// <summary>Writes <paramref name="text"/> at the cursor in one run with <see cref="Font"/>; line breaks in it become paragraphs.</summary>
    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                InsertParagraph();
            }

            if (lines[i].Length > 0)
            {
                Run run = new(Document, lines[i]);
                run.Format.Apply(Font);
                Put(run);
            }
        }
    }

    /// <summary>Writes <paramref name="text"/> and ends the paragraph.</summary>
    public void Writeln(string text = "")
    {
        Write(text);
        InsertParagraph();
    }

    /// <summary>
    /// Ends the paragraph at the cursor: what follows the cursor moves to a new paragraph after it, with the same style (or the
    /// style's next style) and direct formatting, and the cursor moves there.
    /// </summary>
    public Paragraph InsertParagraph()
    {
        Paragraph next = new(Document) { Style = Cursor.Style?.Next ?? Cursor.Style };
        next.Format.Apply(Cursor.Format);
        next.Format.Apply(ParagraphFormat);
        next.MarkFormat.Apply(Cursor.MarkFormat);

        // The inlines from the cursor on move along; inlines inside a hyperlink before the cursor stay in it.
        Inline? following = before;
        if (before is not null)
        {
            Inline top = SplitAt(before);
            List<Inline> moving = [];
            for (Node? node = top; node is Inline inline; node = node.NextSibling)
            {
                moving.Add(inline);
            }

            foreach (Inline inline in moving)
            {
                inline.Remove();
                next.Inlines.Add(inline);
            }
        }

        InsertBlockAfter(Cursor, next);
        Cursor = next;
        before = following;
        return next;
    }

    /// <summary>Writes a break: a line or column break in the paragraph, a page break followed by a new paragraph as Word does.</summary>
    public void InsertBreak(BreakKind kind)
    {
        Put(new Break(Document, kind));
        if (kind == BreakKind.Page)
        {
            InsertParagraph();
        }
    }

    /// <summary>
    /// Starts a new section at the cursor: the paragraph is ended there, and it and what follows move to a new section after
    /// the current one, with a copy of its page setup and the given start.
    /// </summary>
    public Section InsertSectionBreak(SectionStart start = SectionStart.NewPage)
    {
        Section current = Cursor.GetAncestor<Section>() ?? throw new InvalidOperationException("Section breaks go in a section's body.");
        if (Cursor.Parent != current.Body)
        {
            throw new InvalidOperationException("Section breaks go in a section's body, not in a table or control.");
        }

        InsertParagraph();
        Section next = new(Document);
        next.PageSetup.Apply(current.PageSetup);
        next.PageSetup.SectionStart = start;
        List<Block> moving = [];
        for (Node? node = Cursor; node is Block block; node = node.NextSibling)
        {
            moving.Add(block);
        }

        foreach (Block block in moving)
        {
            block.Remove();
            next.Body.Blocks.Add(block);
        }

        Document.Sections.Insert(current.IndexInParent + 1, next);
        return next;
    }

    /// <summary>Writes a tab.</summary>
    public Tab InsertTab()
    {
        return Put(new Tab(Document));
    }

    /// <summary>Writes a picture of <paramref name="image"/> at <paramref name="width"/> by <paramref name="height"/> points.</summary>
    public Picture InsertImage(ImageData image, double width, double height)
    {
        return Put(new Picture(Document, image, width, height));
    }

    /// <summary>
    /// Writes a picture of page <paramref name="pageNumber"/> of the PDF file at <paramref name="path"/> (see
    /// <see cref="ImageData.FromPdf"/>): at the page's own size in points, or at the size given, one side alone keeping the
    /// page's proportions. A PDF export places the page with its text and vectors. The file is read once for each document,
    /// however many of its pages are written, so its fonts and images go into the PDF once.
    /// </summary>
    /// <example>
    /// <code>
    /// DocumentBuilder builder = new(document);
    /// builder.InsertPdfPage("drawing.pdf", 2, width: 400);
    /// </code>
    /// </example>
    /// <param name="path">The PDF file.</param>
    /// <param name="pageNumber">The page, counted from 1.</param>
    /// <param name="width">The width in points; null for the page's own or one in proportion to <paramref name="height"/>.</param>
    /// <param name="height">The height in points; null for the page's own or one in proportion to <paramref name="width"/>.</param>
    /// <param name="box">The page's box the picture shows; the crop box, as a viewer shows the page, by default.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file has no page <paramref name="pageNumber"/>, or a size is negative.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public Picture InsertPdfPage(string path, int pageNumber = 1, double? width = null, double? height = null, Egap.Pdf.PdfPageBox box = Egap.Pdf.PdfPageBox.CropBox)
    {
        ArgumentNullException.ThrowIfNull(path);
        Dictionary<string, byte[]> files = PdfFiles.GetValue(Document, _ => new Dictionary<string, byte[]>(StringComparer.Ordinal));
        string full = Path.GetFullPath(path);
        if (!files.TryGetValue(full, out byte[]? bytes))
        {
            files[full] = bytes = File.ReadAllBytes(full);
        }

        return InsertPdfPage(bytes, pageNumber, width, height, box);
    }

    /// <summary>
    /// Writes a picture of page <paramref name="pageNumber"/> of a PDF file (see <see cref="ImageData.FromPdf"/>): at the
    /// page's own size in points, or at the size given, one side alone keeping the page's proportions. A PDF export places
    /// the page with its text and vectors.
    /// </summary>
    /// <param name="pdf">The PDF file's bytes; pass the same array for every page of one file, so its fonts are written once.</param>
    /// <param name="pageNumber">The page, counted from 1.</param>
    /// <param name="width">The width in points; null for the page's own or one in proportion to <paramref name="height"/>.</param>
    /// <param name="height">The height in points; null for the page's own or one in proportion to <paramref name="width"/>.</param>
    /// <param name="box">The page's box the picture shows; the crop box, as a viewer shows the page, by default.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file has no page <paramref name="pageNumber"/>, or a size is negative.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public Picture InsertPdfPage(ReadOnlyMemory<byte> pdf, int pageNumber = 1, double? width = null, double? height = null, Egap.Pdf.PdfPageBox box = Egap.Pdf.PdfPageBox.CropBox)
    {
        ImageData image = ImageData.FromPdf(pdf, pageNumber, box);
        (double w, double h) = ImageSize.Shown(ImageSize.PdfPage(pdf, pageNumber, box), width, height);
        return InsertImage(image, w, h);
    }

    /// <summary>
    /// Appends pages of the PDF file at <paramref name="path"/> to the end of the document, each in a section of its own at the
    /// page's size and orientation, with no margins and empty headers and footers, the page filling it. A PDF export places
    /// each page with its text and vectors, keeps its form fields fillable and its links working (see
    /// <see cref="Pdf.PdfAppendOptions"/>). The builder moves to the end of the document.
    /// </summary>
    /// <example>
    /// <code>
    /// DocumentBuilder builder = new(document);
    /// builder.AppendPdf("application-form.pdf");
    /// document.Save("letter.pdf");
    /// </code>
    /// </example>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">Which pages, and what a PDF export keeps; null for every page with its fields and links.</param>
    /// <returns>The sections added, one for each page.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range names a page the file does not have.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public IReadOnlyList<Section> AppendPdf(string path, Pdf.PdfAppendOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        Dictionary<string, byte[]> files = PdfFiles.GetValue(Document, _ => new Dictionary<string, byte[]>(StringComparer.Ordinal));
        string full = Path.GetFullPath(path);
        if (!files.TryGetValue(full, out byte[]? bytes))
        {
            files[full] = bytes = File.ReadAllBytes(full);
        }

        return AppendPdf(bytes, options);
    }

    /// <summary>
    /// Appends pages of a PDF file to the end of the document, as <see cref="AppendPdf(string, Pdf.PdfAppendOptions?)"/> does.
    /// When the document holds nothing yet (one section, its body only empty paragraphs, no headers or footers), that section
    /// gives way to the first page's.
    /// </summary>
    /// <param name="pdf">The PDF file's bytes; pass the same array for every append of one file, so its fonts are written once.</param>
    /// <param name="options">Which pages, and what a PDF export keeps; null for every page with its fields and links.</param>
    /// <returns>The sections added, one for each page.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range names a page the file does not have.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public IReadOnlyList<Section> AppendPdf(ReadOnlyMemory<byte> pdf, Pdf.PdfAppendOptions? options = null)
    {
        options ??= Pdf.PdfAppendOptions.Default;
        int count = Layout.PictureDrawers.PdfPageCount(pdf);
        IReadOnlyList<int> pages = (options.Pages ?? Egap.Pdf.PdfPageRange.All).Resolve(count);
        Section? blank = Document.Sections.Count == 1 && Document.Sections[0] is { } only && only.HeadersFooters.Count == 0
            && only.MarginBoxes.Count == 0 && only.Body.Blocks.All(b => b is Paragraph { Inlines.Count: 0 }) ? only : null;
        List<Section> sections = [];
        foreach (int index in pages)
        {
            (double width, double height) = Layout.PictureDrawers.PdfPageSize(pdf, index, Egap.Pdf.PdfPageBox.CropBox);
            Section section = new(Document);
            PageSetup setup = section.PageSetup;
            setup.PageWidth = width;
            setup.PageHeight = height;
            setup.Orientation = width > height ? PageOrientation.Landscape : PageOrientation.Portrait;
            setup.MarginTop = setup.MarginBottom = setup.MarginLeft = setup.MarginRight = 0;
            setup.HeaderDistance = setup.FooterDistance = 0;
            setup.SectionStart = SectionStart.NewPage;
            setup.DifferentFirstPage = false;

            // Empty headers and footers of every kind, so the page shows none of the sections before it.
            foreach (HeaderFooterKind kind in new[] { HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderEven, HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterEven })
            {
                PdfLetterhead.Thin(section.HeadersFooters.GetOrAdd(kind).AddParagraph());
            }

            ImageData image = new(pdf, Layout.PictureDrawers.PdfContentType(index, Egap.Pdf.PdfPageBox.CropBox, options.KeepFormFields, options.KeepLinks));
            Picture picture = PdfLetterhead.FullPage(Document, image, width, height);
            if (options.Description is string description)
            {
                picture.Description = string.Format(System.Globalization.CultureInfo.InvariantCulture, description, index + 1);
            }

            PdfLetterhead.Thin(section.Body.AddParagraph()).Inlines.Add(picture);
            Document.Sections.Add(section);
            sections.Add(section);
        }

        if (blank is not null && sections.Count > 0)
        {
            blank.Remove();
        }

        MoveToDocumentEnd();
        return sections;
    }

    /// <summary>Writes a field with <paramref name="code"/> and the result to show until it is updated.</summary>
    public Field InsertField(string code, string result = "")
    {
        ArgumentNullException.ThrowIfNull(code);
        FieldStart start = Put(new FieldStart(Document));
        Run codeRun = new(Document, code.StartsWith(' ') ? code : " " + code + " ");
        Put(codeRun);
        Put(new FieldSeparator(Document));
        if (result.Length > 0)
        {
            Run resultRun = new(Document, result);
            resultRun.Format.Apply(Font);
            Put(resultRun);
        }

        Put(new FieldEnd(Document));
        return start.GetField()!;
    }

    /// <summary>
    /// Writes a table of contents field and builds its entries from the document's headings: one line per heading, linked
    /// to it, with its page number filled in by layout.
    /// </summary>
    /// <param name="switches">The TOC field's switches; the default takes heading levels 1 to 3 with links, as Word's own does.</param>
    public Field InsertTableOfContents(string switches = "\\o \"1-3\" \\h \\z \\u")
    {
        ArgumentNullException.ThrowIfNull(switches);
        Field field = InsertField("TOC " + switches);
        field.Update();
        return field.Start.GetField() ?? field;
    }

    /// <summary>Writes a hyperlink to <paramref name="address"/> showing <paramref name="text"/> in the Hyperlink style.</summary>
    public Hyperlink InsertHyperlink(string text, string address, bool isBookmark = false)
    {
        Hyperlink link = new(Document);
        if (isBookmark)
        {
            link.Anchor = address;
        }
        else
        {
            link.Address = address;
        }

        Run run = link.AddRun(text);
        run.Format.Apply(Font);
        run.Style = (CharacterStyle)Document.Styles.AddBuiltIn(BuiltInStyle.Hyperlink);
        return Put(link);
    }

    /// <summary>Writes the start of bookmark <paramref name="name"/>.</summary>
    public BookmarkStart StartBookmark(string name)
    {
        return Put(new BookmarkStart(Document, name));
    }

    /// <summary>Writes the end of bookmark <paramref name="name"/>.</summary>
    public BookmarkEnd EndBookmark(string name)
    {
        return Put(new BookmarkEnd(Document, name));
    }

    /// <summary>
    /// Writes the start of a range that stays editable for <paramref name="group"/> while the document is protected, with an
    /// id no other editable range in the document has; end it with <see cref="EndEditableRange"/>.
    /// </summary>
    public EditableRangeStart StartEditableRange(EditorGroup group = EditorGroup.Everyone)
    {
        return Put(new EditableRangeStart(Document, NextEditableRangeId(), group));
    }

    /// <summary>Writes the start of a range that stays editable for the person named <paramref name="editor"/>.</summary>
    public EditableRangeStart StartEditableRange(string editor)
    {
        return Put(new EditableRangeStart(Document, NextEditableRangeId(), editor));
    }

    /// <summary>Writes the end of the editable range <paramref name="start"/> began.</summary>
    public EditableRangeEnd EndEditableRange(EditableRangeStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        return Put(new EditableRangeEnd(Document, start.Id));
    }

    /// <summary>Writes a footnote (or endnote) holding <paramref name="text"/>.</summary>
    public Footnote InsertFootnote(string text, NoteKind kind = NoteKind.Footnote)
    {
        Footnote note = new(Document, kind);
        note.AddParagraph(text);
        return Put(note);
    }

    /// <summary>
    /// Starts a table before the cursor's paragraph; <see cref="InsertCell"/> adds cells, <see cref="EndRow"/> ends rows and
    /// <see cref="EndTable"/> returns the cursor to the paragraph. Tables nest when started inside a cell.
    /// </summary>
    public Table StartTable()
    {
        Table table = new(Document);
        switch (Cursor.Parent)
        {
            case BlockContainer container:
                container.Blocks.Insert(Cursor.IndexInParent, table);
                break;
            case ContentControl control:
                control.Blocks.Insert(Cursor.IndexInParent, table);
                break;
            default:
                throw new InvalidOperationException("Tables go where blocks go.");
        }

        tables.Push(new TableState(table, Cursor, before));
        return table;
    }

    /// <summary>Adds a cell to the current row (starting a row when needed) and moves the cursor into its paragraph.</summary>
    public Cell InsertCell()
    {
        TableState state = CurrentTable();
        if (state.Row is null)
        {
            state.Row = state.Table.Rows.Add(new Row(Document));
        }

        Cell cell = state.Row.AddCell();
        Cursor = cell.Paragraphs.First();
        Cursor.Format.Apply(ParagraphFormat);
        before = null;
        return cell;
    }

    /// <summary>Ends the current row; the next cell starts a new one.</summary>
    public Row EndRow()
    {
        TableState state = CurrentTable();
        Row row = state.Row ?? throw new InvalidOperationException("No row is open.");
        state.Row = null;
        return row;
    }

    /// <summary>Ends the table and moves the cursor back to the paragraph after it.</summary>
    public Table EndTable()
    {
        TableState state = CurrentTable();
        tables.Pop();
        Cursor = state.Paragraph;
        before = state.Before;
        return state.Table;
    }

    /// <summary>
    /// Starts a group of blocks before the cursor's paragraph and moves the cursor into it: what is written until
    /// <see cref="EndGroup"/> goes inside, and the group's <see cref="ContentControl.Paging"/> says how it is placed across
    /// pages (kept together, given room, shown entire). Groups nest.
    /// </summary>
    /// <example>
    /// <code>
    /// ContentControl totals = builder.StartGroup();
    /// totals.Paging = new GroupPaging { KeepTogether = true };
    /// builder.Writeln("Subtotal: 1 200");
    /// builder.Write("Total: 1 500");
    /// builder.EndGroup();
    /// </code>
    /// </example>
    public ContentControl StartGroup()
    {
        ContentControl group = new(Document);
        group.Properties.Kind = ContentControlKind.Group;
        switch (Cursor.Parent)
        {
            case BlockContainer container:
                container.Blocks.Insert(Cursor.IndexInParent, group);
                break;
            case ContentControl control:
                control.Blocks.Insert(Cursor.IndexInParent, group);
                break;
            default:
                throw new InvalidOperationException("Groups go where blocks go.");
        }

        groups.Push((group, Cursor, before));
        Cursor = group.AddParagraph();
        Cursor.Format.Apply(ParagraphFormat);
        before = null;
        return group;
    }

    /// <summary>Ends the innermost group and moves the cursor back to the paragraph after it.</summary>
    /// <exception cref="InvalidOperationException">No group is open.</exception>
    public ContentControl EndGroup()
    {
        if (!groups.TryPop(out (ContentControl Group, Paragraph Paragraph, Inline? Before) state))
        {
            throw new InvalidOperationException("No group is open; call StartGroup first.");
        }

        Cursor = state.Paragraph;
        before = state.Before;
        return state.Group;
    }

    /// <summary>
    /// Moves the cursor to the end of the document: the end of its last body paragraph, adding a section when missing. When
    /// the body is empty it gets a paragraph; when it ends with a table or a content control, the paragraph after that is
    /// added when the cursor is first used there.
    /// </summary>
    public void MoveToDocumentEnd()
    {
        Section section = Document.Sections.Count > 0 ? Document.Sections[^1] : Document.AddSection();
        end = section;
        cursorParagraph = section.Body.Blocks.Count > 0 ? section.Body.Blocks[^1] as Paragraph : section.Body.AddParagraph();
        before = null;
    }

    /// <summary>Moves the cursor to the start of the document's first body paragraph.</summary>
    public void MoveToDocumentStart()
    {
        Section section = Document.Sections.Count > 0 ? Document.Sections[0] : Document.AddSection();
        Cursor = section.Body.Paragraphs.FirstOrDefault() ?? section.Body.AddParagraph();
        before = Cursor.Inlines.Count > 0 ? Cursor.Inlines[0] : null;
    }

    /// <summary>Moves the cursor to <paramref name="target"/>: before an inline, or to the end of a paragraph.</summary>
    public void MoveTo(Node target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Document != Document)
        {
            throw new ArgumentException("The node belongs to another document.", nameof(target));
        }

        switch (target)
        {
            case Paragraph p:
                Cursor = p;
                before = null;
                break;
            case Inline inline when inline.Paragraph is { } p:
                Cursor = p;
                before = inline;
                break;
            default:
                throw new ArgumentException("The cursor goes before an inline in a paragraph or to the end of a paragraph.", nameof(target));
        }
    }

    /// <summary>Moves the cursor to the end of the first section's header or footer of <paramref name="kind"/>, adding it when missing.</summary>
    public void MoveToHeaderFooter(HeaderFooterKind kind)
    {
        Section section = (cursorParagraph is null ? end : cursorParagraph.GetAncestor<Section>()) ?? (Document.Sections.Count > 0 ? Document.Sections[0] : Document.AddSection());
        HeaderFooter story = section.HeadersFooters.GetOrAdd(kind);
        Cursor = story.Paragraphs.LastOrDefault() ?? story.AddParagraph();
        before = null;
    }

    /// <summary>
    /// Moves the cursor to the end of the current section's margin box at <paramref name="position"/>, adding it when missing.
    /// </summary>
    /// <param name="position">Where the box sits.</param>
    /// <param name="firstPage">Whether the box is only for the section's first page.</param>
    public void MoveToMarginBox(MarginBoxPosition position, bool firstPage = false)
    {
        Section section = (cursorParagraph is null ? end : cursorParagraph.GetAncestor<Section>()) ?? (Document.Sections.Count > 0 ? Document.Sections[0] : Document.AddSection());
        MarginBox box = section.MarginBoxes.GetOrAdd(position, firstPage);
        if (box.Paragraphs.LastOrDefault() is { } last)
        {
            Cursor = last;
        }
        else
        {
            // A new box starts with the alignment CSS gives its position.
            Cursor = box.AddParagraph();
            Cursor.Format.Alignment = MarginBox.DefaultAlignment(position);
        }

        before = null;
    }

    /// <summary>Moves the cursor to the end of bookmark <paramref name="name"/> (or its start when it has no end).</summary>
    /// <returns>False when there is no such bookmark.</returns>
    public bool MoveToBookmark(string name)
    {
        if (Document.GetBookmark(name) is not { } bookmark)
        {
            return false;
        }

        Inline mark = (Inline?)bookmark.End ?? bookmark.Start;
        MoveTo(mark);
        return true;
    }

    private T Put<T>(T inline)
        where T : Inline
    {
        if (before is null)
        {
            Cursor.Inlines.Add(inline);
        }
        else
        {
            switch (before.Parent)
            {
                case Paragraph p:
                    p.Inlines.Insert(before.IndexInParent, inline);
                    break;
                case CompositeInline composite:
                    composite.Inlines.Insert(before.IndexInParent, inline);
                    break;
            }
        }

        return inline;
    }

    /// <summary>
    /// The paragraph's inline that starts what follows the cursor before <paramref name="inline"/>: a hyperlink around it
    /// is cut in two there, so what stands before the cursor in it stays; other inlines around it move whole.
    /// </summary>
    private Inline SplitAt(Inline inline)
    {
        Inline top = inline;
        while (top.Parent is Inline outer && outer != (Node)Cursor)
        {
            if (outer is Hyperlink link && top.IndexInParent > 0)
            {
                Hyperlink tail = (Hyperlink)link.Clone(deep: false);
                int at = top.IndexInParent;
                while (link.Inlines.Count > at)
                {
                    Inline moved = link.Inlines[at];
                    link.Inlines.RemoveAt(at);
                    tail.Inlines.Add(moved);
                }

                FieldUpdater.Insert(link, tail);
                top = tail;
            }
            else
            {
                top = outer;
            }
        }

        return top;
    }

    private static void InsertBlockAfter(Paragraph paragraph, Paragraph next)
    {
        switch (paragraph.Parent)
        {
            case BlockContainer container:
                container.Blocks.Insert(paragraph.IndexInParent + 1, next);
                break;
            case ContentControl control:
                control.Blocks.Insert(paragraph.IndexInParent + 1, next);
                break;
            default:
                throw new InvalidOperationException("The cursor's paragraph is not in the tree.");
        }
    }

    private TableState CurrentTable()
    {
        return tables.Count > 0 ? tables.Peek() : throw new InvalidOperationException("No table is open; call StartTable first.");
    }

    private sealed class TableState(Table table, Paragraph paragraph, Inline? before)
    {
        public Table Table { get; } = table;

        public Paragraph Paragraph { get; } = paragraph;

        public Inline? Before { get; } = before;

        public Row? Row { get; set; }
    }

    private int NextEditableRangeId()
    {
        int id = 1;
        foreach (EditableRangeStart range in Document.Descendants<EditableRangeStart>())
        {
            id = Math.Max(id, range.Id + 1);
        }

        return id;
    }
}
