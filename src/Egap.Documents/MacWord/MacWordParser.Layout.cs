using System.Buffers.Binary;
using System.Numerics;

namespace Egap.Documents.MacWord;

/// <summary>The page setup of a Word 4 or 5 document (zone 15), in twips; every section starts from it.</summary>
internal sealed record MacWordPage(int Width, int Height, int Top, int Left, int Bottom, int Right, int Gutter, int DefaultTab, bool FacingPages, int FootnoteStart);

/// <summary>One header or footer of a section: its kind and its characters' places in the header part of the text.</summary>
internal readonly record struct MacWordStory(HeaderFooterKind Kind, int Start, int End);

/// <summary>A section of a Word 4 or 5 document.</summary>
internal sealed class MacWordSection
{
    /// <summary>The character position after the section's last character (its section mark), in the main text.</summary>
    public int End { get; set; }

    /// <summary>The section's properties as Word 97 section sprms.</summary>
    public byte[] Sprms { get; init; } = [];

    /// <summary>The section's headers and footers.</summary>
    public List<MacWordStory> Stories { get; } = [];

    /// <summary>The section prints a page number of its own at a place on the page (automatic page numbers).</summary>
    public bool AutoPageNumber { get; init; }

    /// <summary>The automatic page number's distance from the page's top edge and from its right edge in twips.</summary>
    public int PageNumberTop { get; init; }

    public int PageNumberRight { get; init; }

    /// <summary>The distance of the header from the page's top edge and of the footer from its bottom edge in twips.</summary>
    public int HeaderDistance { get; init; } = 720;

    public int FooterDistance { get; init; } = 720;
}

/// <summary>
/// The page layout of a Word 4 or 5 document: the page setup in zone 15, the sections in zone 4 and the headers and footers
/// in zone 8. word-mac.md says which rules are verified against documents Word 4.0 and 5.1a wrote and which are fitted to
/// the 215 older documents of the corpus.
/// </summary>
internal sealed partial class MacWordParser
{
    private const int SectionZone = 4, HeaderZone = 8, PropertyZone = 15;
    private const int MaxTwips = 31680;

    // The size in bytes of the operand of each section sprm, by its code. Word 6's numbering fits; every section of the corpus
    // and of the documents Word 4.0 and 5.1a wrote reads through to its end with these sizes.
    private static int SepOperandSize(byte code) => code switch
    {
        0x75 or 0x76 or 0x79 or 0x7A or 0x7D or 0x7E or 0x7F or 0x80 => 1,
        0x77 or 0x78 or 0x7B or 0x7C or 0x81 or 0x82 or 0x83 or 0x84 => 2,
        _ => -1,
    };

    // Zone 15's first 16 bytes: the page's height and width, the top, left, bottom and right margins, the gutter and the
    // distance of the default tab stops, each a big-endian word.
    private MacWordPage? ReadPage()
    {
        ReadOnlySpan<byte> zone = Zone(PropertyZone);
        if (zone.Length < 16)
        {
            return null;
        }

        int height = BinaryPrimitives.ReadUInt16BigEndian(zone);
        int width = BinaryPrimitives.ReadUInt16BigEndian(zone[2..]);
        int top = BinaryPrimitives.ReadInt16BigEndian(zone[4..]);
        int left = BinaryPrimitives.ReadUInt16BigEndian(zone[6..]);
        int bottom = BinaryPrimitives.ReadUInt16BigEndian(zone[8..]);
        int right = BinaryPrimitives.ReadUInt16BigEndian(zone[10..]);
        int gutter = BinaryPrimitives.ReadUInt16BigEndian(zone[12..]);
        int tab = BinaryPrimitives.ReadUInt16BigEndian(zone[14..]);
        if (width is 0 or > MaxTwips || height is 0 or > MaxTwips || left > MaxTwips || right > MaxTwips || bottom > MaxTwips
            || top is < -MaxTwips or > MaxTwips || gutter > MaxTwips)
        {
            Warn("The page size or margins of the Word document are damaged; the default page setup is used.");
            return null;
        }

        // The byte at 16: bit 7 is facing pages (Even/Odd Headers), bit 0 landscape and bit 1 footnotes at the bottom of the page.
        // The byte at 19 is the number of the first footnote. [Verified: h-facing, m-landscape and n-footnotes in Word 4.0 and 5.1a.]
        bool facing = zone.Length > 16 && (zone[16] & 0x80) != 0;
        int footnoteStart = zone.Length > 19 && zone[19] > 0 ? zone[19] : 1;
        return new MacWordPage(width, height, top, left, bottom, right, gutter, tab is > 0 and <= MaxTwips ? tab : 720, facing, footnoteStart);
    }

    // Zone 4: n + 1 character positions, then a 6-byte descriptor (a word, then the u32 place of the section's properties, which
    // is all ones for none) for each of the n sections. The properties are a size byte and sprms, each a code byte and its
    // operand. Zone 8 holds the stories of the headers and footers: one for each bit of each section's header flags (the
    // sprm $80) in the order of the bits, then a last that no section uses. When the count does not fit, the headers and
    // footers are left out.
    private List<MacWordSection> ReadSections(int mainLength, int headerLength, out bool facing)
    {
        facing = false;
        ReadOnlySpan<byte> zone = Zone(SectionZone);
        int count = zone.Length >= 10 ? (zone.Length - 4) / 10 : 0;
        count = Math.Min(count, limits.MaxEntries);
        List<MacWordSection> sections = [];
        List<int> masks = [];
        int previous = 0;
        for (int i = 0; i < count; i++)
        {
            long end = BinaryPrimitives.ReadUInt32BigEndian(zone[(4 * (i + 1))..]);
            end = Math.Clamp(end, previous, mainLength);
            long place = BinaryPrimitives.ReadUInt32BigEndian(zone[((4 * (count + 1)) + (6 * i) + 2)..]);
            MacWordSection section = ReadSepx(place, (int)end, out int mask);
            sections.Add(section);
            masks.Add(mask);
            previous = (int)end;
        }

        if (sections.Count == 0)
        {
            return [];
        }

        // The last section runs to the end of the main text.
        sections[^1].End = mainLength;
        facing = masks.Exists(m => (m & 0x05) != 0);
        AddStories(sections, masks, headerLength);
        return sections;
    }

    private MacWordSection ReadSepx(long place, int end, out int mask)
    {
        mask = 0;
        List<byte> grpprl = [];
        bool autoNumber = false;
        int top = 0, right = 0, headerDistance = 720, footerDistance = 720;
        if (place < data.Length && place != 0xFFFFFFFF)
        {
            int size = data[place];
            int at = (int)place + 1;
            int stop = (int)Math.Min(place + 1 + size, data.Length);
            while (at < stop)
            {
                byte code = data[at];
                int operandSize = SepOperandSize(code);
                if (operandSize < 0 || at + 1 + operandSize > stop)
                {
                    Warn("A section of the Word document has properties that Egap cannot read; the ones before them are read.");
                    break;
                }

                ReadOnlySpan<byte> operand = data.AsSpan(at + 1, operandSize);
                switch (code)
                {
                    case 0x75:
                        Sprm(grpprl, 0x3009, operand[0]);
                        break;
                    case 0x76:
                        Sprm(grpprl, 0x300A, operand[0]);
                        break;
                    case 0x77:
                        Sprm(grpprl, 0x500B, operand[1], operand[0]);
                        break;
                    case 0x78:
                        Sprm(grpprl, 0x900C, operand[1], operand[0]);
                        break;
                    case 0x79:
                        autoNumber = operand[0] != 0;
                        break;
                    case 0x7B:
                        top = BinaryPrimitives.ReadUInt16BigEndian(operand);
                        break;
                    case 0x7C:
                        right = BinaryPrimitives.ReadUInt16BigEndian(operand);
                        break;
                    case 0x7A:
                        // The page number's format: 0 is 1 2 3 and 2 is i ii iii. [Verified: p-numfmt in Word 4.0 and 5.1a.]
                        Sprm(grpprl, 0x300E, operand[0]);
                        break;
                    case 0x7D:
                        // Restart the numbering at 1.
                        Sprm(grpprl, 0x3011, operand[0]);
                        break;
                    case 0x80:
                        mask = operand[0] & 0x3F;
                        break;
                    case 0x83:
                        Sprm(grpprl, 0xB017, operand[1], operand[0]);
                        headerDistance = BinaryPrimitives.ReadUInt16BigEndian(operand);
                        break;
                    case 0x84:
                        Sprm(grpprl, 0xB018, operand[1], operand[0]);
                        footerDistance = BinaryPrimitives.ReadUInt16BigEndian(operand);
                        break;
                }

                at += 1 + operandSize;
            }
        }

        return new MacWordSection
        {
            End = end,
            Sprms = [.. grpprl],
            AutoPageNumber = autoNumber,
            PageNumberTop = Math.Min(top, MaxTwips),
            PageNumberRight = Math.Min(right, MaxTwips),
            HeaderDistance = headerDistance,
            FooterDistance = footerDistance,
        };
    }

    // A Word 97 sprm: its code, then its operand (given in the order of the bytes).
    private static void Sprm(List<byte> grpprl, ushort code, params byte[] operand)
    {
        grpprl.Add((byte)code);
        grpprl.Add((byte)(code >> 8));
        grpprl.AddRange(operand);
    }

    private static readonly HeaderFooterKind[] StoryKinds =
    [
        HeaderFooterKind.HeaderEven,
        HeaderFooterKind.HeaderPrimary,
        HeaderFooterKind.FooterEven,
        HeaderFooterKind.FooterPrimary,
        HeaderFooterKind.HeaderFirst,
        HeaderFooterKind.FooterFirst,
    ];

    private void AddStories(List<MacWordSection> sections, List<int> masks, int headerLength)
    {
        int expected = 0;
        foreach (int mask in masks)
        {
            expected += BitOperations.PopCount((uint)mask);
        }

        if (expected == 0)
        {
            return;
        }

        ReadOnlySpan<byte> zone = Zone(HeaderZone);
        int cps = zone.Length / 4;
        if (cps != expected + 2 || headerLength == 0)
        {
            Warn("The headers and footers of the Word document cannot be read (their places do not match its sections); they are left out.");
            return;
        }

        int index = 0;
        int previous = 0;
        for (int s = 0; s < sections.Count; s++)
        {
            for (int bit = 0; bit < 6; bit++)
            {
                if ((masks[s] & (1 << bit)) == 0)
                {
                    continue;
                }

                // Kept ascending and inside the header text, so that no story of a damaged table overlaps another.
                int start = (int)Math.Clamp(BinaryPrimitives.ReadUInt32BigEndian(zone[(4 * index)..]), previous, headerLength);
                int end = (int)Math.Clamp(BinaryPrimitives.ReadUInt32BigEndian(zone[(4 * (index + 1))..]), start, headerLength);
                sections[s].Stories.Add(new MacWordStory(StoryKinds[bit], start, end));
                previous = end;
                index++;
            }
        }
    }
}
