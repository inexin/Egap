using System.Buffers.Binary;

using Egap.Documents.MacWord;
using Egap.Documents.Word;

namespace Egap.Documents.Doc;

/// <summary>
/// The front end for Word 4 and 5 for the Macintosh: <see cref="MacWordParser"/> reads the data fork into the pieces the DOC
/// reader works from (the text with its pieces, the character and paragraph runs as Word 97 sprms, the style sheet, the notes),
/// and the story builder that reads a DOC's text builds the model from them: paragraphs, runs, tables, footnotes and pictures.
/// </summary>
internal sealed partial class DocReader
{
    private readonly MacWordDocument? mac;

    /// <summary>The places of the section marks ($0C) of a Word 4 or 5 document: the others are page breaks.</summary>
    private readonly HashSet<int> macSectionMarks = [];

    private readonly Dictionary<int, ImageData> macPictures = [];

    private DocReader(MacWordDocument mac, DocumentLimits limits, WarningCollector warnings)
    {
        this.warnings = warnings;
        this.mac = mac;
        this.limits = limits;
        word = mac.Data;
        table = [];
        data = null;
        fib = DocFib.ForMacWord(mac.MainLength, mac.NoteLength, mac.HeaderLength);
        context = new DocContext(false, mac.Fonts, warnings);
    }

    /// <summary>Reads a Word 4 or 5 document for the Macintosh: a data fork, or one wrapped in MacBinary, AppleSingle or AppleDouble.</summary>
    /// <exception cref="DocumentException">The file is not a Word 4 or 5 document for the Macintosh, or is too damaged to read.</exception>
    public static Document ReadMacWord(byte[] bytes, DocumentLimits limits, out IReadOnlyList<ConversionWarning> warnings)
    {
        WarningCollector collector = new();
        try
        {
            ReadOnlyMemory<byte> fork = MacWordContainer.DataFork(bytes, out MacWordContainer.Wrapper wrapper, out bool truncated, out _);
            if (truncated)
            {
                collector.Add(ConversionWarningKind.FormattingDropped, "The file is cut short: its data fork is shorter than its wrapper says, so what is there is read.");
            }

            byte[] data = wrapper == MacWordContainer.Wrapper.None ? bytes : fork.ToArray();
            MacWordDocument parsed = MacWordParser.Parse(data, limits, collector);
            DocReader reader = new(parsed, limits, collector) { fileLength = bytes.Length };
            reader.ReadMacDocument(parsed);
            warnings = collector.ToList();
            return reader.document;
        }
        catch (Exception e) when (e is not (DocumentException or OutOfMemoryException or OperationCanceledException))
        {
            // Malformed input must not escape as an arbitrary exception: callers catch DocumentException for a bad file.
            throw new DocumentException("The Word document for the Macintosh is malformed: " + e.Message, e);
        }
    }

    private void ReadMacDocument(MacWordDocument parsed)
    {
        // New York 12 is Word 5's default when a style gives no character properties.
        document.Styles.DefaultRunFormat.Size = 12;
        document.Styles.DefaultRunFormat.FontAscii = "New York";
        document.Styles.DefaultRunFormat.FontHighAnsi = "New York";
        text = parsed.Text;
        chpx = parsed.Chpx;
        papx = parsed.Papx;
        styles = parsed.Styles;
        lists = DocLists.Read(document, context, [], (0, 0), (0, 0), limits.MaxEntries);
        styles.Make(document, context, ilfo => lists[ilfo]);
        foreach ((int reference, (NoteKind Kind, int Start, int End) note) in parsed.Notes)
        {
            notes[reference] = note;
        }

        (string? title, string? subject, string? author, string? keywords) = parsed.Summary;
        document.Properties.Title = title;
        document.Properties.Subject = subject;
        document.Properties.Author = author;
        document.Properties.Keywords = keywords;

        document.Settings.EvenAndOddHeaders = parsed.FacingPages;
        if (parsed.Page is { } page)
        {
            document.Settings.DefaultTabStop = page.DefaultTab / 20.0;
            document.Settings.FootnoteStartAt = page.FootnoteStart;
        }

        List<MacWordSection> sections = parsed.Sections;
        if (sections.Count == 0)
        {
            sections = [new MacWordSection { End = parsed.MainLength }];
        }

        int start = 0;
        for (int i = 0; i < sections.Count; i++)
        {
            MacWordSection info = sections[i];
            int end = Math.Max(start, info.End);
            if (end <= start && i < sections.Count - 1)
            {
                continue;
            }

            if (i < sections.Count - 1 && end > 0 && end <= text.Chars.Length && text.Chars[end - 1] == '\f')
            {
                macSectionMarks.Add(end - 1);
            }

            Section section = document.Sections.AddTrusted(new Section(document));
            DocSep sep = MacSep(parsed.Page, info);
            section.PageSetup.CopyRaw(sep.Setup);
            if (sep.PageRestart)
            {
                section.PageSetup.PageNumberStart = sep.PageStart;
            }

            ReadMacHeaders(section, info, parsed, parsed.Page);
            StoryBuilder story = new(this, section.Body.Blocks, StoryKind.Main);
            story.Read(start, end);
            story.Finish();
            start = end;
        }

        if (document.Sections[^1].Body.Blocks.Count == 0)
        {
            document.Sections[^1].Body.Blocks.AddTrusted(new Paragraph(document));
        }
    }

    /// <summary>The page setup of a section: the document's, then the section's own properties.</summary>
    private static DocSep MacSep(MacWordPage? page, MacWordSection info)
    {
        DocSep sep = DocProperties.DefaultSep();
        PageSetup setup = sep.Setup;
        if (page is not null)
        {
            WordProperties.Set(setup, WordSectionProperty.PageWidth, page.Width);
            WordProperties.Set(setup, WordSectionProperty.PageHeight, page.Height);
            WordProperties.Set(setup, WordSectionProperty.MarginLeft, page.Left);
            WordProperties.Set(setup, WordSectionProperty.MarginRight, page.Right);
            WordProperties.Set(setup, WordSectionProperty.MarginTop, page.Top);
            WordProperties.Set(setup, WordSectionProperty.MarginBottom, page.Bottom);
            WordProperties.Set(setup, WordSectionProperty.Gutter, page.Gutter);
            WordProperties.Set(setup, WordSectionProperty.Orientation, (int)(page.Width > page.Height ? PageOrientation.Landscape : PageOrientation.Portrait));
        }

        DocProperties.ApplySep(sep, info.Sprms, new DocContext(false, [], new WarningCollector()));
        return sep;
    }

    /// <summary>
    /// The headers and footers of a section (the odd page's, the even page's and the first page's, as its flags name them), and
    /// its automatic page number, which goes into the header or footer of the odd (and, with facing pages, even) pages that
    /// is nearer the place the section gives for it. A page number in a story ($02) is a PAGE field.
    /// </summary>
    private void ReadMacHeaders(Section section, MacWordSection info, MacWordDocument parsed, MacWordPage? page)
    {
        // The automatic number is at a distance from the page's top edge and from its right edge; one with no place is left out.
        HeaderFooterKind? numberKind = null;
        if (info.AutoPageNumber)
        {
            if (info.PageNumberTop == 0 && info.PageNumberRight == 0)
            {
                warnings.Add(ConversionWarningKind.FormattingDropped, "A section of the Word document has automatic page numbers with no place given for them; they are left out.");
            }
            else
            {
                numberKind = info.PageNumberTop * 2 > (page?.Height ?? 15840) ? HeaderFooterKind.FooterPrimary : HeaderFooterKind.HeaderPrimary;
            }
        }

        // In the DOCX reader's order: the odd (primary) header before the even one, and so on.
        foreach (HeaderFooterKind kind in (HeaderFooterKind[])[HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderEven, HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterEven, HeaderFooterKind.HeaderFirst, HeaderFooterKind.FooterFirst])
        {
            MacWordStory? found = null;
            foreach (MacWordStory candidate in info.Stories)
            {
                if (candidate.Kind == kind)
                {
                    found = candidate;
                }
            }

            bool number = numberKind is { } n && (kind == n || (parsed.FacingPages && kind == (n == HeaderFooterKind.FooterPrimary ? HeaderFooterKind.FooterEven : HeaderFooterKind.HeaderEven)));
            if (found is null && !number)
            {
                continue;
            }

            HeaderFooter story = new(document, kind);
            Enter();
            if (found is { } range && !HasNoText(HeaderBase + range.Start, HeaderBase + range.End - 1))
            {
                StoryBuilder builder = new(this, story.Blocks, StoryKind.Header);
                // Each story ends with a paragraph mark of its own that is not part of its text.
                builder.Read(HeaderBase + range.Start, HeaderBase + range.End - 1);
                builder.Finish();
            }

            Leave();
            if (number)
            {
                // The number goes first, above a footer's text and over a header's.
                story.Blocks.Insert(0, AutomaticPageNumber(info, page, kind, story.Blocks.Count == 0));
            }

            if (story.Blocks.Count > 0)
            {
                section.HeadersFooters.AddTrusted(story);
            }
        }
    }

    // A story whose text is nothing but paragraph marks has nothing to show.
    private bool HasNoText(int start, int end)
    {
        char[] chars = text.Chars;
        for (int i = Math.Max(0, start); i < Math.Min(end, chars.Length); i++)
        {
            if (chars[i] != '\r')
            {
                return false;
            }
        }

        return true;
    }

    // The number's right edge is at its distance from the page's right edge, so the paragraph is right-aligned with an indent that
    // puts its end there. Its top is at its distance from the page's top, which a header or footer of nothing else holds by
    // the space before a header's line, or after a footer's, on the 14 points a line of the 12-point text takes; where the story
    // has text of its own Word draws the two over each other, and here the number is a line above.
    private Paragraph AutomaticPageNumber(MacWordSection info, MacWordPage? page, HeaderFooterKind kind, bool alone)
    {
        Paragraph paragraph = new(document);
        int right = page?.Right ?? 1800;
        paragraph.Format.Alignment = ParagraphAlignment.Right;
        paragraph.Format.RightIndent = Math.Max(-right, info.PageNumberRight - right) / 20.0;
        if (alone)
        {
            int height = page?.Height ?? 15840;
            const int Line = 280;
            if (kind is HeaderFooterKind.FooterPrimary or HeaderFooterKind.FooterEven)
            {
                paragraph.Format.SpaceAfter = Math.Max(0, height - info.PageNumberTop - Line - info.FooterDistance) / 20.0;
            }
            else
            {
                paragraph.Format.SpaceBefore = Math.Max(0, info.PageNumberTop - info.HeaderDistance) / 20.0;
            }
        }

        AddPageField(paragraph.Inlines);
        return paragraph;
    }

    private void AddPageField(NodeCollection<Inline> inlines)
    {
        inlines.AddTrusted(new FieldStart(document));
        inlines.AddTrusted(new Run(document, "PAGE"));
        inlines.AddTrusted(new FieldSeparator(document));
        inlines.AddTrusted(new Run(document, "1"));
        inlines.AddTrusted(new FieldEnd(document));
    }

    /// <summary>
    /// Where the paragraph holding <paramref name="cp"/> ends: at its mark, which is a paragraph mark ($0D), a table cell or row
    /// mark ($07) or a page or section break ($0C); a text that ends without one ends at the mark after it that the text has.
    /// </summary>
    private int MacParagraphEnd(int cp, int limit)
    {
        char[] chars = text.Chars;
        limit = Math.Min(limit, chars.Length - 1);
        for (int i = cp; i < limit; i++)
        {
            if (chars[i] is '\r' or '\a' or '\f')
            {
                return i;
            }
        }

        return Math.Max(cp, limit);
    }

    /// <summary>
    /// The picture whose record is at <paramref name="location"/> in the data fork (word-mac.md): its length, the frame it is
    /// shown in (top, left, bottom, right, in points) and, from the thirtieth byte, the PICT, which is kept as it is.
    /// </summary>
    private Picture? MacPicture(int location)
    {
        if (location < 0 || (long)location + 40 > word.Length)
        {
            return DroppedPicture("A picture of the Word document lies outside the file; it is left out.");
        }

        ReadOnlySpan<byte> record = word.AsSpan(location);
        long length = BinaryPrimitives.ReadUInt32BigEndian(record);
        if (length < 40 || length > record.Length || length > MaxPicture)
        {
            return DroppedPicture("A picture of the Word document has a damaged record; it is left out.");
        }

        int top = BinaryPrimitives.ReadInt16BigEndian(record[6..]);
        int left = BinaryPrimitives.ReadInt16BigEndian(record[8..]);
        int bottom = BinaryPrimitives.ReadInt16BigEndian(record[10..]);
        int right = BinaryPrimitives.ReadInt16BigEndian(record[12..]);
        double width = Math.Clamp(right - left, 0, 31680);
        double height = Math.Clamp(bottom - top, 0, 31680);
        warnings.Add(ConversionWarningKind.PictureDropped, "A Macintosh PICT picture of the Word document is kept but not drawn: Egap does not draw PICT yet.");
        if (!macPictures.TryGetValue(location, out ImageData? image))
        {
            Pictures.Count(length - 30);
            image = new ImageData(record.Slice(30, (int)length - 30).ToArray(), "image/x-pict");
            macPictures[location] = image;
        }

        return new Picture(document, image, width, height);
    }
}
