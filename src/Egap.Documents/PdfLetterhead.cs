namespace Egap.Documents;

/// <summary>
/// A letterhead: a picture as big as the page, behind the text of every page of a section (see
/// <see cref="Section.SetLetterhead"/>). Usually a page of a PDF file, which a PDF export places with its text and vectors;
/// any picture works.
/// </summary>
/// <param name="FirstPage">The picture on the section's first page, and on every page when <paramref name="OtherPages"/> is null.</param>
/// <param name="OtherPages">The picture on the pages after the first; null for <paramref name="FirstPage"/> on every page.</param>
public sealed record PdfLetterhead(ImageData FirstPage, ImageData? OtherPages = null)
{
    /// <summary>A letterhead from pages of a PDF file: one for the first page, and another for the pages after it if given.</summary>
    /// <example>
    /// <code>
    /// byte[] paper = File.ReadAllBytes("letterhead.pdf");
    /// document.Sections[0].SetLetterhead(PdfLetterhead.From(paper, firstPage: 1, otherPages: 2));
    /// </code>
    /// </example>
    /// <param name="pdf">The PDF file's bytes.</param>
    /// <param name="firstPage">The page for the first page, counted from 1.</param>
    /// <param name="otherPages">The page for the pages after the first, counted from 1; null for <paramref name="firstPage"/> on every page.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file has no such page.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public static PdfLetterhead From(ReadOnlyMemory<byte> pdf, int firstPage = 1, int? otherPages = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(firstPage, 1);
        int count = Layout.PictureDrawers.PdfPageCount(pdf);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstPage, count);
        if (otherPages is int others)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(others, 1, nameof(otherPages));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(others, count, nameof(otherPages));
        }

        return new PdfLetterhead(Page(pdf, firstPage), otherPages is int other ? Page(pdf, other) : null);
    }

    /// <summary>A letterhead from pages of the PDF file at <paramref name="path"/>, as <see cref="From"/> makes it.</summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="firstPage">The page for the first page, counted from 1.</param>
    /// <param name="otherPages">The page for the pages after the first, counted from 1; null for <paramref name="firstPage"/> on every page.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file has no such page.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public static PdfLetterhead FromFile(string path, int firstPage = 1, int? otherPages = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return From(File.ReadAllBytes(path), firstPage, otherPages);
    }

    /// <summary>
    /// A letterhead from two PDF files: page 1 of <paramref name="firstPage"/> on the first page, and page 1 of
    /// <paramref name="otherPages"/> on the pages after it.
    /// </summary>
    /// <param name="firstPage">The PDF file for the first page.</param>
    /// <param name="otherPages">The PDF file for the pages after the first.</param>
    /// <exception cref="InvalidDataException">A file cannot be read as a PDF.</exception>
    public static PdfLetterhead FromFiles(string firstPage, string otherPages)
    {
        ArgumentNullException.ThrowIfNull(firstPage);
        ArgumentNullException.ThrowIfNull(otherPages);
        PdfLetterhead first = FromFile(firstPage), others = FromFile(otherPages);
        return new PdfLetterhead(first.FirstPage, others.FirstPage);
    }

    private static ImageData Page(ReadOnlyMemory<byte> pdf, int page) =>
        new(pdf, Layout.PictureDrawers.PdfContentType(page - 1, Egap.Pdf.PdfPageBox.CropBox, fields: false, links: true));

    /// <summary>A picture the size of the page, at its top left, behind the text and keeping no space around it.</summary>
    internal static Picture FullPage(Document document, ImageData image, double width, double height) => new(document, image, width, height)
    {
        Floating = new FloatingPlacement
        {
            HorizontalAnchor = HorizontalAnchor.Page,
            VerticalAnchor = VerticalAnchor.Page,
            Wrap = WrapMode.BehindText,
            DistanceLeft = 0,
            DistanceRight = 0,
            LayoutInCell = false,
            Locked = true,
        },
    };

    /// <summary>
    /// Puts the letterhead in <paramref name="section"/>'s headers, behind what they hold. A header the section shows from a
    /// section before it becomes its own copy first, so its text stays; a letterhead already there is replaced.
    /// </summary>
    internal void Apply(Section section)
    {
        double width = Layout.Geometry.WidthOf(section), height = Layout.Geometry.HeightOf(section);
        Document document = section.Document;
        bool differentFirst = section.PageSetup.DifferentFirstPage == true;
        if (OtherPages is not null && !differentFirst)
        {
            // The first page gets its own header and footer now: start them as copies of the others, so nothing else changes.
            // A first-page story kept while the section showed none is not used.
            AsOthers(section, HeaderFooterKind.HeaderFirst, HeaderFooterKind.HeaderPrimary);
            AsOthers(section, HeaderFooterKind.FooterFirst, HeaderFooterKind.FooterPrimary);

            section.PageSetup.DifferentFirstPage = true;
        }

        ImageData others = OtherPages ?? FirstPage;
        if (section.PageSetup.DifferentFirstPage == true)
        {
            Put(Own(section, HeaderFooterKind.HeaderFirst, differentFirst ? HeaderFooterKind.HeaderFirst : HeaderFooterKind.HeaderPrimary), FullPage(document, FirstPage, width, height));
        }

        Put(Own(section, HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderPrimary), FullPage(document, others, width, height));
        if (document.Settings.EvenAndOddHeaders || Inherited(section, HeaderFooterKind.HeaderEven) is not null)
        {
            Put(Own(section, HeaderFooterKind.HeaderEven, HeaderFooterKind.HeaderEven), FullPage(document, others, width, height));
        }
    }

    /// <summary>Whether a picture is a letterhead: as big as its page, at the page's top left, behind the text and locked there.</summary>
    internal static bool IsLetterhead(Inline inline) => inline is Picture
    {
        Floating: { HorizontalAnchor: HorizontalAnchor.Page, VerticalAnchor: VerticalAnchor.Page, Wrap: WrapMode.BehindText, HorizontalOffset: 0, VerticalOffset: 0, Locked: true },
    };

    /// <summary>The story of <paramref name="kind"/> a section shows: its own, else the nearest section's before it.</summary>
    private static HeaderFooter? Inherited(Section section, HeaderFooterKind kind)
    {
        if (section.HeadersFooters[kind] is { } own)
        {
            return own;
        }

        int index = section.Parent is null ? -1 : section.Document.Sections.IndexOf(section);
        for (int s = index - 1; s >= 0; s--)
        {
            if (section.Document.Sections[s].HeadersFooters[kind] is { } story)
            {
                return story;
            }
        }

        return null;
    }

    /// <summary>
    /// Makes what the section shows for <paramref name="first"/> its own copy of what it shows for <paramref name="others"/>.
    /// </summary>
    private static void AsOthers(Section section, HeaderFooterKind first, HeaderFooterKind others)
    {
        if (Inherited(section, first) is null)
        {
            if (Inherited(section, others) is not null)
            {
                KeepForLater(section, first);
                Own(section, first, others);
            }

            return;
        }

        KeepForLater(section, first);
        HeaderFooter story = section.HeadersFooters.GetOrAdd(first);
        story.Blocks.Clear();
        CopyWithoutLetterhead(Inherited(section, others), story);
        if (story.Blocks.Count == 0)
        {
            Thin(story.AddParagraph());
        }
    }

    /// <summary>
    /// Gives the first later section that shows the story of <paramref name="kind"/> as <paramref name="section"/> has it now a
    /// copy of its own, empty where there is none yet, so that rewriting the story here leaves that section's first page as it
    /// was.
    /// </summary>
    private static void KeepForLater(Section section, HeaderFooterKind kind)
    {
        int index = section.Parent is null ? -1 : section.Document.Sections.IndexOf(section);
        for (int s = index + 1; index >= 0 && s < section.Document.Sections.Count; s++)
        {
            Section later = section.Document.Sections[s];
            if (later.HeadersFooters[kind] is not null)
            {
                return;
            }

            if (later.PageSetup.DifferentFirstPage == true)
            {
                HeaderFooter? shown = Inherited(section, kind);
                List<Block> held = shown is null ? [] : [.. shown.Blocks];
                HeaderFooter copy = later.HeadersFooters.GetOrAdd(kind);
                foreach (Block block in held)
                {
                    copy.Blocks.Add((Block)block.Clone());
                }

                if (shown is null)
                {
                    Thin(copy.AddParagraph());
                }

                return;
            }
        }
    }

    /// <summary>The section's own story of <paramref name="kind"/>: made, when it has none, as a copy of what it shows for <paramref name="from"/>, without its letterhead.</summary>
    private static HeaderFooter Own(Section section, HeaderFooterKind kind, HeaderFooterKind from)
    {
        if (section.HeadersFooters[kind] is { } own)
        {
            return own;
        }

        HeaderFooter? source = Inherited(section, from);
        HeaderFooter copy = section.HeadersFooters.GetOrAdd(kind);
        CopyWithoutLetterhead(source, copy);
        return copy;
    }

    private static void CopyWithoutLetterhead(HeaderFooter? source, HeaderFooter copy)
    {
        foreach (Block block in source?.Blocks.ToList() ?? [])
        {
            Block clone = (Block)block.Clone();
            foreach (Inline letterhead in clone.Descendants().OfType<Inline>().Where(IsLetterhead).ToList())
            {
                letterhead.Remove();
            }

            copy.Blocks.Add(clone);
        }
    }

    private static void Put(HeaderFooter story, Picture picture)
    {
        foreach (Inline old in story.Descendants().OfType<Inline>().Where(IsLetterhead).ToList())
        {
            old.Remove();
        }

        Paragraph paragraph = story.Descendants().OfType<Paragraph>().FirstOrDefault() ?? Thin(story.AddParagraph());
        paragraph.Inlines.Insert(0, picture);
    }

    /// <summary>The paragraph made a point high with no space around it, so a story made only to hold a picture takes no room.</summary>
    internal static Paragraph Thin(Paragraph paragraph)
    {
        paragraph.Format.SpaceBefore = 0;
        paragraph.Format.SpaceAfter = 0;
        paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
        paragraph.Format.LineSpacing = 1;
        return paragraph;
    }
}
