using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Doc;

namespace Egap.Documents.MacWord;

/// <summary>A Word 4 or 5 document for the Macintosh read into the DOC reader's own pieces.</summary>
internal sealed class MacWordDocument
{
    /// <summary>The data fork, which holds everything.</summary>
    public required byte[] Data { get; init; }

    /// <summary>4 or 5.</summary>
    public int Version { get; init; }

    /// <summary>The characters of the main text then the footnotes, with the pieces that place them in the data fork.</summary>
    public required DocText Text { get; init; }

    /// <summary>The character runs, by data fork offset, each a grpprl of Word 97 sprms.</summary>
    public required DocFkp Chpx { get; init; }

    /// <summary>The paragraph runs, each the style's istd (2 bytes) then a grpprl of Word 97 sprms.</summary>
    public required DocFkp Papx { get; init; }

    /// <summary>The style sheet, Normal first.</summary>
    public required DocStyles Styles { get; init; }

    /// <summary>The font names, which the translated blocks name by place.</summary>
    public required List<string> Fonts { get; init; }

    /// <summary>The characters in the main text.</summary>
    public int MainLength { get; init; }

    /// <summary>The characters in the footnotes' text, which follows the main text.</summary>
    public int NoteLength { get; init; }

    /// <summary>The footnotes by the position of their reference: the text's first character and the one after its last.</summary>
    public required Dictionary<int, (NoteKind Kind, int Start, int End)> Notes { get; init; }

    /// <summary>The characters in the headers' and footers' text, which follows the footnotes' text.</summary>
    public int HeaderLength { get; init; }

    /// <summary>The page setup every section starts from, or null for the default.</summary>
    public MacWordPage? Page { get; init; }

    /// <summary>The sections in order; the last runs to the end of the main text. Empty when the document gives none.</summary>
    public required List<MacWordSection> Sections { get; init; }

    /// <summary>Odd and even pages have their own headers and footers.</summary>
    public bool FacingPages { get; init; }

    /// <summary>The document summary's strings (zone 24), each null when absent.</summary>
    public (string? Title, string? Subject, string? Author, string? Keywords) Summary { get; init; }
}

/// <summary>
/// Reads Word 4 and 5 for the Macintosh's data fork ([Fitted] to documents Word 4.0 and 5.1a wrote, see
/// docs/articles/formats/word-mac.md): the header and its zones, the fast save's piece table, the font names, the style
/// sheet, the character and paragraph runs of the two bin tables' formatted disk pages and the footnotes' places. The property
/// blocks go out as Word 97 sprms (<see cref="MacWordProperties"/>), so the DOC reader's shared code builds the model.
/// </summary>
internal sealed partial class MacWordParser
{
    private const int HeaderSize = 0x100;
    private const int Page = 512;
    private const int StyleZone = 0, FootnoteReferences = 2, FootnoteTexts = 3, CharacterBins = 9, ParagraphBins = 10, PieceTable = 18, FontNames = 21, Summary = 24;
    private const int NoStyle = 0xFFF;

    private readonly byte[] data;
    private readonly DocumentLimits limits;
    private readonly WarningCollector warnings;
    private readonly List<string> fonts = [];
    private readonly Dictionary<int, int> fontPlaces = [];
    private readonly Dictionary<int, string> fontNames = [];
    private readonly HashSet<string> reported = [];

    private MacWordParser(byte[] data, DocumentLimits limits, WarningCollector warnings)
    {
        this.data = data;
        this.limits = limits;
        this.warnings = warnings;
    }

    /// <summary>Reads a Word 4 or 5 data fork.</summary>
    /// <exception cref="DocumentException">The data is no Word 4 or 5 document, or its text cannot be found.</exception>
    public static MacWordDocument Parse(byte[] data, DocumentLimits limits, WarningCollector warnings)
    {
        return new MacWordParser(data, limits, warnings).Read();
    }

    private MacWordDocument Read()
    {
        if (data.Length < HeaderSize || data[0] != 0xFE)
        {
            throw new DocumentException("The file is not a Word document for the Macintosh: it is shorter than its header.");
        }

        if (data[1] is 0x32)
        {
            throw new DocumentException("The file is a Word 1 document for the Macintosh, which Egap does not read: open it in Word 5 or later and save it again.");
        }

        if (data[1] is 0x34)
        {
            throw new DocumentException("The file is a Word 3 document for the Macintosh, which Egap does not read: open it in Word 5 or later and save it again.");
        }

        int version = (data[1], data[2], data[3]) switch
        {
            (0x37, 0, 0x1C) => 4,
            (0x37, 0, 0x23) => 5,
            _ => 0,
        };
        if (version == 0)
        {
            throw new DocumentException($"The file is a Word for the Macintosh document of a version Egap does not read (signature ${data[0]:X2}{data[1]:X2}, version ${data[2]:X2}{data[3]:X2}); only Word 4 and 5 are read.");
        }

        long fcMin = U32(0x14);
        long fcMac = U32(0x18);
        if (fcMin < HeaderSize || fcMin >= data.Length || fcMac < fcMin)
        {
            throw new DocumentException($"The Word document's text (at ${fcMin:X} to ${fcMac:X}) is not in its {data.Length} bytes.");
        }

        if (fcMac > data.Length)
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, "The Word document is cut short: its text runs past the end of the file, so what is there is read.");
            fcMac = data.Length;
        }

        // The text runs from the text's start to its end, but a Fast Save's text lies in pieces, which are checked one by one.
        long room = Zone(PieceTable).IsEmpty ? fcMac - fcMin : data.Length;
        long ccpText = U32(0x24);
        long textLength = Math.Min(ccpText == 0 ? fcMac - fcMin : ccpText, room);
        long noteLength = Math.Min(U32(0x28), Math.Max(0, room - textLength));
        long headerLength = Math.Min(U32(0x2C), Math.Max(0, room - textLength - noteLength));
        if (textLength + noteLength + headerLength > limits.MaxPartSize)
        {
            throw new DocumentLimitException($"The Word document's text is longer than {limits.MaxPartSize} characters.");
        }

        ReadFontNames();
        List<byte[]> changes = [];
        List<DocPiece> pieces = ReadPieces(textLength + noteLength + headerLength, fcMin, changes);
        (List<DocStyleEntry?> entries, Dictionary<int, int> stcToIstd) = ReadStyles();
        DocText text = DocText.ReadMacWord(data, pieces, changes, (int)(textLength + noteLength + headerLength), warnings);
        List<(long From, long To, byte[] Block)> characters = Characters(Bins(CharacterBins, words: false));
        List<(long From, long To, byte[] Block)> paragraphs = Paragraphs(Bins(ParagraphBins, words: true), stcToIstd);
        MacWordPage? page = ReadPage();
        List<MacWordSection> sections = ReadSections((int)textLength, (int)headerLength, out bool facing);
        return new MacWordDocument
        {
            Data = data,
            Version = version,
            Text = text,
            Chpx = DocFkp.FromRuns(characters),
            Papx = DocFkp.FromRuns(paragraphs),
            Styles = DocStyles.FromEntries(entries, [0, 0, 0]),
            Fonts = fonts,
            MainLength = (int)textLength,
            HeaderLength = (int)headerLength,
            Page = page,
            Sections = sections,
            FacingPages = facing || (page?.FacingPages ?? false),
            NoteLength = (int)noteLength,
            Notes = ReadNotes((int)textLength, (int)noteLength, text),
            Summary = ReadSummary(),
        };
    }

    // ---- The header's zones ----

    private long U32(int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : 0;

    // A zone's bytes: its place is a u32 FC and a u16 size, 6 bytes each from $40 (zones 0-19), then from $BC. Empty when the
    // zone has none or lies outside the file (which is reported).
    private ReadOnlySpan<byte> Zone(int index)
    {
        int at = index < 20 ? 0x40 + (6 * index) : 0xBC + (6 * (index - 20));
        if (at + 6 > data.Length)
        {
            return default;
        }

        long fc = U32(at);
        int size = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 4));
        if (size == 0)
        {
            return default;
        }

        if (fc + size > data.Length)
        {
            Warn($"A table of the Word document (number {index}) runs past the end of the file; it is left out.");
            return default;
        }

        return data.AsSpan((int)fc, size);
    }

    private void Warn(string message)
    {
        if (reported.Add(message))
        {
            warnings.Add(ConversionWarningKind.FormattingDropped, message);
        }
    }

    // ---- Text ----

    // The text's pieces: one run from the text's start, or, for a document saved with Fast Save (zone 18 not empty), its piece
    // table, which matches [MS-DOC]'s Clx but for its 2-byte lengths: $01 blocks (a length word, then property changes the pieces'
    // property words name), then $02, a length word and the PlcPcd: n + 1 character positions (u32) and n descriptors (flags u16,
    // FC u32, property word u16).
    //
    // [Fitted to 19 blocks and 7 inline words in 8 Word 5.0 files, and not verified against Word; see word-mac.md.] A block is a list of sprms in Word's
    // earlier numbering (see MacWordProperties.Change). A property word with its top bit set names the block of that number,
    // counting the blocks in the order they come; any other is one sprm, its code in the high byte and its operand in the low.
    // Each piece's change goes out as a Prm1 of the Prcs list, as Word 97's Fast Save writes them, so the DOC reader applies
    // it to the piece's characters and to the paragraph its last character ends.
    private List<DocPiece> ReadPieces(long length, long fcMin, List<byte[]> changes)
    {
        ReadOnlySpan<byte> zone = Zone(PieceTable);
        if (zone.IsEmpty)
        {
            return [new DocPiece(0, (int)length, fcMin, true, 0)];
        }

        int at = 0;
        List<byte[]> blocks = [];
        while (at + 3 <= zone.Length)
        {
            byte kind = zone[at];
            int size = BinaryPrimitives.ReadUInt16BigEndian(zone[(at + 1)..]);
            at += 3;
            if (at + size > zone.Length)
            {
                break;
            }

            if (kind == 1)
            {
                // The zone holds at most 65535 bytes, so the blocks together are small.
                blocks.Add(zone.Slice(at, size).ToArray());
                at += size;
                continue;
            }

            if (kind != 2 || size < 4 || (size - 4) % 12 != 0)
            {
                break;
            }

            ReadOnlySpan<byte> table = zone.Slice(at, size);
            int count = (size - 4) / 12;
            List<DocPiece> pieces = new(count);
            Dictionary<ushort, ushort> prms = [];
            bool dropped = false;
            for (int k = 0; k < count; k++)
            {
                long from = BinaryPrimitives.ReadUInt32BigEndian(table[(4 * k)..]);
                long to = BinaryPrimitives.ReadUInt32BigEndian(table[(4 * (k + 1))..]);
                int descriptor = (4 * (count + 1)) + (8 * k);
                long fc = BinaryPrimitives.ReadUInt32BigEndian(table[(descriptor + 2)..]);
                ushort word = BinaryPrimitives.ReadUInt16BigEndian(table[(descriptor + 6)..]);
                if (to < from || fc + (to - from) > data.Length)
                {
                    throw new DocumentException("The Word document was saved with Fast Save, and its piece table (the list of where its text is) cannot be read.");
                }

                ushort prm = 0;
                if (word != 0 && !prms.TryGetValue(word, out prm))
                {
                    prm = PropertyChange(word, blocks, changes, ref dropped);
                    prms[word] = prm;
                }

                long piece = Math.Min(to - from, Math.Max(0, length - from));
                if (piece > 0)
                {
                    pieces.Add(new DocPiece((int)from, (int)(from + piece), fc, true, prm));
                }
            }

            if (dropped)
            {
                warnings.Add(ConversionWarningKind.FormattingDropped, "Some text of the Word document was formatted by a Fast Save's property changes that Egap cannot read: it has the formatting of the text it replaced.");
            }

            return pieces;
        }

        throw new DocumentException("The Word document was saved with Fast Save, and its piece table (the list of where its text is) cannot be read.");
    }

    // One property word as a Prm1 (an index into the changes, shifted, and bit 0 set), or 0 when it changes nothing Egap reads.
    private ushort PropertyChange(ushort word, List<byte[]> blocks, List<byte[]> changes, ref bool dropped)
    {
        byte[] block;
        bool indexed = (word & 0x8000) != 0;
        if (indexed)
        {
            if ((word & 0x7FFF) >= blocks.Count)
            {
                dropped = true;
                return 0;
            }

            block = blocks[word & 0x7FFF];
        }
        else
        {
            block = [(byte)(word >> 8), (byte)word];
        }

        byte[] grpprl = MacWordProperties.Change(block, id => FontPlace((short)id), out bool unreadable);
        // A block of two bytes or fewer holds no sprm with an operand that a reader knows; the one real file with a block like
        // that has its two bytes in the last piece and is taken to change nothing.
        dropped |= unreadable && (!indexed || block.Length > 2);
        if (grpprl.Length == 0 || changes.Count >= 0x7FFF)
        {
            dropped |= grpprl.Length > 0;
            return 0;
        }

        changes.Add(grpprl);
        return (ushort)(((changes.Count - 1) << 1) | 1);
    }

    // ---- Fonts ----

    // The font names: a count, then per font a reserved word, the family ID and a Pascal string.
    private void ReadFontNames()
    {
        ReadOnlySpan<byte> zone = Zone(FontNames);
        if (zone.Length < 2)
        {
            return;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(zone);
        int at = 2;
        for (int i = 0; i < count && at + 5 <= zone.Length && i < limits.MaxEntries; i++)
        {
            int id = BinaryPrimitives.ReadInt16BigEndian(zone[(at + 2)..]);
            int size = zone[at + 4];
            at += 5;
            if (at + size > zone.Length)
            {
                break;
            }

            fontNames.TryAdd(id, MacRoman(zone.Slice(at, size)));
            at += size;
        }
    }

    /// <summary>The place in the font table of a font family ID, adding its name (the file's, or the Mac's standard one) when new.</summary>
    private int FontPlace(short id)
    {
        if (fontPlaces.TryGetValue(id, out int place))
        {
            return place;
        }

        place = fonts.Count;
        fonts.Add(fontNames.TryGetValue(id, out string? name) && name.Length > 0 ? name : StandardFont(id));
        fontPlaces[id] = place;
        return place;
    }

    // The Mac's standard font family numbers (Inside Macintosh: Text, "Font Family Numbers"); other numbers are the system's own.
    private static string StandardFont(int id) => id switch
    {
        0 => "Chicago",
        1 or 3 => "Geneva",
        2 => "New York",
        4 => "Monaco",
        5 => "Venice",
        6 => "London",
        7 => "Athens",
        8 => "San Francisco",
        9 => "Toronto",
        11 => "Cairo",
        12 => "Los Angeles",
        13 => "Zapf Dingbats",
        14 => "Bookman",
        15 => "Helvetica Narrow",
        16 => "Palatino",
        18 => "Zapf Chancery",
        20 => "Times",
        21 => "Helvetica",
        22 => "Courier",
        23 => "Symbol",
        24 => "Mobile",
        33 => "Avant Garde",
        34 => "New Century Schoolbook",
        _ => "Geneva",
    };

    // ---- Styles ----

    // The style sheet: a word, then the names, the character blocks and the paragraph blocks, each part a length word (counting
    // itself) and an entry per style ($FF for none), then the links: a count and each style's next and based-on style, by number.
    // A style's number is the first byte of its paragraph block (Normal is 0, heading 1 $FF), else its place in the sheet
    // counted from the first word, which is the number of standard styles before Normal. A slot with no name and no blocks
    // is not a style.
    private (List<DocStyleEntry?> Entries, Dictionary<int, int> StcToIstd) ReadStyles()
    {
        ReadOnlySpan<byte> zone = Zone(StyleZone);
        List<string> names = [];
        List<byte[]?> chps = [];
        List<byte[]?> paps = [];
        List<(int Next, int Based)> links = [];
        int standard = 0;
        try
        {
            if (zone.Length >= 4)
            {
                standard = BinaryPrimitives.ReadUInt16BigEndian(zone);
                int at = 2;
                int namesSize = BinaryPrimitives.ReadUInt16BigEndian(zone[at..]);
                ReadOnlySpan<byte> part = Part(zone, ref at, namesSize);
                for (int p = 0; p < part.Length && names.Count < limits.MaxEntries;)
                {
                    int length = Math.Min(part[p], part.Length - p - 1);
                    names.Add(MacRoman(part.Slice(p + 1, length)));
                    p += 1 + part[p];
                }

                chps = Blocks(Part(zone, ref at));
                paps = Blocks(Part(zone, ref at));
                if (at + 2 <= zone.Length)
                {
                    int count = BinaryPrimitives.ReadUInt16BigEndian(zone[at..]);
                    at += 2;
                    for (int i = 0; i < count && at + 2 <= zone.Length && i < limits.MaxEntries; i++, at += 2)
                    {
                        links.Add((zone[at], zone[at + 1]));
                    }
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            Warn("The Word document's style sheet ends early; its styles are left out.");
            names.Clear();
            chps.Clear();
            paps.Clear();
            links.Clear();
        }

        int count2 = Math.Min(Math.Max(chps.Count, paps.Count), limits.MaxEntries);
        List<(int Stc, string Name, byte[]? Chp, byte[]? Pap, int Next, int Based)> styles = [];
        for (int i = 0; i < count2; i++)
        {
            byte[]? chp = i < chps.Count ? chps[i] : null;
            byte[]? pap = i < paps.Count ? paps[i] : null;
            (int next, int based) = i < links.Count ? links[i] : (NoStyle, NoStyle);
            string name = i < names.Count ? names[i] : "";
            if (chp is null && pap is null && name.Length == 0)
            {
                continue;
            }

            styles.Add((pap is { Length: >= 1 } ? pap[0] : (i - standard) & 0xFF, name, chp, pap, next, based));
        }

        // Normal (number 0) goes first, as the DOC reader's default style; one the sheet does not hold is made.
        int normal = styles.FindIndex(s => s.Stc == 0);
        if (normal < 0)
        {
            styles.Insert(0, (0, "", null, null, NoStyle, NoStyle));
        }
        else if (normal > 0)
        {
            (int, string, byte[]?, byte[]?, int, int) first = styles[normal];
            styles.RemoveAt(normal);
            styles.Insert(0, first);
        }

        Dictionary<int, int> stcToIstd = [];
        for (int i = 0; i < styles.Count; i++)
        {
            stcToIstd.TryAdd(styles[i].Stc, i);
        }

        List<DocStyleEntry?> entries = [];
        for (int i = 0; i < styles.Count; i++)
        {
            (int stc, string name, byte[]? chp, byte[]? pap, int next, int based) = styles[i];
            entries.Add(new DocStyleEntry
            {
                Istd = i,
                Sti = i == 0 ? 0 : NoStyle,
                Kind = 1,
                Base = stcToIstd.TryGetValue(based, out int b) && b != i ? b : NoStyle,
                Next = stcToIstd.TryGetValue(next, out int n) ? n : NoStyle,
                Name = name.Length > 0 ? name : StandardStyle(stc),
                Primary = true,
                Papx = pap is { Length: > 7 } ? MacWordProperties.Paragraph(pap.AsSpan(7), out _) : [],
                Chpx = chp is null ? [] : MacWordProperties.Character(chp, id => FontPlace((short)id), picture: false),
            });
        }

        return (entries, stcToIstd);
    }

    // The names of the standard styles a sheet leaves unnamed, by number: Normal is 0 and the headings count down from $FF.
    private static string StandardStyle(int stc) => stc switch
    {
        0 => "Normal",
        >= 0xF7 and <= 0xFF => "heading " + (256 - stc).ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "Style " + stc.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    // A part of the style sheet: its length word counts itself, and the part follows.
    private static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> zone, ref int at) => Part(zone, ref at, BinaryPrimitives.ReadUInt16BigEndian(zone[at..]));

    private static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> zone, ref int at, int size)
    {
        ReadOnlySpan<byte> part = zone.Slice(at + 2, Math.Max(0, size - 2));
        at += Math.Max(2, size);
        return part;
    }

    // Blocks: a length byte and that many bytes, or $FF for none.
    private List<byte[]?> Blocks(ReadOnlySpan<byte> part)
    {
        List<byte[]?> blocks = [];
        for (int at = 0; at < part.Length && blocks.Count < limits.MaxEntries;)
        {
            int count = part[at++];
            if (count == 0xFF)
            {
                blocks.Add(null);
                continue;
            }

            int available = Math.Min(count, part.Length - at);
            blocks.Add(part.Slice(at, available).ToArray());
            at += count;
        }

        return blocks;
    }

    // ---- Formatted disk pages ----

    // The runs a bin table's pages give: a bin table is n + 1 FCs then n page numbers; each page (512 bytes, page n at n x 512)
    // is crun + 1 FCs, crun offsets (the property block at twice the byte, or 0 for none), the blocks from the page's end down,
    // and crun in the last byte. A character block is a length byte and that many bytes; a paragraph block counts words.
    // The runs are cut to the file (a Fast Save keeps text past the main text's end) and must follow one another without overlap:
    // a run that starts before the end of the one before is left out, so that a damaged file cannot make the later scans of the
    // text cover it once for each run.
    private List<(long From, long To, byte[] Block)> Bins(int zone, bool words)
    {
        List<(long, long, byte[])> runs = [];
        ReadOnlySpan<byte> table = Zone(zone);
        if (table.Length < 4)
        {
            return runs;
        }

        int count = (table.Length - 4) / 6;
        HashSet<int> seen = [];
        long lastEnd = 0;
        long high = data.Length;
        bool overlap = false;
        for (int i = 0; i < count; i++)
        {
            int pn = BinaryPrimitives.ReadUInt16BigEndian(table[((4 * (count + 1)) + (2 * i))..]);
            if ((long)(pn + 1) * Page > data.Length)
            {
                Warn("A formatting page of the Word document lies past the end of the file; its formatting is left out.");
                continue;
            }

            if (!seen.Add(pn))
            {
                continue;
            }

            ReadOnlySpan<byte> page = data.AsSpan(pn * Page, Page);
            int crun = page[Page - 1];
            if ((5 * crun) + 4 > Page - 1)
            {
                Warn("A formatting page of the Word document says it holds more runs than it can; its formatting is left out.");
                continue;
            }

            for (int r = 0; r < crun; r++)
            {
                long from = BinaryPrimitives.ReadUInt32BigEndian(page[(4 * r)..]);
                long to = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(page[(4 * (r + 1))..]), high);
                if (to <= from)
                {
                    continue;
                }

                if (from < lastEnd)
                {
                    overlap = true;
                    continue;
                }

                lastEnd = to;

                int at = page[(4 * (crun + 1)) + r] * 2;
                byte[] block = [];
                if (at > 0 && at < Page - 1)
                {
                    int size = words ? page[at] * 2 : page[at];
                    block = page.Slice(at + 1, Math.Max(0, Math.Min(size, Page - 1 - at - 1))).ToArray();
                }

                runs.Add((from, to, block));
            }
        }

        if (overlap)
        {
            Warn("Some formatting runs of the Word document overlap those before them; they are left out.");
        }

        return runs;
    }

    // Character runs as grpprls. A picture's character ($01) has a block of 12 bytes or more, which names where its record is;
    // it gets a run of its own.
    private List<(long From, long To, byte[] Block)> Characters(List<(long From, long To, byte[] Block)> runs)
    {
        List<(long, long, byte[])> output = new(runs.Count);
        foreach ((long from, long to, byte[] block) in runs)
        {
            if (block.Length < 12)
            {
                output.Add((from, to, MacWordProperties.Character(block, id => FontPlace((short)id), picture: false)));
                continue;
            }

            byte[] plain = MacWordProperties.Character(block, id => FontPlace((short)id), picture: false);
            byte[] picture = MacWordProperties.Character(block, id => FontPlace((short)id), picture: true);
            long start = from;
            long end = Math.Min(to, data.Length);
            for (long fc = from; fc < end; fc++)
            {
                if (data[fc] != 0x01)
                {
                    continue;
                }

                if (fc > start)
                {
                    output.Add((start, fc, plain));
                }

                output.Add((fc, fc + 1, picture));
                start = fc + 1;
            }

            if (start < to)
            {
                output.Add((start, to, plain));
            }
        }

        return output;
    }

    // Paragraph runs as an istd and a grpprl. A run ends at a paragraph's mark, but a page may hold several paragraphs in one
    // run, so a run is cut after each paragraph end ($0D, a table cell or row mark $07, a page or section break $0C); the
    // paragraph a break ends the one before starts a page.
    private List<(long From, long To, byte[] Block)> Paragraphs(List<(long From, long To, byte[] Block)> runs, Dictionary<int, int> stcToIstd)
    {
        List<(long, long, byte[])> output = new(runs.Count);
        foreach ((long from, long to, byte[] block) in runs)
        {
            int stc = block.Length > 0 ? block[0] : 0;
            ushort istd = (ushort)(stcToIstd.TryGetValue(stc, out int place) ? place : 0);
            int unknown = -1;
            byte[] sprms = block.Length > 7 ? MacWordProperties.Paragraph(block.AsSpan(7), out unknown) : [];
            if (unknown >= 0)
            {
                Warn("A paragraph of the Word document has a property Egap does not know (sprm $" + unknown.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "); the paragraph's later properties are left out.");
            }

            byte[] plain = Block(istd, sprms);
            byte[] afterBreak = Block(istd, MacWordProperties.WithPageBreakBefore(sprms));
            long end = Math.Min(to, data.Length);
            long start = from;
            bool broken = false;
            for (long fc = from; fc < end; fc++)
            {
                byte b = data[fc];
                if (b is not (0x0D or 0x07 or 0x0C))
                {
                    continue;
                }

                output.Add((start, fc + 1, broken ? afterBreak : plain));
                start = fc + 1;
                broken = b == 0x0C;
            }

            if (start < to)
            {
                output.Add((start, to, broken ? afterBreak : plain));
            }
        }

        return output;
    }

    private static byte[] Block(ushort istd, byte[] grpprl)
    {
        byte[] block = new byte[2 + grpprl.Length];
        block[0] = (byte)istd;
        block[1] = (byte)(istd >> 8);
        grpprl.CopyTo(block, 2);
        return block;
    }

    // ---- Footnotes ----

    // Zone 2 lists the references: n + 1 character positions in the main text (u32, the last past the text), then a u16 per
    // footnote, 1 for an auto-numbered one. Zone 3 lists each footnote's first character in the footnote text, n + 1 u32s or
    // more. An auto-numbered footnote's mark is $05 at its reference and again at the start of its text; they are made the
    // model's footnote reference character ($02) and left to the DOC reader.
    private Dictionary<int, (NoteKind Kind, int Start, int End)> ReadNotes(int mainLength, int noteLength, DocText text)
    {
        Dictionary<int, (NoteKind, int, int)> notes = [];
        ReadOnlySpan<byte> references = Zone(FootnoteReferences);
        ReadOnlySpan<byte> texts = Zone(FootnoteTexts);
        if (references.Length < 10 || texts.Length < 8)
        {
            return notes;
        }

        int count = (references.Length - 4) / 6;
        // A damaged list's positions may go back; each text starts no earlier than the one before ends, so none is read twice.
        long floor = 0;
        for (int k = 0; k < count && (4 * (k + 2)) <= texts.Length && k < limits.MaxEntries; k++)
        {
            long reference = BinaryPrimitives.ReadUInt32BigEndian(references[(4 * k)..]);
            long start = Math.Clamp(BinaryPrimitives.ReadUInt32BigEndian(texts[(4 * k)..]), floor, noteLength);
            long end = Math.Clamp(BinaryPrimitives.ReadUInt32BigEndian(texts[(4 * (k + 1))..]), start, noteLength);
            floor = end;
            if (reference >= mainLength || start >= end || reference >= text.Chars.Length || mainLength + start >= text.Chars.Length)
            {
                Warn($"Footnote {k + 1} of the Word document cannot be found; it is left out.");
                continue;
            }

            int mark = BinaryPrimitives.ReadUInt16BigEndian(references[(4 * (count + 1) + (2 * k))..]);
            int at = (int)reference;
            int first = mainLength + (int)start;
            if (notes.TryAdd(at, (NoteKind.Footnote, first, mainLength + (int)end)))
            {
                if (mark == 1)
                {
                    text.Chars[at] = '\u0002';
                }
                else if (text.Chars[first] == text.Chars[at])
                {
                    // A footnote with its own mark starts its text with it as well; the reader leaves out a note's own mark.
                    text.Chars[first] = '\u0005';
                }
            }
        }

        return notes;
    }

    // ---- Summary ----

    // The document summary (zone 24): Pascal strings, in the order title, subject, author, version, keywords.
    private (string? Title, string? Subject, string? Author, string? Keywords) ReadSummary()
    {
        ReadOnlySpan<byte> zone = Zone(Summary);
        string?[] strings = new string?[5];
        int at = 0;
        for (int i = 0; i < strings.Length && at < zone.Length; i++)
        {
            int length = Math.Min(zone[at], zone.Length - at - 1);
            string value = MacRoman(zone.Slice(at + 1, length)).Trim();
            strings[i] = value.Length > 0 ? value : null;
            at += 1 + zone[at];
        }

        return (strings[0], strings[1], strings[2], strings[4]);
    }

    private static string MacRoman(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding = CodePagesEncodingProvider.Instance.GetEncoding(10000) ?? Encoding.Latin1;
        return encoding.GetString(bytes).Replace('\0', ' ');
    }
}
