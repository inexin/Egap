namespace Egap.Documents;

/// <summary>
/// A part of a document with its own page setup (Build Plan task 3), a body and up to three headers and three footers
/// (first page, odd or every page, even pages).
/// </summary>
public sealed class Section : Node
{
    /// <summary>A section of <paramref name="document"/> with an empty body, not yet in the tree.</summary>
    public Section(Document document)
        : base(document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Body = new Body(document);
        Body.Attach(this, null, 0);
        HeadersFooters = new HeaderFooterCollection(this);
        MarginBoxes = new MarginBoxCollection(this);
        PageSetup = Own(new PageSetup());
    }

    /// <summary>
    /// The scope MARKER fields retrieve page markers in when they look back past the page (XSL-FO's page sequence): the
    /// sections with the same number, 0 for the document.
    /// </summary>
    internal int MarkerScope { get; set; }

    /// <summary>
    /// What separates footnotes from the text on the section's pages (XSL-FO's xsl-footnote-separator): null for Word's
    /// line, a third of the body's width; else this story's content, nothing when it is empty.
    /// </summary>
    internal NoteStory? NoteSeparator { get; set; }

    /// <summary>
    /// How far the section's pages are turned anticlockwise for showing, in degrees (XSL-FO's reference-orientation on a page
    /// master): 0, 90, 180 or 270. The layout fills the page as <see cref="PageSetup"/> gives it; at 90 and 270 that is the
    /// shown page on its side, and the page is shown turned.
    /// </summary>
    internal int PageTurn { get; set; }

    /// <summary>The section's paper, margins, columns and page numbering; unset values are Word's (US Letter, 1 inch margins).</summary>
    public PageSetup PageSetup { get; }

    /// <summary>The main text of the section. Always there; it cannot be removed or replaced.</summary>
    public Body Body { get; }

    /// <summary>The section's headers and footers, at most one of each <see cref="HeaderFooterKind"/>.</summary>
    public HeaderFooterCollection HeadersFooters { get; }

    /// <summary>The section's margin boxes: content placed in the page margins, as CSS's @page margin boxes.</summary>
    public MarginBoxCollection MarginBoxes { get; }

    /// <summary>
    /// Puts a letterhead behind the text of the section's pages: a picture the size of the page in its headers, anchored to the
    /// page's top left. With a picture for the pages after the first, the section gets a different first page; its first-page
    /// header and footer start as copies of the others when it had none. What the headers hold stays, in front of the letterhead.
    /// Set the page size first: the picture takes the size the page has now.
    /// </summary>
    /// <example>
    /// <code>
    /// document.Sections[0].SetLetterhead(PdfLetterhead.FromFile("letterhead.pdf"));
    /// </code>
    /// </example>
    /// <param name="letterhead">The letterhead.</param>
    /// <exception cref="ArgumentNullException"><paramref name="letterhead"/> is null.</exception>
    public void SetLetterhead(PdfLetterhead letterhead)
    {
        ArgumentNullException.ThrowIfNull(letterhead);
        letterhead.Apply(this);
    }

    internal override int ChildCount => 1 + HeadersFooters.Count + MarginBoxes.Count;

    /// <inheritdoc/>
    public override Section Clone(bool deep = true)
    {
        return (Section)base.Clone(deep);
    }

    internal override Node GetChild(int index)
    {
        if (index == 0)
        {
            return Body;
        }

        return index <= HeadersFooters.Count ? HeadersFooters[index - 1] : MarginBoxes[index - 1 - HeadersFooters.Count];
    }

    private protected override VisitorAction VisitStart(DocumentVisitor visitor)
    {
        return visitor.VisitSectionStart(this);
    }

    private protected override VisitorAction VisitEnd(DocumentVisitor visitor)
    {
        return visitor.VisitSectionEnd(this);
    }

    private protected override string FormatPropertyPrefix(FormatBase format)
    {
        return "PageSetup.";
    }

    internal NoteRules? FootnoteRules { get; set; }

    internal NoteRules? EndnoteRules { get; set; }

    private protected override Node CloneShallow(CloneContext context)
    {
        Section copy = new(context.Target) { MarkerScope = MarkerScope, PageTurn = PageTurn, NoteSeparator = NoteSeparator is null ? null : (NoteStory)NoteSeparator.CloneInto(context, deep: true) };
        copy.PageSetup.CopyRaw(PageSetup);
        copy.FootnoteRules = FootnoteRules;
        copy.EndnoteRules = EndnoteRules;
        return copy;
    }

    private protected override void CloneChildren(Node copy, CloneContext context, Stack<(Node Source, Node Copy)> pending)
    {
        Section section = (Section)copy;
        pending.Push((Body, section.Body));
        foreach (HeaderFooter story in HeadersFooters)
        {
            section.HeadersFooters.AddTrusted(CloneChild(story, context, pending));
        }

        foreach (MarginBox box in MarginBoxes)
        {
            section.MarginBoxes.AddTrusted(CloneChild(box, context, pending));
        }
    }
}

/// <summary>Which pages a header or footer is for.</summary>
public enum HeaderFooterKind
{
    /// <summary>The header on every page, or on odd pages when the document has different odd and even headers.</summary>
    HeaderPrimary,

    /// <summary>The header on the section's first page, when the section has a different first page.</summary>
    HeaderFirst,

    /// <summary>The header on even pages, when the document has different odd and even headers.</summary>
    HeaderEven,

    /// <summary>The footer on every page, or on odd pages when the document has different odd and even footers.</summary>
    FooterPrimary,

    /// <summary>The footer on the section's first page, when the section has a different first page.</summary>
    FooterFirst,

    /// <summary>The footer on even pages, when the document has different odd and even footers.</summary>
    FooterEven,

    /// <summary>
    /// The header on the section's last page, over the others (XSL-FO's page-position="last"); unlike the others, a section
    /// does not take the one of the section before it. Word has none: DOCX, DOC, RTF and ODT files leave it out.
    /// </summary>
    HeaderLast,

    /// <summary>The footer on the section's last page, over the others. Word has none: DOCX, DOC, RTF and ODT files leave it out.</summary>
    FooterLast,

    /// <summary>
    /// The header on blank pages the layout adds (for a section that starts on an odd or even page, or a forced page count),
    /// over the others (XSL-FO's blank-or-not-blank="blank"). Word has none: DOCX, DOC, RTF and ODT files leave it out.
    /// </summary>
    HeaderBlank,

    /// <summary>The footer on blank pages the layout adds, over the others. Word has none: DOCX, DOC, RTF and ODT files leave it out.</summary>
    FooterBlank,
}

/// <summary>A section's headers and footers: at most one of each kind.</summary>
public sealed class HeaderFooterCollection : NodeCollection<HeaderFooter>
{
    internal HeaderFooterCollection(Section owner)
        : base(owner)
    {
    }

    /// <summary>The header or footer of <paramref name="kind"/>, or null when the section has none.</summary>
    public HeaderFooter? this[HeaderFooterKind kind]
    {
        get
        {
            foreach (HeaderFooter story in this)
            {
                if (story.Kind == kind)
                {
                    return story;
                }
            }

            return null;
        }
    }

    /// <summary>The header or footer of <paramref name="kind"/>, added empty when the section has none.</summary>
    public HeaderFooter GetOrAdd(HeaderFooterKind kind)
    {
        return this[kind] ?? AddTrusted(new HeaderFooter(Owner.Document, kind));
    }

    private protected override void Validate(HeaderFooter node)
    {
        if (this[node.Kind] is not null)
        {
            throw new ArgumentException($"The section already has a {node.Kind} header or footer.", nameof(node));
        }
    }
}
