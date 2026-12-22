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

    private DocReader(MacWordDocument mac, DocumentLimits limits, WarningCollector warnings)
    {
        this.warnings = warnings;
        this.mac = mac;
        this.limits = limits;
        word = mac.Data;
        table = [];
        data = null;
        fib = DocFib.ForMacWord(mac.MainLength, mac.NoteLength);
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
            DocReader reader = new(parsed, limits, collector);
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

        DocSep sep = DocProperties.DefaultSep();
        Section section = document.Sections.AddTrusted(new Section(document));
        section.PageSetup.CopyRaw(sep.Setup);
        StoryBuilder story = new(this, section.Body.Blocks, StoryKind.Main);
        story.Read(0, parsed.MainLength);
        story.Finish();
        if (section.Body.Blocks.Count == 0)
        {
            section.Body.Blocks.AddTrusted(new Paragraph(document));
        }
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
        return new Picture(document, new ImageData(record.Slice(30, (int)length - 30).ToArray(), "image/x-pict"), width, height);
    }
}
