using System.Buffers.Binary;
using System.Text;

using Egami.Pixels;

using Egap.Documents.Doc;

using static Egap.Documents.Tests.DocBuilder;

namespace Egap.Documents.Tests;

/// <summary>What the binary Word reader keeps of a document: versions, code pages, sections, notes, tables and properties.</summary>
public sealed class DocFidelityTests
{
    private const ushort Ilfo = 0x460B;
    private const ushort InTable = 0x2416;
    private const ushort RowEnd = 0x2417;
    private static readonly string CellMark = ((char)7).ToString();

    private static Document Read(DocBuilder builder, out IReadOnlyList<ConversionWarning> warnings)
    {
        return DocReader.Read(builder.Build(), new DocumentLimits(), out warnings);
    }

    private static Document Read(DocBuilder builder) => Read(builder, out _);

    private static List<Paragraph> Paragraphs(Document document) => [.. document.Sections[0].Body.Descendants<Paragraph>()];

    private static byte[] Word6Sprm(byte code, params byte[] operand) => [code, .. operand];

    private static byte[] Word6Sprm16(byte code, int value) => [code, (byte)value, (byte)(value >> 8)];

    [Theory]
    [InlineData(0x00C0)]
    [InlineData(0x00C2)]
    public void Word97FilesWithTheOtherVersionNumbersReadAsWord97(int version)
    {
        DocBuilder builder = new() { NFib = (ushort)version };
        builder.Run("Hello \u03A9").Paragraph();

        Assert.Equal("Hello \u03A9", Paragraphs(Read(builder))[0].GetText());
    }

    [Fact]
    public void AStartAtBesideAnOverridingLevelIsTheLevels()
    {
        DocBuilder builder = ListDocument(out byte[] level, out byte[] text);
        BinaryPrimitives.WriteInt32LittleEndian(level, 5);
        byte[] lfo = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(lfo, 1234);
        lfo[12] = 1;

        // The LFOData: a CP, then one LFOLVL (iStartAt 0, fStartAt and fFormatting) with its LVL.
        builder.Table(74, [1, 0, 0, 0, .. lfo, 0, 0, 0, 0, 0, 0, 0, 0, 0x30, 0, 0, 0, .. level, .. text]);
        builder.Run("One").Paragraph(0, Sprm16(Ilfo, 1));

        List list = Paragraphs(Read(builder))[0].Format.List!;

        Assert.Equal(5, list.Overrides[0].StartAt);
    }

    private static DocBuilder ListDocument(out byte[] level, out byte[] text)
    {
        DocBuilder builder = new();
        byte[] lstf = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(lstf, 1234);
        lstf[26] = 0x01;
        level = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(level, 1);
        level[6] = 1;
        text = [.. BitConverter.GetBytes((ushort)2), 0, 0, (byte)'.', 0];
        builder.Table(73, [1, 0, .. lstf], [.. level, .. text]);
        return builder;
    }

    [Theory]
    [InlineData(0xF801, false)]
    [InlineData(0xFFFF, true)]
    public void NegativeListIndexesNameNoListOrTheNegatedOne(int ilfo, bool listed)
    {
        DocBuilder builder = ListDocument(out _, out _);
        byte[] lfo = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(lfo, 1234);
        builder.Table(74, [1, 0, 0, 0, .. lfo, 0, 0, 0, 0]);
        builder.Styles[1] = new DocStyleDef("List Number", Sti: 49, Kind: 1, Base: 0) { Papx = Sprm16(Ilfo, 1) };
        builder.Run("One").Paragraph(1);
        builder.Run("Two").Paragraph(1, Sprm16(Ilfo, ilfo));

        List<Paragraph> paragraphs = Paragraphs(Read(builder));

        Assert.Same(listed ? paragraphs[0].Style!.ParagraphFormat.List : List.None, paragraphs[1].Format.List);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Word6ListTextIsInTheFontsCodePage(bool cyrillic)
    {
        DocBuilder builder = new() { Word6 = true };
        if (cyrillic)
        {
            builder.Charsets[0] = 204;
        }

        // A Word 6 ANLD: a bullet (nfc 23) with one character before it, in the first font.
        byte[] anld = new byte[52];
        anld[0] = 23;
        anld[1] = 1;
        anld[20] = cyrillic ? (byte)0xC6 : (byte)0x95;
        builder.Run("Item").Paragraph(0, [12, (byte)anld.Length, .. anld]);

        List list = Paragraphs(Read(builder))[0].Format.List!;

        Assert.Equal(cyrillic ? "\u0416" : "\u2022", list.GetLevel(0).LevelText);
    }

    [Theory]
    [InlineData(204, 0, "\u00CF\u00F0\u00E8\u00E2\u00E5\u00F2", "\u041F\u0440\u0438\u0432\u0435\u0442")]
    [InlineData(161, 0, "\u00E1\u00E2", "\u03B1\u03B2")]
    [InlineData(1, 0x0419, "\u00CF", "\u041F")]
    [InlineData(128, 0, "\u0082\u00A0x", "\u3042x")]
    [InlineData(0, 0x0419, "caf\u00E9", "caf\u00E9")]
    [InlineData(77, 0, "\u0093x\u0092", "\u201Cx\u2019")]
    public void Word6TextIsInItsFontsCodePage(int charset, int lid, string stored, string expected)
    {
        DocBuilder builder = new() { Word6 = true, Lid = (ushort)lid };
        builder.Charsets[0] = (byte)charset;
        builder.Run(stored).Paragraph();

        Assert.Equal(expected, Paragraphs(Read(builder))[0].GetText());
    }

    [Fact]
    public void Word6SymbolsKeepTheirFontAndCharacter()
    {
        DocBuilder builder = new() { Word6 = true };
        builder.Charsets[1] = 2;
        builder.Run("(", Word6Sprm(117, 1), Word6Sprm(74, 3, 1, 0, 0x61)).Paragraph();

        Run run = Paragraphs(Read(builder))[0].Runs.Single();

        Assert.Equal("\uF061", run.Text);
        Assert.Equal("Symbol", run.Format.FontAscii);
    }

    [Fact]
    public void Word6SectionPropertiesAreRead()
    {
        DocBuilder builder = new() { Word6 = true };
        builder.Run("Landscape").Paragraph();
        builder.Sections.Add((builder.Cp, [.. Word6Sprm(162, 2), .. Word6Sprm16(164, 16838), .. Word6Sprm16(165, 11906),
            .. Word6Sprm16(166, 1440), .. Word6Sprm16(167, 1440), .. Word6Sprm(142, 0), .. Word6Sprm16(144, 1)]));

        Document document = Read(builder, out IReadOnlyList<ConversionWarning> warnings);

        PageSetup setup = document.Sections[0].PageSetup;
        Assert.Equal(PageOrientation.Landscape, setup.Orientation);
        Assert.Equal(841.9, setup.PageWidth);
        Assert.Equal(595.3, setup.PageHeight);
        Assert.Equal(72, setup.MarginLeft);
        Assert.Equal(SectionStart.Continuous, setup.SectionStart);
        Assert.Equal(2, setup.ColumnCount);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Word6ParagraphAndCharacterFormattingIsReadAndTheRestWarnedOf()
    {
        DocBuilder builder = new() { Word6 = true };

        // A single top border (BRC: width 1, type 1), 10% shading, no widow control; character spacing and position; then
        // sprm 100 (CHpsInc), which is not read.
        builder.Run("x", Word6Sprm16(96, 20), Word6Sprm16(101, 6), Word6Sprm(100, 2))
            .Paragraph(0, Word6Sprm16(38, 9), Word6Sprm16(47, 0x0C00), Word6Sprm(51, 0));

        Document document = Read(builder, out IReadOnlyList<ConversionWarning> warnings);

        Paragraph paragraph = Paragraphs(document)[0];
        Assert.Equal(BorderStyle.Single, paragraph.Format.BorderTop!.Style);
        Assert.Equal(10, paragraph.Format.Shading!.Percent);
        Assert.False(paragraph.Format.WidowControl);
        Assert.Equal(1, paragraph.Runs.Single().Format.Spacing);
        Assert.Equal(3, paragraph.Runs.Single().Format.Position);
        Assert.Equal(ConversionWarningKind.FormattingDropped, Assert.Single(warnings).Kind);
    }

    [Fact]
    public void UnequalColumnsKeepTheirWidths()
    {
        DocBuilder builder = new();
        builder.Run("Left").Paragraph();
        builder.Sections.Add((builder.Cp, [.. Sprm(0x3005, 0), .. Sprm16(0x500B, 1), .. Sprm(0xF203, 0, 0x40, 0x0B), .. Sprm(0xF203, 1, 0x70, 0x17),
            .. Sprm(0xF204, 0, 0xD0, 0x02)]));

        PageSetup setup = Read(builder).Sections[0].PageSetup;

        Assert.Equal([new TextColumn(144, 36), new TextColumn(300, 0)], setup.Columns!);
    }

    [Fact]
    public void NoteNumberingComesFromTheFirstSectionsProperties()
    {
        DocBuilder builder = new();
        builder.Run("x").Paragraph();
        builder.Sections.Add((builder.Cp, [.. Sprm16(0x5040, 4), .. Sprm16(0x503F, 3), .. Sprm16(0x5042, 0)]));

        DocumentSettings settings = Read(builder).Settings;

        Assert.Equal(NumberStyle.LowerLetter, settings.FootnoteNumberStyle);
        Assert.Equal(3, settings.FootnoteStartAt);
        Assert.Equal(NumberStyle.Decimal, settings.EndnoteNumberStyle);
    }

    [Fact]
    public void DocumentPropertiesGiveMirrorMarginsTrackingAndEndnoteNumbering()
    {
        byte[] dop = new byte[500];
        BinaryPrimitives.WriteUInt16LittleEndian(dop.AsSpan(4), 0x8000);
        BinaryPrimitives.WriteUInt16LittleEndian(dop.AsSpan(6), 0x0020);
        BinaryPrimitives.WriteUInt16LittleEndian(dop.AsSpan(52), 4 << 2);
        BinaryPrimitives.WriteUInt16LittleEndian(dop.AsSpan(492), 2);
        DocBuilder builder = new() { Dop = dop };
        builder.Run("x").Paragraph();

        DocumentSettings settings = Read(builder).Settings;

        Assert.True(settings.MirrorMargins);
        Assert.True(settings.TrackRevisions);
        Assert.Equal(4, settings.EndnoteStartAt);
        Assert.Equal(NumberStyle.LowerRoman, settings.FootnoteNumberStyle);
        Assert.Equal(NumberStyle.Decimal, settings.EndnoteNumberStyle);
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(5, 5)]
    public void ARangeEndingAtARowsEndMarkKeepsItsEnd(int start, int end)
    {
        DocBuilder builder = new();
        builder.Run("a").End('\a', 0, Sprm(InTable, 1)).Run("b").End('\a', 0, Sprm(InTable, 1));
        builder.End('\a', 0, Sprm(InTable, 1), Sprm(RowEnd, 1), DefineTable(0, 1000, 2000));
        builder.Run("after").Paragraph();
        builder.Table(21, builder.Sttb(["mark"]));
        builder.Table(22, Plc([start, 99], [0, 0, 0, 0]));
        builder.Table(23, Plc([end, 99]));

        Document document = Read(builder);

        Assert.Single(document.Descendants<BookmarkStart>());
        Assert.Single(document.Descendants<BookmarkEnd>());
    }

    private static byte[] DefineTable(params int[] edges)
    {
        List<byte> operand = [(byte)(edges.Length - 1)];
        foreach (int edge in edges)
        {
            operand.AddRange(BitConverter.GetBytes((short)edge));
        }

        operand.AddRange(new byte[20 * (edges.Length - 1)]);
        return [.. Sprm16(0xD608, operand.Count + 1), .. operand];
    }

    [Fact]
    public void TablesWithManyColumnEdgesKeepTheirSpans()
    {
        DocBuilder builder = new();
        for (int row = 0; row < 40; row++)
        {
            builder.Run("a").End('\a', 0, Sprm(InTable, 1)).Run("b").End('\a', 0, Sprm(InTable, 1));
            builder.End('\a', 0, Sprm(InTable, 1), Sprm(RowEnd, 1), DefineTable(0, 1000 + (20 * row), 9000));
        }

        Table table = Read(builder).Sections[0].Body.Blocks.OfType<Table>().Single();

        Assert.Equal(41, table.Grid!.Count);
        Assert.Equal(40, table.Rows[39].Cells[0].Format.GridSpan);

        DocBuilder more = new();
        for (int row = 0; row < 80; row++)
        {
            more.Run("a").End('\a', 0, Sprm(InTable, 1)).Run("b").End('\a', 0, Sprm(InTable, 1));
            more.End('\a', 0, Sprm(InTable, 1), Sprm(RowEnd, 1), DefineTable(0, 1000 + (20 * row), 9000));
        }

        Assert.Equal(81, Read(more).Sections[0].Body.Blocks.OfType<Table>().Single().Grid!.Count);
    }

    [Fact]
    public void CellBordersTakeTheirTrueColours()
    {
        List<byte> define = [1, 0, 0, 0xE8, 0x03];
        define.AddRange([0, 0, 0, 0, 8, 1, 1, 0, 8, 1, 1, 0, 8, 1, 1, 0, 8, 1, 1, 0]);
        DocBuilder builder = new();
        builder.Run("a").End('\a', 0, Sprm(InTable, 1));
        builder.End('\a', 0, Sprm(InTable, 1), Sprm(RowEnd, 1), [.. Sprm16(0xD608, define.Count + 1), .. define],
            Sprm(0xD61A, 4, 0x4F, 0x81, 0xBD, 0), Sprm(0xD61D, 4, 1, 2, 3, 0));

        Cell cell = Read(builder).Descendants<Cell>().Single();

        Assert.Equal(DocumentColor.FromRgb(new Rgba8(0x4F, 0x81, 0xBD, 255)), cell.Format.BorderTop!.Color);
        Assert.Equal(DocumentColor.FromRgb(new Rgba8(1, 2, 3, 255)), cell.Format.BorderRight!.Color);
    }

    [Fact]
    public void TableStylesKeepTheirConditionalFormatting()
    {
        // sprmTCnf, sprmCCnf and sprmPCnf for the first row: cell shading, bold, centred.
        byte[] shading = Sprm(0xD687, 10, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0, 0);
        byte[] tapx = Cnf(0xD66A, 1, shading);
        DocBuilder builder = new();
        builder.Styles[1] = new DocStyleDef("Banded", Kind: 3, Base: 0xFFF)
        {
            Tapx = tapx,
            Papx = Cnf(0xC666, 1, Sprm(0x2461, 1)),
            Chpx = Cnf(0xCA85, 1, Sprm(0x0835, 1)),
        };
        builder.Run("x").Paragraph();

        TableStyle style = (TableStyle)Read(builder).Styles["Banded"]!;

        TableStyleConditional first = style[TableStyleRegion.FirstRow];
        Assert.Equal(DocumentColor.FromRgb(new Rgba8(255, 0, 0, 255)), first.CellFormat.Shading!.Fill);
        Assert.True(first.RunFormat.Bold);
        Assert.Equal(ParagraphAlignment.Center, first.ParagraphFormat.Alignment);
        Assert.Null(style.RunFormat.Bold);

        static byte[] Cnf(ushort sprm, int condition, byte[] inner) => Sprm(sprm, [(byte)(inner.Length + 2), (byte)condition, (byte)(condition >> 8), .. inner]);
    }

    [Fact]
    public void SummaryInformationBecomesTheDocumentsProperties()
    {
        DocBuilder builder = new();
        builder.Run("x").Paragraph();
        builder.Streams.Add(("\u0005SummaryInformation", Property(2, "The title")));
        builder.Streams.Add(("\u0005DocumentSummaryInformation", Property(2, "A category")));

        DocumentProperties properties = Read(builder).Properties;

        Assert.Equal("The title", properties.Title);
        Assert.Equal("A category", properties.Category);
    }

    // A property set stream ([MS-OLEPS]) with a code page and one string.
    private static byte[] Property(int id, string value)
    {
        byte[] text = [.. Encoding.Latin1.GetBytes(value), 0];
        byte[] set = new byte[8 + 16 + 8 + 8 + ((text.Length + 3) & ~3)];
        int[] head = [set.Length, 2, 1, 24, id, 32, 2, 1252, 0x1E, text.Length];
        for (int i = 0; i < head.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(4 * i), head[i]);
        }

        text.CopyTo(set, 40);
        byte[] stream = new byte[48];
        BinaryPrimitives.WriteUInt16LittleEndian(stream, 0xFFFE);
        BinaryPrimitives.WriteInt32LittleEndian(stream.AsSpan(24), 1);
        BinaryPrimitives.WriteInt32LittleEndian(stream.AsSpan(44), 48);
        return [.. stream, .. set];
    }
}
