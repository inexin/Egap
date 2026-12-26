namespace Egap.Documents;

/// <summary>
/// A flow document: a list of sections, each with its page setup, body and headers and footers, holding paragraphs, tables
/// and the rest of the model (Phase 6 design Q3). The root of the tree; every other node belongs to exactly one document.
/// </summary>
public sealed partial class Document : Node
{
    /// <summary>
    /// A new document with no sections, Word's Office theme and Word 2013+'s defaults: Normal, Default Paragraph Font and
    /// Normal Table styles, an 11 pt body font from the theme, 8 pt after paragraphs and 1.08 line spacing.
    /// </summary>
    public Document()
        : this(blank: false)
    {
    }

    /// <summary>A document with no styles and no defaults when <paramref name="blank"/>, for readers that fill in their own.</summary>
    internal Document(bool blank)
        : base(null)
    {
        Sections = new ChildCollection<Section>(this);
        Styles = new StyleCollection(this);
        Theme = new Theme(this);
        Lists = new ListCollection(this);
        Properties = new DocumentProperties(this);
        Variables = new DocumentVariableCollection(this);
        Settings = new DocumentSettings(this);
        Protection = new DocumentProtection(this);
        Revisions = new TrackedChangeCollection(this);
        if (!blank)
        {
            BuiltInStyles.InitializeNewDocument(Styles);
        }

        Version = 0;
        FormattingVersion = 0;
    }

    /// <summary>The sections in order.</summary>
    public NodeCollection<Section> Sections { get; }

    /// <summary>The document's styles and the defaults they build on.</summary>
    public StyleCollection Styles { get; }

    /// <summary>The theme colours and fonts that styles and runs may name.</summary>
    public Theme Theme { get; }

    /// <summary>The lists and list definitions paragraphs number with.</summary>
    public ListCollection Lists { get; }

    /// <summary>Title, author, dates and custom properties.</summary>
    public DocumentProperties Properties { get; }

    /// <summary>The document variables by name, which DOCVARIABLE fields show (Word's document variables).</summary>
    public DocumentVariableCollection Variables { get; }

    /// <summary>Document-wide settings: default tab stop, odd and even headers, note numbering, compatibility mode.</summary>
    public DocumentSettings Settings { get; }

    /// <summary>The editing restriction and its password hash; editors enforce it, Egap keeps it.</summary>
    public DocumentProtection Protection { get; }

    /// <summary>The font table's hints by font name: the alternative name and the kind Word substitutes a missing font by.</summary>
    internal Dictionary<string, (string? AltName, string? Kind)> FontHints { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The document's math properties (DOCX <c>m:mathPr</c>, RTF <c>\mmathPr</c>); the defaults when the file has none.</summary>
    internal OfficeMath.MathSettings MathSettings { get; set; } = OfficeMath.MathSettings.Default;

    /// <summary>Fonts the file carries for its text, read from a DOCX's font table and written back with it.</summary>
    public IList<EmbeddedFont> EmbeddedFonts { get; } = new List<EmbeddedFont>();

    /// <summary>
    /// Files the document carries along: a PDF export embeds them as file attachments (ISO 32000-2, 7.11.4), as associated
    /// files in PDF/A-3 and PDF/A-4f; the other formats leave them out.
    /// </summary>
    public IList<DocumentAttachment> Attachments { get; } = new List<DocumentAttachment>();

    /// <summary>
    /// The document's own outline, as a file gives it (XSL-FO's bookmark tree), which a PDF export writes instead of one built
    /// from the headings; null when the file has none.
    /// </summary>
    internal IReadOnlyList<XslFo.OutlineEntry>? Outline { get; set; }

    /// <summary>
    /// The paragraphs that start XSL-FO markers, with their markers (see <see cref="Paragraph.PageMarkers"/>): kept here,
    /// not on each paragraph, as few documents have any; null for none.
    /// </summary>
    internal Dictionary<Paragraph, List<(string Class, string Text, int Table)>>? PageMarkers { get; set; }

    /// <summary>
    /// The paragraphs whose top or bottom border (with its space) is drawn at a page or column break inside them too, and
    /// whose space before stays at the top of a page, as XSL-FO's conditionality="retain" asks; Word leaves a split
    /// paragraph's box open there. Null for none.
    /// </summary>
    internal Dictionary<Paragraph, (bool Top, bool Bottom, bool Space)>? RetainedBorders { get; set; }

    /// <summary>
    /// Whether a paragraph's space before is left out at the top of a page or column, as XSL-FO's default
    /// space-before.conditionality="discard" asks, except where <see cref="RetainedBorders"/> keeps it; Word keeps it.
    /// </summary>
    internal bool DiscardsSpaceAtBreaks { get; set; }

    /// <summary>
    /// The paragraphs whose dot leaders repeat text of their own instead (XSL-FO's leader-pattern="use-content"), with that
    /// text; null for none.
    /// </summary>
    internal Dictionary<Paragraph, string>? LeaderContents { get; set; }

    /// <summary>
    /// The paragraphs and tables a tagged PDF export tags as another standard structure type than its own choice (XSL-FO's
    /// role property), with that type's name; null for none.
    /// </summary>
    internal Dictionary<Node, string>? StructureRoles { get; set; }

    /// <summary>Whether all revisions were accepted, so that DOCX is written without the tracked changes it does not list.</summary>
    internal bool UnlistedChangesAccepted { get; set; }

    /// <summary>
    /// Whether lines take a font's height from its typographic ascender and descender (OS/2), as XSL-FO formatters do with
    /// a font's ascender and descender, rather than from the line metrics Word and browsers use: set by the XSL-FO reader.
    /// </summary>
    internal bool TypographicLineMetrics { get; set; }

    /// <summary>
    /// Paragraphs whose justified spaces shrink by their own share of a space rather than Word's quarter, when
    /// <see cref="WordCompatibility.ShrinkJustifiedSpaces"/> is on: XSL-FO's word-spacing.minimum.
    /// </summary>
    internal Dictionary<Paragraph, float>? SpaceShrinks { get; set; }

    /// <summary>The paragraphs XSL-FO's change bars mark, with the bars beside them; null for none.</summary>
    internal Dictionary<Paragraph, List<Layout.ChangeBar>>? ChangeBars { get; set; }

    /// <summary>
    /// The paragraphs that start below the floats beside them (XSL-FO's clear), with the sides they clear: 1 the left,
    /// 2 the right, 3 both; null for none.
    /// </summary>
    internal Dictionary<Paragraph, int>? Clears { get; set; }

    /// <summary>The tracked changes, to accept or reject (Phase 6 design Q8).</summary>
    public TrackedChangeCollection Revisions { get; }

    private Layout.LayoutOptions? defaultLayoutOptions;
    private DocumentColor? pageColor;

    /// <summary>
    /// The colour of every page (Word's Design &gt; Page Color), drawn under everything else in PDF exports and page images,
    /// or null for white pages. A theme colour follows the document's <see cref="Theme"/>, with its tint or shade. Setting it
    /// replaces a fill effect (a gradient, texture, pattern or picture) the document was read with.
    /// </summary>
    /// <remarks>
    /// DOCX keeps it as the document background, ODT as each page layout's background colour, RTF as the background shape
    /// and HTML exports as the body's background colour. <see cref="Layout.LayoutOptions.DrawPageColor"/> and
    /// <see cref="Pdf.PdfExportOptions.DrawPageColor"/> leave pages white when false.
    /// </remarks>
    public DocumentColor? PageColor
    {
        get => pageColor;
        set
        {
            DocumentColor? color = value is { Kind: DocumentColorKind.Auto } ? null : value;
            if (color == pageColor && PageFill is null)
            {
                return;
            }

            pageColor = color;
            PageFill = null;
            NotifyChanged(this, DocumentChangeKind.PropertyChanged, this, property: nameof(PageColor));
        }
    }

    /// <summary>
    /// The fill effect a file gave its pages beyond their colour (a DOCX background's gradient, texture, pattern or
    /// picture), as a DrawingML fill; null for none. Readers set it after <see cref="PageColor"/>, which clears it.
    /// </summary>
    internal DrawingML.PageFill? PageFill { get; set; }

    /// <summary>The file the document was loaded from or last saved to, for FILENAME fields; null when not known.</summary>
    public string? FileName
    {
        get => fileName;
        set => SetProperty(ref fileName, value);
    }

    /// <summary>
    /// Lays the document out into pages (Phase 6 design Q11 and Q13): an immutable snapshot linked to this document's nodes;
    /// an edit needs a new layout. Paragraphs that did not change since the last layout are reused.
    /// </summary>
    public Layout.DocumentLayout Layout(Layout.LayoutOptions? options = null) => Layout(options, CancellationToken.None);

    /// <summary>
    /// Lays the document out into pages, as <see cref="Layout(Layout.LayoutOptions?)"/> does, checking
    /// <paramref name="cancellationToken"/> before each paragraph.
    /// </summary>
    /// <param name="options">How to lay out; <see cref="DefaultLayoutOptions"/> when null.</param>
    /// <param name="cancellationToken">Cancels the layout.</param>
    /// <returns>The pages.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Layout.DocumentLayout Layout(Layout.LayoutOptions? options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= DefaultLayoutOptions;
        if (options?.RevisionView == RevisionView.Original && HasRevisions())
        {
            // The original is the document with every change rejected: a copy, so this document keeps its changes.
            Document original = Clone();
            original.Revisions.RejectAll();
            return new Layout.Paginator(original, options, cancellationToken).Run();
        }

        return new Layout.Paginator(this, options, cancellationToken).Run();
    }

    /// <summary>Whether the document has at least one tracked change, found without counting them all.</summary>
    private bool HasRevisions()
    {
        using IEnumerator<TrackedChange> changes = Revisions.GetEnumerator();
        return changes.MoveNext();
    }

    /// <summary>
    /// The layout options used when a layout or an export is asked for without any, or null for the defaults. A report built
    /// with <see cref="Reports.Report.Create"/> keeps strict layout with portable fonts here.
    /// </summary>
    public Layout.LayoutOptions? DefaultLayoutOptions
    {
        get => defaultLayoutOptions;
        set => SetProperty(ref defaultLayoutOptions, value);
    }

    /// <summary>
    /// Recomputes the fields Egap understands: DATE, TIME and the other date fields, the document property fields,
    /// FILENAME, REF, NOTEREF, SEQ, STYLEREF, HYPERLINK, IF, formulas (<see cref="FieldKind.Formula"/>, with table cell
    /// references), TOC and INDEX, nested fields before the field holding them, as Word updates them. An INDEX field lays
    /// the document out to find its entries' pages; without one nothing is laid out. Page fields are filled by layout;
    /// locked fields and others keep their stored result.
    /// </summary>
    /// <param name="now">The time DATE and TIME show; the current time when null.</param>
    /// <returns>How many fields were updated.</returns>
    public int UpdateFields(DateTimeOffset? now = null)
    {
        return FieldUpdater.Update(this, now ?? DateTimeOffset.Now);
    }

    /// <summary>
    /// Recomputes the fields as <see cref="UpdateFields(DateTimeOffset?)"/> does, with <paramref name="options"/>: the time
    /// DATE and TIME show, and the resolver INCLUDETEXT fields get their documents from. INCLUDETEXT fields read no file
    /// unless <see cref="FieldUpdateOptions.IncludeResolver"/> is set; without it they keep their results.
    /// </summary>
    /// <returns>How many fields got a new result.</returns>
    public int UpdateFields(FieldUpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return FieldUpdater.Update(this, options);
    }

    /// <summary>
    /// Counts changes to styles, document defaults and the theme, which change the effective formatting of many paragraphs
    /// at once; each one also counts in <see cref="Version"/>.
    /// </summary>
    public long FormattingVersion { get; private set; }

    /// <summary>The resolved run and paragraph formats made for this document, by content (see <see cref="FormatResolver.Interned"/>).</summary>
    internal FormatResolver.Interned ResolvedFormats { get; } = new();

    /// <summary>
    /// The kind of file <see cref="Load(string)"/> (or another <c>Document.Load</c> overload) read this document from;
    /// <see cref="DocumentFormatKind.Unknown"/> for a document built in code or read with a format's own <c>Load</c>. A copy
    /// keeps it. <see cref="Comparing.DocumentCompare"/> uses it to leave formatting out when two inputs come from different
    /// formats.
    /// </summary>
    public DocumentFormatKind SourceFormat { get; internal set; }

    /// <summary>
    /// Counts the changes made to this document: every change, through any public member, adds one and stamps the paragraph
    /// and story it touched with the new value (<see cref="Paragraph.Version"/>, <see cref="Story.Version"/>).
    /// </summary>
    public long Version { get; private set; }

    /// <summary>
    /// As <see cref="Version"/>, but left alone by changes to nodes out of the tree: what numbering kept from a walk of the
    /// document is good for.
    /// </summary>
    internal long TreeVersion { get; private set; }

    /// <summary>Above zero while a node is being copied: filling the copy is not a change.</summary>
    internal int Copying { get; set; }

    /// <summary>
    /// Raised after every change to the document or any of its nodes, in or out of the tree, on the thread that made it. All
    /// changes go through one path, so nothing changes without it.
    /// </summary>
    public event EventHandler<DocumentChangedEventArgs>? Changed;

    private int nextCommentId;
    private string? fileName;

    internal override int ChildCount => Sections.Count;

    /// <summary>Adds a new, empty section at the end.</summary>
    public Section AddSection()
    {
        return Sections.AddTrusted(new Section(this));
    }

    /// <summary>
    /// A copy of <paramref name="node"/> (from any document) that belongs to this one, not yet in the tree. A deep import
    /// includes everything the node holds. The styles and lists the copy uses come along with it from Build Plan tasks 3 and 4.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="node"/> is a document; use <see cref="Clone"/>.</exception>
    public Node Import(Node node, bool deep = true)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is Document)
        {
            throw new ArgumentException("A document cannot be imported into another; clone it instead.", nameof(node));
        }

        return node.CloneInto(new CloneContext(this), deep);
    }

    /// <summary>Imports <paramref name="node"/> as <see cref="Import(Node, bool)"/> does, typed.</summary>
    public T Import<T>(T node, bool deep = true)
        where T : Node
    {
        return (T)Import((Node)node, deep);
    }

    /// <summary>A copy of the whole document (or, shallow, an empty document).</summary>
    public override Document Clone(bool deep = true)
    {
        Document copy = new(blank: true);
        CloneContext context = new(copy, wholeDocument: true);
        copy.Lists.CopyFrom(Lists, context);
        copy.Styles.CopyFrom(Styles, context);
        copy.Lists.LinkStyles(Lists, context);
        copy.Theme.CopyFrom(Theme);
        copy.Properties.CopyFrom(Properties);
        copy.Variables.CopyFrom(Variables);
        copy.Settings.CopyFrom(Settings);
        copy.Protection.CopyFrom(Protection);
        foreach ((string name, (string? AltName, string? Kind) hint) in FontHints)
        {
            copy.FontHints[name] = hint;
        }

        copy.MathSettings = MathSettings;
        copy.Outline = Outline;
        copy.DiscardsSpaceAtBreaks = DiscardsSpaceAtBreaks;
        copy.TypographicLineMetrics = TypographicLineMetrics;
        copy.UnlistedChangesAccepted = UnlistedChangesAccepted;
        copy.defaultLayoutOptions = defaultLayoutOptions;
        copy.pageColor = pageColor;
        copy.PageFill = PageFill;

        // The copy counts on from this document's versions: format extensions carried over remember the versions their nodes
        // had when read, and an edit of the copy must never land on one of those numbers by chance.
        copy.Version = Version;
        copy.TreeVersion = TreeVersion;
        copy.FormattingVersion = FormattingVersion;

        copy.fileName = fileName;
        copy.SourceFormat = SourceFormat;
        copy.CopyExtensionsFrom(this);
        foreach (EmbeddedFont font in EmbeddedFonts)
        {
            copy.EmbeddedFonts.Add(font);
        }

        foreach (DocumentAttachment attachment in Attachments)
        {
            copy.Attachments.Add(attachment);
        }
        if (deep)
        {
            foreach (Section section in Sections)
            {
                copy.Sections.AddTrusted((Section)section.CloneInto(context, deep: true, finish: false));
            }

            context.Finish();
        }

        return copy;
    }

    /// <summary>
    /// A copy to set conversion options on and export: <see cref="Clone"/>, with what a reader noted for layout and export
    /// (roles, markers, the outline, layout defaults) carried to the copy's nodes.
    /// </summary>
    internal Document CloneForExport()
    {
        Document copy = Clone();
        copy.DefaultLayoutOptions = DefaultLayoutOptions;
        copy.Outline = Outline;
        copy.TypographicLineMetrics = TypographicLineMetrics;
        if (PageMarkers is null && RetainedBorders is null && LeaderContents is null && StructureRoles is null && SpaceShrinks is null
            && ChangeBars is null && Clears is null)
        {
            return copy;
        }

        // A deep copy has its nodes in the same order.
        Dictionary<Node, Node> copies = new(ReferenceEqualityComparer.Instance);
        foreach ((Node from, Node to) in Descendants().Zip(copy.Descendants()))
        {
            copies[from] = to;
        }

        Dictionary<TKey, TValue>? Carried<TKey, TValue>(Dictionary<TKey, TValue>? noted)
            where TKey : Node
        {
            if (noted is null)
            {
                return null;
            }

            Dictionary<TKey, TValue> carried = new(ReferenceEqualityComparer.Instance);
            foreach ((TKey node, TValue value) in noted)
            {
                if (copies.TryGetValue(node, out Node? to))
                {
                    carried[(TKey)to] = value;
                }
            }

            return carried;
        }

        copy.PageMarkers = Carried(PageMarkers);
        copy.RetainedBorders = Carried(RetainedBorders);
        copy.LeaderContents = Carried(LeaderContents);
        copy.StructureRoles = Carried(StructureRoles);
        copy.SpaceShrinks = Carried(SpaceShrinks);
        copy.ChangeBars = Carried(ChangeBars);
        copy.Clears = Carried(Clears);
        return copy;
    }

    internal override Node GetChild(int index)
    {
        return Sections[index];
    }

    /// <summary>
    /// The document whose throwaway nodes this thread is building, to resolve their formats: their changes are not counted.
    /// </summary>
    [ThreadStatic]
    internal static Document? Scratching;

    /// <summary>
    /// The one path every change takes: counts it, stamps the nearest paragraph and story, and raises <see cref="Changed"/>.
    /// <paramref name="where"/> is the node the change is inside (the parent for an insertion or removal, the node itself
    /// otherwise).
    /// </summary>
    internal void NotifyChanged(Node node, DocumentChangeKind kind, Node? where, int index = -1, string? property = null)
    {
        Node? at0 = where ?? node;
        while (at0 is not null && at0 != this)
        {
            at0 = at0.Parent;
        }

        // A node out of the tree (built but not inserted yet, or taken out) is stamped all the same, so that what was kept
        // for it (markup read with it, resolved formats, layout) is not used once it is back.
        bool inTree = at0 is not null;
        if (!inTree && (Copying > 0 || Scratching == this))
        {
            return;
        }

        long version = ++Version;
        if (inTree)
        {
            TreeVersion++;
        }

        // The paragraph a change is in, through hyperlinks and content controls but not out of a story (a text box or note).
        Node? at = where;
        while (at is not null and not Paragraph and not Story)
        {
            at = at.Parent;
        }

        if (at is Paragraph paragraph)
        {
            paragraph.Version = version;
        }

        if (where switch { Table t => t, Row r => r.Table, Cell c => c.Row?.Table, _ => null } is { } table)
        {
            table.Stamp = version;
        }

        if (where?.OwnerStory is { } story)
        {
            story.Version = version;
        }

        Changed?.Invoke(this, new DocumentChangedEventArgs(node, kind, !inTree ? null : kind is DocumentChangeKind.NodeInserted or DocumentChangeKind.NodeRemoved ? where : node.Parent, index, property, version));
    }

    private protected override VisitorAction VisitStart(DocumentVisitor visitor)
    {
        return visitor.VisitDocumentStart(this);
    }

    private protected override VisitorAction VisitEnd(DocumentVisitor visitor)
    {
        return visitor.VisitDocumentEnd(this);
    }

    /// <summary>The next unused comment id.</summary>
    internal int NextCommentId()
    {
        return nextCommentId++;
    }

    /// <summary>Makes sure new comment ids come after <paramref name="id"/>, for readers and whole-document copies.</summary>
    internal void ReserveCommentId(int id)
    {
        nextCommentId = Math.Max(nextCommentId, id + 1);
    }

    /// <summary>The comment with <paramref name="id"/>, or null.</summary>
    internal Comment? FindComment(int id)
    {
        foreach (Comment comment in Descendants<Comment>())
        {
            if (comment.Id == id)
            {
                return comment;
            }
        }

        return null;
    }

    /// <summary>Every bookmark, in document order, each start paired with the next end of the same name in its story.</summary>
    public IEnumerable<Bookmark> GetBookmarks()
    {
        Dictionary<(Story?, string), BookmarkEnd> ends = [];
        List<BookmarkStart> starts = [];
        foreach (Node node in Descendants())
        {
            switch (node)
            {
                case BookmarkStart start:
                    starts.Add(start);
                    break;
                case BookmarkEnd end:
                    ends.TryAdd((end.OwnerStory, end.Name), end);
                    break;
            }
        }

        return starts.Select(s => new Bookmark(s, ends.GetValueOrDefault((s.OwnerStory, s.Name))));
    }

    /// <summary>The bookmark named <paramref name="name"/> (Word compares bookmark names without case), or null.</summary>
    public Bookmark? GetBookmark(string name)
    {
        return GetBookmarks().FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every field in document order, nested ones after the field holding them; fields with no end, or with more than 64
    /// levels of fields inside them, are left out.
    /// </summary>
    public IEnumerable<Field> GetFields()
    {
        return Descendants<FieldStart>().Select(s => s.GetField()).OfType<Field>();
    }

    /// <summary>
    /// The path for changes to styles, document defaults and the theme: counts them in both versions and raises
    /// <see cref="Changed"/> with the document as the node and <paramref name="property"/> saying what changed.
    /// </summary>
    internal void NotifyFormattingChanged(string property)
    {
        FormattingVersion++;
        TreeVersion++;
        long version = ++Version;
        Changed?.Invoke(this, new DocumentChangedEventArgs(this, DocumentChangeKind.FormattingChanged, null, -1, property, version));
    }

    private protected override Node CloneShallow(CloneContext context)
    {
        // Clone is overridden and Import refuses documents, so nothing reaches this.
        throw new InvalidOperationException("A document is copied with Document.Clone.");
    }
}
