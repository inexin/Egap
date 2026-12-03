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

    /// <summary>Puts the letterhead in <paramref name="section"/>'s headers, behind what they hold.</summary>
    internal void Apply(Section section)
    {
        double width = Layout.Geometry.WidthOf(section), height = Layout.Geometry.HeightOf(section);
        Document document = section.Document;
        HeaderFooterCollection stories = section.HeadersFooters;
        if (OtherPages is not null && section.PageSetup.DifferentFirstPage != true)
        {
            // The first page gets its own header and footer now: start them as copies of the others, so nothing else changes.
            CopyInto(stories, HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderFirst);
            CopyInto(stories, HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterFirst);
            section.PageSetup.DifferentFirstPage = true;
        }

        ImageData others = OtherPages ?? FirstPage;
        if (OtherPages is not null || section.PageSetup.DifferentFirstPage == true)
        {
            Put(stories.GetOrAdd(HeaderFooterKind.HeaderFirst), FullPage(document, FirstPage, width, height));
        }

        Put(stories.GetOrAdd(HeaderFooterKind.HeaderPrimary), FullPage(document, others, width, height));
        if (document.Settings.EvenAndOddHeaders || stories[HeaderFooterKind.HeaderEven] is not null)
        {
            Put(stories.GetOrAdd(HeaderFooterKind.HeaderEven), FullPage(document, others, width, height));
        }
    }

    private static void CopyInto(HeaderFooterCollection stories, HeaderFooterKind from, HeaderFooterKind to)
    {
        if (stories[to] is null && stories[from] is { } source)
        {
            HeaderFooter copy = stories.GetOrAdd(to);
            foreach (Block block in source.Blocks)
            {
                copy.Blocks.Add((Block)block.Clone());
            }
        }
    }

    private static void Put(HeaderFooter story, Picture picture)
    {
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
