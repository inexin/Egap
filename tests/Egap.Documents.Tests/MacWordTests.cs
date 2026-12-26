using System.Buffers.Binary;
using System.Text;

namespace Egap.Documents.Tests;

/// <summary>
/// Word 4 and 5 for the Macintosh: the 21 test documents Word wrote, read against the RTF they were made from, the
/// wrappers, the Word 6 and Word 98 files that travel in MacBinary, and files that are cut or damaged.
/// </summary>
public sealed class MacWordTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "files", "macword");

    private static string Bin(string name) => Path.Combine(Folder, name + ".bin");

    private static Document Load(string name, out IReadOnlyList<ConversionWarning> warnings) => Document.Load(Bin(name), out warnings);

    private static Document Load(string name) => Load(name, out _);

    // One line per block, runs of one format merged, so that the reader's own cutting of runs does not matter.
    private static string Flatten(Document document, bool withPictures)
    {
        StringBuilder text = new();
        foreach (Section section in document.Sections)
        {
            foreach (Block block in section.Body.Blocks)
            {
                Flatten(block, string.Empty, text, withPictures);
            }
        }

        return text.ToString();
    }

    private static void Flatten(Block block, string indent, StringBuilder text, bool withPictures)
    {
        switch (block)
        {
            case Paragraph paragraph:
                {
                    ResolvedParagraphFormat f = paragraph.GetEffectiveFormat();
                    text.Append(indent).Append("P ").Append((paragraph.Style?.Name ?? string.Empty).ToLowerInvariant())
                        .Append(FormattableString.Invariant($" {f.Alignment} L{f.LeftIndent} R{f.RightIndent} F{f.FirstLineIndent} B{f.SpaceBefore} A{f.SpaceAfter} keep={f.KeepWithNext} break={f.PageBreakBefore}\n"));
                    string pending = string.Empty;
                    string last = string.Empty;
                    foreach (Inline inline in paragraph.Inlines)
                    {
                        switch (inline)
                        {
                            case Run run:
                                ResolvedRunFormat r = run.GetEffectiveFormat();
                                string format = $"{(r.Bold ? "b" : string.Empty)}{(r.Italic ? "i" : string.Empty)} u={r.Underline} s={r.Strikethrough} o={r.Outline} sh={r.Shadow} sc={r.SmallCaps} ac={r.AllCaps} h={r.Hidden} f={r.FontAscii} z={r.Size} c={r.TextColor} p={r.Position} sp={r.Spacing}";
                                if (format != last && pending.Length > 0)
                                {
                                    text.Append(indent).Append("  R ").Append(last).Append(" \"").Append(Escape(pending)).Append("\"\n");
                                    pending = string.Empty;
                                }

                                last = format;
                                pending += run.Text;
                                break;
                            case Footnote note:
                                Close();
                                text.Append(indent).Append("  FOOTNOTE\n");
                                foreach (Block inner in note.Story.Blocks)
                                {
                                    Flatten(inner, indent + "    ", text, withPictures);
                                }

                                break;
                            case Picture picture when withPictures:
                                Close();
                                text.Append(indent).Append(FormattableString.Invariant($"  PICTURE {picture.Width}x{picture.Height}\n"));
                                break;
                        }
                    }

                    Close();
                    void Close()
                    {
                        if (pending.Length > 0)
                        {
                            text.Append(indent).Append("  R ").Append(last).Append(" \"").Append(Escape(pending)).Append("\"\n");
                            pending = string.Empty;
                        }
                    }

                    break;
                }

            case Table table:
                text.Append(indent).Append(FormattableString.Invariant($"TABLE rows={table.Rows.Count} grid={string.Join(",", (table.Grid ?? []).Select(g => g.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)))}\n"));
                foreach (Row row in table.Rows)
                {
                    text.Append(indent).Append(" ROW\n");
                    foreach (Cell cell in row.Cells)
                    {
                        text.Append(indent).Append("  CELL\n");
                        foreach (Block inner in cell.Blocks)
                        {
                            Flatten(inner, indent + "   ", text, withPictures);
                        }
                    }
                }

                break;
        }
    }

    private static string Escape(string text) => text.Replace("\t", "<TAB>", StringComparison.Ordinal).Replace("\r", "<CR>", StringComparison.Ordinal)
        .Replace("\n", "<LF>", StringComparison.Ordinal).Replace("\v", "<VT>", StringComparison.Ordinal).Replace("\f", "<FF>", StringComparison.Ordinal);

    private static string Text(Document document) =>
        string.Join('\n', document.Sections.SelectMany(s => s.Body.Descendants<Paragraph>()).Select(p => p.GetText()));

    public static TheoryData<string, string> BaseDocuments()
    {
        TheoryData<string, string> data = [];
        foreach (string version in new[] { "w4", "w51" })
        {
            foreach (string kind in new[] { "plain", "formats", "paragraphs", "table", "picture-footnote" })
            {
                data.Add(version, kind);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BaseDocuments))]
    public void ReadsWhatItsRtfSourceSays(string version, string kind)
    {
        Document word = Load($"{version}-{kind}");
        Document rtf = Document.Load(Path.Combine(Folder, "source-rtf", kind.Replace('-', '_') + ".rtf"));

        Assert.Equal(DocumentFormatKind.MacWord, word.SourceFormat);
        Assert.Equal(Flatten(rtf, withPictures: false), Flatten(word, withPictures: false));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ReadsThePicturesFrameAndKeepsItsPict(string version)
    {
        Document document = Load($"{version}-picture-footnote", out IReadOnlyList<ConversionWarning> warnings);

        Picture picture = Assert.Single(document.Sections[0].Body.Descendants<Picture>());
        Assert.Equal("image/x-pict", picture.Image.ContentType);
        Assert.Equal(64, picture.Width);
        Assert.Equal(64, picture.Height);
        Assert.Equal(0x0011, BinaryPrimitives.ReadUInt16BigEndian(picture.Image.Bytes.Span[10..]));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PictureDropped && w.Message.Contains("PICT", StringComparison.Ordinal));

        Footnote note = Assert.Single(document.Sections[0].Body.Descendants<Footnote>());
        Assert.Equal(" This is the footnote.", string.Concat(note.Story.Descendants<Run>().Select(r => r.Text)));
        Assert.Equal(10, note.Story.Descendants<Run>().First().GetEffectiveFormat().Size);
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void NamesTheStyleSheetsHeading(string version)
    {
        Document document = Load($"{version}-paragraphs");

        Paragraph heading = document.Sections[0].Body.Descendants<Paragraph>().First();
        Assert.Equal("heading 1", heading.Style?.Name?.ToLowerInvariant());
        ResolvedRunFormat format = heading.Inlines.OfType<Run>().First().GetEffectiveFormat();
        Assert.True(format.Bold);
        Assert.Equal("Geneva", format.FontAscii);
        Assert.Equal(14, format.Size);
        ResolvedParagraphFormat paragraph = heading.GetEffectiveFormat();
        Assert.Equal((12, 3, true), (paragraph.SpaceBefore, paragraph.SpaceAfter, paragraph.KeepWithNext));
    }

    [Fact]
    public void ReadsTheNativeDocument()
    {
        Document document = Load("w51-native");

        Assert.Equal("Native text one.\nSecond line.", Text(document).TrimEnd('\n'));
    }

    [Fact]
    public void ReadsMacRomanTabsAndLineBreaks()
    {
        Document document = Load("w51-plain");

        string text = Text(document);
        Assert.Contains("Mac Roman: \u00E9 \u00FC \u00DF \u2022 \u2122 \u00A9 \u201Cquoted\u201D \u2013 en \u2014 em.", text, StringComparison.Ordinal);
        Assert.Contains("Tab:\tafter tab.", text, StringComparison.Ordinal);
        Assert.Contains("Line one\vline two.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("w4", "The EDITED MIDDLE quick brown fox")]
    [InlineData("w51", "The EDITED MIDDLE quick brown fox")]
    public void ReadsTheEditedDocuments(string version, string edited)
    {
        string text = Text(Load($"{version}-plain-fast"));

        Assert.StartsWith("FAST START Plain text test document.", text, StringComparison.Ordinal);
        Assert.Contains(edited, text, StringComparison.Ordinal);
        Assert.Contains("Mac Roman: FAST MID \u00E9", text, StringComparison.Ordinal);
        Assert.Contains("EDITED END", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ReadsTheEditedTable(string version)
    {
        Document document = Load($"{version}-table-fast");

        Table table = Assert.Single(document.Sections[0].Body.Descendants<Table>());
        Assert.Equal("A2 FAST MID", table.Rows[1].Cells[0].Blocks.OfType<Paragraph>().Single().GetText());
        Assert.Equal("B2 EDITED MIDDLE", table.Rows[1].Cells[1].Blocks.OfType<Paragraph>().Single().GetText());
    }

    [Theory]
    [InlineData("w4-plain")]
    [InlineData("w51-formats")]
    public void ReadsWhateverTheFileIsNamedAndWrapped(string name)
    {
        byte[] wrapped = File.ReadAllBytes(Bin(name));
        Document expected = Load(name);
        byte[] fork = MacWord.MacWordContainer.DataFork(wrapped, out _, out _, out _).ToArray();

        foreach (byte[] bytes in new[] { wrapped, fork, AppleSingle(fork) })
        {
            using MemoryStream stream = new(bytes);
            Assert.Equal(DocumentFormatKind.MacWord, Document.Identify(stream, "report.txt"));
            Document read = Document.Load(new MemoryStream(bytes), out _);
            Assert.Equal(Flatten(expected, false), Flatten(read, false));
        }
    }

    [Theory]
    [InlineData("w6-plain", 2000, DocumentFormatKind.Doc)]
    [InlineData("w6-plain", 5000, DocumentFormatKind.Doc)]
    [InlineData("w98-plain", 2000, DocumentFormatKind.Doc)]
    [InlineData("w98-plain", 5000, DocumentFormatKind.Doc)]
    [InlineData("w51-plain", 2000, DocumentFormatKind.MacWord)]
    [InlineData("w51-plain", 5000, DocumentFormatKind.MacWord)]
    public void ReadsAnAppleSingleFileWhoseDataForkComesAfterAResourceFork(string name, int resourceLength, DocumentFormatKind kind)
    {
        Document expected = Load(name);
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin(name)), out _, out _, out _).ToArray();
        byte[] bytes = AppleSingleAfterResource(fork, resourceLength);

        using MemoryStream stream = new(bytes);
        Assert.Equal(kind, Document.Identify(stream));
        Document read = Document.Load(new MemoryStream(bytes), out _);
        Assert.Equal(kind, read.SourceFormat);
        Assert.Equal(Flatten(expected, false), Flatten(read, false));
    }

    [Fact]
    public void RefusesAnAppleDoubleHeaderFile()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();
        byte[] header = AppleHeader(0x00051607, fork, withFork: false);

        DocumentException error = Assert.Throws<DocumentException>(() => Document.Load(new MemoryStream(header)));

        Assert.Contains("AppleDouble", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x32, "Word 1")]
    [InlineData(0x34, "Word 3")]
    public void SaysWhichOldVersionItDoesNotRead(byte signature, string name)
    {
        byte[] bytes = new byte[1024];
        bytes[0] = 0xFE;
        bytes[1] = signature;

        Assert.Equal(DocumentFormatKind.MacWord, Document.Identify(new MemoryStream(bytes)));
        DocumentException error = Assert.Throws<DocumentException>(() => Document.Load(new MemoryStream(bytes)));

        Assert.Contains(name, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("w6-plain")]
    [InlineData("w98-plain")]
    [InlineData("w98-table-fast")]
    public void Word6AndWord98FilesInMacBinaryAreBinaryWord(string name)
    {
        using FileStream stream = File.OpenRead(Bin(name));

        Assert.Equal(DocumentFormatKind.Doc, Document.Identify(stream));
    }

    public static TheoryData<string> WordForMacFiles()
    {
        TheoryData<string> data = [];
        foreach (string version in new[] { "w6", "w98" })
        {
            foreach (string kind in new[] { "plain", "formats", "paragraphs", "table", "picture-footnote" })
            {
                data.Add($"{version}-{kind}");
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WordForMacFiles))]
    public void Word6AndWord98FilesReadLikeTheirRtfSource(string name)
    {
        string kind = name[(name.IndexOf('-') + 1)..];
        Document word = Load(name);
        Document rtf = Document.Load(Path.Combine(Folder, "source-rtf", kind.Replace('-', '_') + ".rtf"));

        Assert.Equal(DocumentFormatKind.Doc, word.SourceFormat);
        // The RTF reader drops the picture Word 98 keeps, which leaves its character in the text.
        Assert.Equal(Text(rtf).TrimEnd('\n'), Text(word).Replace("\u0001", string.Empty, StringComparison.Ordinal).TrimEnd('\n'));
    }

    [Fact]
    public void AFastSavedWord98FileKeepsItsParagraphFormatChange()
    {
        Document document = Load("w98-prm-fast");

        List<Paragraph> paragraphs = [.. document.Sections[0].Body.Descendants<Paragraph>()];
        Assert.Equal(ParagraphAlignment.Center, paragraphs[1].GetEffectiveFormat().Alignment);
        Assert.Equal(ParagraphAlignment.Left, paragraphs[0].GetEffectiveFormat().Alignment);
    }

    [Theory]
    [InlineData("w4-formats")]
    [InlineData("w51-picture-footnote")]
    [InlineData("w51-table")]
    public void EveryCutOfAFileEndsInAWarningOrAnError(string name)
    {
        byte[] bytes = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin(name)), out _, out _, out _).ToArray();

        for (int length = 0; length < bytes.Length; length += length < 600 ? 7 : 61)
        {
            byte[] cut = bytes[..length];
            try
            {
                Doc.DocReader.ReadMacWord(cut, new DocumentLimits(), out _);
            }
            catch (DocumentException)
            {
            }
        }
    }

    [Theory]
    [InlineData("w4-formats")]
    [InlineData("w51-paragraphs")]
    [InlineData("w51-picture-footnote")]
    [InlineData("w51-table-fast")]
    public void DamagedFilesNeverCrashTheReader(string name)
    {
        byte[] original = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin(name)), out _, out _, out _).ToArray();
        Random random = new(0x4D57);
        for (int round = 0; round < 400; round++)
        {
            byte[] bytes = (byte[])original.Clone();
            int changes = 1 + random.Next(6);
            for (int i = 0; i < changes; i++)
            {
                // Half of the damage lands in the header and the tables, the rest anywhere.
                int at = random.Next(2) == 0 ? random.Next(Math.Min(bytes.Length, 0x200)) : random.Next(bytes.Length);
                bytes[at] = (byte)random.Next(256);
            }

            try
            {
                Document document = Doc.DocReader.ReadMacWord(bytes, new DocumentLimits(), out _);
                Flatten(document, withPictures: true);
            }
            catch (DocumentException)
            {
            }
        }
    }

    [Fact]
    public void ReadsTheCdRomFastSavedFileWhenItIsThere()
    {
        string? folder = Environment.GetEnvironmentVariable("CLASSICMAC_WORD_CORPUS");
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Skip("CLASSICMAC_WORD_CORPUS is not set.");
            return;
        }

        string path = Path.Combine(folder, "Divinty Spell list (MW)");
        if (!File.Exists(path))
        {
            Assert.Skip("The Word 5 sample is not in CLASSICMAC_WORD_CORPUS.");
            return;
        }

        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(132608, bytes.Length);

        // The file's own tables: 46 pieces over 25,562 characters, and 1347 character runs of which 218 are bold (the translated
        // runs carry Word 97's toggle-bold sprm 0x0835 with the value 0x81).
        MacWord.MacWordDocument parsed = MacWord.MacWordParser.Parse(bytes, new DocumentLimits(), new WarningCollector());
        Assert.Equal(46, parsed.Text.Pieces.Count);
        Assert.Equal(25562, parsed.MainLength);
        Assert.Equal(1347, parsed.Chpx.Count);
        int bold = 0;
        for (int i = 0; i < parsed.Chpx.Count; i++)
        {
            bold += parsed.Chpx[i].Block.AsSpan().IndexOf(new byte[] { 0x35, 0x08, 0x81 }) >= 0 ? 1 : 0;
        }

        Assert.Equal(218, bold);

        Document document = Document.Load(new MemoryStream(bytes), out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal(DocumentFormatKind.MacWord, document.SourceFormat);
        Assert.Contains(document.Sections[0].Body.Descendants<Run>(), r => r.GetEffectiveFormat().Bold);
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public void WarnsOfAFastSavesUnreadablePropertyChangeOnlyWhenItsBlockCanHoldOne(int blockLength, bool warns)
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        int fcMac = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x18));
        int text = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x24));

        // A piece table of one piece over the whole text whose property word points at a block, put after the document.
        List<byte> zone = [1, (byte)(blockLength >> 8), (byte)blockLength, .. Enumerable.Repeat((byte)0x7E, blockLength)];
        byte[] table = new byte[4 + 4 + 8];
        BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4), text);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(8), 2);
        BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(10), fcMin);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(14), 0x8000);
        zone.AddRange([2, 0, (byte)table.Length, .. table]);
        byte[] bytes = [.. fork, .. zone];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x40 + (6 * 18)), (uint)fork.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x40 + (6 * 18) + 4), (ushort)zone.Count);

        Document document = Doc.DocReader.ReadMacWord(bytes, new DocumentLimits(), out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal(warns, warnings.Any(w => w.Kind == ConversionWarningKind.FormattingDropped));
        Assert.Equal(Text(Load("w51-plain")), Text(document));
        Assert.True(fcMac > fcMin);
    }

    [Fact]
    public void AStyleWithNoNameDoesNotTakeTheNamesAfterIt()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();

        // A style sheet of three styles: Normal, one with no name of its own, and a named one.
        byte[] names = [0, 0xFF, 4, (byte)'M', (byte)'i', (byte)'n', (byte)'e'];
        byte[] blocks = [1, 0, 1, 1, 1, 2];
        byte[] zone =
        [
            0, 0,
            0, (byte)(names.Length + 2), .. names,
            0, (byte)(blocks.Length + 2), .. blocks,
            0, (byte)(blocks.Length + 2), .. blocks,
            0, 0,
        ];
        byte[] bytes = [.. fork, .. zone];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x40), (uint)fork.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x44), (ushort)zone.Length);

        Document document = Doc.DocReader.ReadMacWord(bytes, new DocumentLimits(), out _);

        Assert.Contains(document.Styles, s => s.Name == "Mine");
    }

    [Fact]
    public void APageBreakIsNotRepeatedOnTheParagraphAfterIt()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));

        // A break in the middle of the first paragraph, inside the run of its properties.
        fork[fcMin + 2] = 0x0C;

        Document document = Doc.DocReader.ReadMacWord(fork, new DocumentLimits(), out _);

        Assert.All(document.Sections.SelectMany(s => s.Body.Descendants<Paragraph>()), p => Assert.False(p.GetEffectiveFormat().PageBreakBefore));
    }

    [Fact]
    public void AutoSpacingNoBorderAndNoShadingAreSaidSoThatAStylesDoNotStay()
    {
        // Line spacing Auto, no top border and shading of 0 percent.
        byte[] sprms = [0x14, 0, 0, 0x1E, 0, 0, 0x38, 2, 0, 0];

        byte[] grpprl = MacWord.MacWordProperties.Paragraph(sprms, out int unknown);

        Assert.Equal(-1, unknown);

        // sprmPDyaLine 240 as a multiple, sprmPBrcTop80 with no line, sprmPShd80 with no pattern.
        Assert.Equal(new byte[] { 0x12, 0x64, 240, 0, 1, 0, 0x24, 0x64, 0, 0, 0, 0, 0x2D, 0x44, 0, 0 }, grpprl);
    }

    // Fast Save property changes. The layout is fitted to real Word 5.0 files; these files are made here, with nothing from them.

    // A Word 5.1 fork saved with Fast Save: the pieces cover the text in the given lengths (the last takes what is left), each with
    // a property word, and the $01 blocks come first.
    private static byte[] FastSaved(byte[] blocks0, byte[][] blocks, params (int Length, ushort Prm)[] pieces)
    {
        byte[] fork = blocks0;
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        int text = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x24));
        List<byte> zone = [];
        foreach (byte[] block in blocks)
        {
            zone.AddRange([1, (byte)(block.Length >> 8), (byte)block.Length, .. block]);
        }

        byte[] table = new byte[4 * (pieces.Length + 1) + (8 * pieces.Length)];
        int at = 0;
        for (int i = 0; i < pieces.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4 * i), at);
            int length = i == pieces.Length - 1 ? text - at : pieces[i].Length;
            int descriptor = (4 * (pieces.Length + 1)) + (8 * i);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(descriptor), 2);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(descriptor + 2), fcMin + at);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(descriptor + 6), pieces[i].Prm);
            at += length;
        }

        BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4 * pieces.Length), text);
        zone.AddRange([2, (byte)(table.Length >> 8), (byte)table.Length, .. table]);
        byte[] bytes = [.. fork, .. zone];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x40 + (6 * 18)), (uint)fork.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x40 + (6 * 18) + 4), (ushort)zone.Count);
        return bytes;
    }

    private static Document ReadFastSaved(byte[][] blocks, out IReadOnlyList<ConversionWarning> warnings, params (int Length, ushort Prm)[] pieces)
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();
        return Doc.DocReader.ReadMacWord(FastSaved(fork, blocks, pieces), new DocumentLimits(), out warnings);
    }

    // The format of the run that holds the character at the given offset of the document's first paragraph.
    private static ResolvedRunFormat FormatAt(Document document, int offset)
    {
        int at = 0;
        foreach (Run run in document.Sections[0].Body.Descendants<Paragraph>().First().Inlines.OfType<Run>())
        {
            at += run.Text.Length;
            if (offset < at)
            {
                return run.GetEffectiveFormat();
            }
        }

        throw new InvalidOperationException("The offset is past the paragraph.");
    }

    [Fact]
    public void AppliesAFastSavesPropertyBlockToThePiecesThatNameIt()
    {
        // Bold toggled against the style, Times, 20 points, and the field $4F holds, which is skipped.
        byte[] block = [0x3C, 0x81, 0x44, 0x00, 0x14, 0x4A, 0x28, 0x4F, 0x02, 0x00, 0x28];
        byte[] other = [0x4A, 0x18, 0x4F, 0x02, 0x00, 0x18];
        Document plain = Load("w51-plain");

        Document document = ReadFastSaved([block, other], out IReadOnlyList<ConversionWarning> warnings, (3, 0x8000), (3, 0x8001), (0, 0));

        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.Equal(Text(plain), Text(document));
        ResolvedRunFormat first = FormatAt(document, 1);
        Assert.True(first.Bold);
        Assert.Equal("Times", first.FontAscii);
        Assert.Equal(20, first.Size);
        Assert.Equal(12, FormatAt(document, 4).Size);
        Assert.Equal(FormatAt(plain, 8).Size, FormatAt(document, 8).Size);
        Assert.False(FormatAt(document, 8).Bold);
    }

    [Fact]
    public void AppliesAFastSavesInlinePropertyWord()
    {
        // The sprm in the high byte and its operand in the low: underline $45 with 1.
        Document plain = Load("w51-plain");
        Document document = ReadFastSaved([], out IReadOnlyList<ConversionWarning> warnings, (4, 0x4501), (0, 0));

        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.NotEqual(FormatAt(plain, 1).Underline, FormatAt(document, 1).Underline);
        Assert.Equal(FormatAt(plain, 6).Underline, FormatAt(document, 6).Underline);
    }

    [Fact]
    public void AppliesAFastSavesParagraphSprmToTheParagraphTheMarkEnds()
    {
        // $10 is the right indent, 640 twips (32 points); the piece is the whole text, so every paragraph mark is in it.
        Document document = ReadFastSaved([[0x10, 0x02, 0x80]], out IReadOnlyList<ConversionWarning> warnings, (0, 0x8000));

        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.All(document.Sections[0].Body.Descendants<Paragraph>(), p => Assert.Equal(32, p.GetEffectiveFormat().RightIndent));
    }

    [Theory]
    [InlineData(new byte[] { 0x80, 0x00 }, 0x8000, false)]          // two bytes: taken to change nothing
    [InlineData(new byte[] { 0x7E, 0x00, 0x00, 0x00 }, 0x8000, true)] // a sprm no reader knows
    [InlineData(new byte[] { 0x3C, 0x81, 0x4A }, 0x8000, true)]       // a sprm with no operand
    [InlineData(new byte[] { 0x3C, 0x81, 0x44, 0x00 }, 0x8000, true)] // a font with half its operand
    [InlineData(new byte[] { 0x4A, 0x18 }, 0x8003, true)]             // a block the file does not have
    [InlineData(new byte[] { 0x4A, 0x18 }, 0x7E01, true)]             // an inline sprm no reader knows
    public void WarnsOfAFastSavePropertyChangeItCannotRead(byte[] block, int prm, bool warns)
    {
        Document plain = Load("w51-plain");

        Document document = ReadFastSaved([block], out IReadOnlyList<ConversionWarning> warnings, (0, (ushort)prm));

        Assert.Equal(warns, warnings.Any(w => w.Kind == ConversionWarningKind.FormattingDropped));
        Assert.Equal(Text(plain), Text(document));
        Assert.Equal(FormatAt(plain, 2).Size, FormatAt(document, 2).Size);
    }

    [Fact]
    public void ReadsAsMuchOfAPropertyBlockAsIsReadable()
    {
        // The size comes first and is applied; the unknown sprm after it ends the block with a warning.
        Document document = ReadFastSaved([[0x4A, 0x28, 0x7E, 0x00]], out IReadOnlyList<ConversionWarning> warnings, (0, 0x8000));

        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.Equal(20, FormatAt(document, 2).Size);
    }

    [Fact]
    public void FormattingPagesThatOverlapGiveNoMoreRunsThanTheFileHasBytes()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();

        // Many distinct pages whose runs all span the whole file, each over a filler of paragraph marks: read as they stand, every
        // run would be scanned over the whole file and give a run for each mark.
        const int Pages = 8;
        int first = (fork.Length + 511) / 512;
        byte[] bytes = new byte[(first + Pages) * 512];
        fork.CopyTo(bytes, 0);
        for (int p = 0; p < Pages; p++)
        {
            Span<byte> page = bytes.AsSpan((first + p) * 512, 512);
            page.Fill(0x0D);
            for (int i = 0; i < 101; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(page[(4 * i)..], i % 2 == 0 ? 0u : 0xFFFFFFFFu);
            }

            page[(4 * 101)..510].Clear();
            page[511] = 100;
        }

        byte[] table = new byte[(4 * (Pages + 1)) + (2 * Pages)];
        for (int p = 0; p < Pages; p++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4 * p), (uint)(p * 512));
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan((4 * (Pages + 1)) + (2 * p)), (ushort)(first + p));
        }

        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4 * Pages), (uint)(Pages * 512));
        table.CopyTo(bytes, fork.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x40 + (6 * 10)), (uint)fork.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x40 + (6 * 10) + 4), (ushort)table.Length);

        MacWord.MacWordDocument parsed = MacWord.MacWordParser.Parse(bytes, new DocumentLimits(), new WarningCollector());

        Assert.True(parsed.Papx.Count <= bytes.Length, $"{parsed.Papx.Count} paragraph runs from {bytes.Length} bytes");
    }

    [Fact]
    public void AllocatesNoMorePerParagraphThanTheBinaryWordReader()
    {
        byte[] mac = File.ReadAllBytes(Bin("w51-paragraphs"));
        byte[] doc = File.ReadAllBytes(Bin("w98-paragraphs"));
        int macParagraphs = Document.Load(new MemoryStream(mac)).Sections[0].Body.Descendants<Paragraph>().Count();
        int docParagraphs = Document.Load(new MemoryStream(doc)).Sections[0].Body.Descendants<Paragraph>().Count();

        // Warm up, then take the least of a few runs, which is what the code allocates and not what the runtime did meanwhile.
        long macBytes = Allocated(mac);
        long docBytes = Allocated(doc);

        Assert.True(
            macBytes / macParagraphs <= docBytes / docParagraphs,
            $"Word for the Macintosh allocates {macBytes / macParagraphs} bytes a paragraph, binary Word {docBytes / docParagraphs}.");
    }

    private static long Allocated(byte[] bytes)
    {
        long least = long.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Document.Load(new MemoryStream(bytes), out _);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }

    // An AppleSingle with the data fork after a resource fork of the given length, as writers that put the resource fork first make.
    private static byte[] AppleSingleAfterResource(byte[] fork, int resourceLength)
    {
        int finderAt = 26 + (12 * 3);
        int resourceAt = finderAt + 32;
        int dataAt = resourceAt + resourceLength;
        byte[] bytes = new byte[dataAt + fork.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0x00051600);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 0x00020000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24), 3);
        uint[,] entries = { { 9, (uint)finderAt, 32 }, { 2, (uint)resourceAt, (uint)resourceLength }, { 1, (uint)dataAt, (uint)fork.Length } };
        for (int i = 0; i < 3; i++)
        {
            for (int k = 0; k < 3; k++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(26 + (12 * i) + (4 * k)), entries[i, k]);
            }
        }

        "WDBNMSWD"u8.CopyTo(bytes.AsSpan(finderAt));
        fork.CopyTo(bytes.AsSpan(dataAt));
        return bytes;
    }

    private static byte[] AppleSingle(byte[] fork) => AppleHeader(0x00051600, fork, withFork: true);

    // An AppleSingle (or AppleDouble) with a Finder-info entry that names the type and the data fork when it has one.
    private static byte[] AppleHeader(uint magic, byte[] fork, bool withFork)
    {
        int entries = withFork ? 2 : 1;
        int finderAt = 26 + (12 * entries);
        int dataAt = finderAt + 32;
        byte[] bytes = new byte[dataAt + (withFork ? fork.Length : 0)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, magic);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 0x00020000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24), (ushort)entries);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(26), 9);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(30), (uint)finderAt);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(34), 32);
        "WDBNMSWD"u8.CopyTo(bytes.AsSpan(finderAt));
        if (withFork)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(38), 1);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(42), (uint)dataAt);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(46), (uint)fork.Length);
            fork.CopyTo(bytes.AsSpan(dataAt));
        }

        return bytes;
    }

    // ---- Page layout ----
    // The layout rules are fitted to the corpus of Word 4 and 5 documents (word-mac.md); the files here are made in this class.

    private static byte[] PlainFork() => MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-plain")), out _, out _, out _).ToArray();

    private static void SetZone(byte[] bytes, int index, int fc, int size)
    {
        int at = index < 20 ? 0x40 + (6 * index) : 0xBC + (6 * (index - 20));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), (uint)fc);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at + 4), (ushort)size);
    }

    // The characters of the plain document's first paragraph, with its mark.
    private static int FirstParagraphLength(byte[] fork)
    {
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        return Array.IndexOf(fork, (byte)'\r', fcMin) - fcMin + 1;
    }

    // The plain document with its page setup words (height, width, top, left, bottom, right, gutter and tab), its sections
    // (the end of each and its properties' sprms), the header text and the places of its stories.
    private static byte[] WithLayout(byte[] fork, ushort[]? page, (int End, byte[] Sprms)[]? sections, byte[]? header = null, int[]? stories = null)
    {
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        int text = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x24));
        List<byte> tail = [];
        int baseAt = fork.Length;
        byte[] bytes = [.. fork];
        if (page is not null)
        {
            int zone15 = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(0x40 + (6 * 15)));
            for (int i = 0; i < page.Length; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(zone15 + (2 * i)), page[i]);
            }
        }

        int headerAt = baseAt;
        if (header is not null)
        {
            tail.AddRange(header);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0x2C), Math.Max(0, header.Length - 2));
        }

        List<(int Zone, int At, int Size)> zones = [];
        if (sections is not null)
        {
            int[] places = new int[sections.Length];
            for (int i = 0; i < sections.Length; i++)
            {
                places[i] = baseAt + tail.Count;
                tail.Add((byte)sections[i].Sprms.Length);
                tail.AddRange(sections[i].Sprms);
            }

            byte[] plc = new byte[(4 * (sections.Length + 1)) + (6 * sections.Length)];
            for (int i = 0; i < sections.Length; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(plc.AsSpan(4 * (i + 1)), sections[i].End);
                BinaryPrimitives.WriteUInt32BigEndian(plc.AsSpan((4 * (sections.Length + 1)) + (6 * i) + 2), (uint)places[i]);
            }

            zones.Add((4, baseAt + tail.Count, plc.Length));
            tail.AddRange(plc);
        }

        if (stories is not null)
        {
            byte[] plc = new byte[4 * stories.Length];
            for (int i = 0; i < stories.Length; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(plc.AsSpan(4 * i), stories[i]);
            }

            zones.Add((8, baseAt + tail.Count, plc.Length));
            tail.AddRange(plc);
        }

        if (header is not null)
        {
            // A Fast Save's piece table puts the header text, which lies past the end of the file's text, after the notes.
            byte[] table = new byte[(4 * 3) + (8 * 2)];
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4), text);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(8), text + header.Length);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(12), 2);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(14), fcMin);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(20), 2);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(22), headerAt);
            byte[] zone18 = [2, 0, (byte)table.Length, .. table];
            zones.Add((18, baseAt + tail.Count, zone18.Length));
            tail.AddRange(zone18);
        }

        bytes = [.. bytes, .. tail];
        foreach ((int zone, int at, int size) in zones)
        {
            SetZone(bytes, zone, at, size);
        }

        return bytes;
    }

    private static Document ReadLayout(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => Doc.DocReader.ReadMacWord(bytes, new DocumentLimits(), out warnings);

    private static string StoryText(HeaderFooter story) => string.Concat(story.Descendants<Run>().Select(r => r.Text));

    [Fact]
    public void ThePageSetupComesFromTheDocumentProperties()
    {
        byte[] fork = WithLayout(PlainFork(), [11880, 16820, 1000, 900, 1100, 800, 100, 360], null);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        PageSetup setup = document.Sections[0].PageSetup;
        Assert.Empty(warnings);
        Assert.Equal(841, setup.PageWidth);
        Assert.Equal(594, setup.PageHeight);
        Assert.Equal(PageOrientation.Landscape, setup.Orientation);
        Assert.Equal((50, 55, 45, 40, 5), (setup.MarginTop, setup.MarginBottom, setup.MarginLeft, setup.MarginRight, setup.Gutter));
        Assert.Equal(18, document.Settings.DefaultTabStop);
    }

    [Fact]
    public void TheWordsOfAPlainDocumentGiveALetterPageWithTheDefaultMargins()
    {
        PageSetup setup = Load("w51-plain").Sections[0].PageSetup;

        Assert.Equal((612, 792), (setup.PageWidth, setup.PageHeight));
        Assert.Equal((72, 72, 90, 90), (setup.MarginTop, setup.MarginBottom, setup.MarginLeft, setup.MarginRight));
    }

    [Fact]
    public void SectionsTakeTheirOwnColumnsAndBreaks()
    {
        byte[] plain = PlainFork();
        int first = FirstParagraphLength(plain);
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] fork = WithLayout(plain, null,
        [
            (first, [0x75, 0x00, 0x77, 0x00, 0x02, 0x78, 0x01, 0x68]),
            (text, [0x75, 0x01, 0x76, 0x01, 0x83, 0x02, 0xD0]),
        ]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Empty(warnings);
        Assert.Equal(2, document.Sections.Count);
        PageSetup one = document.Sections[0].PageSetup;
        PageSetup two = document.Sections[1].PageSetup;
        Assert.Equal((SectionStart.Continuous, 3, 18), (one.SectionStart, one.ColumnCount, one.ColumnSpacing));
        Assert.Equal((SectionStart.NewColumn, true, 36), (two.SectionStart, two.DifferentFirstPage, two.HeaderDistance));
        Assert.Equal("Plain text test document.", document.Sections[0].Body.Descendants<Paragraph>().Single().GetText());
    }

    [Fact]
    public void HeadersAndFootersAreTheStoriesTheSectionFlagsName()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        // An odd header and an odd footer (bits 1 and 3), each with its paragraph mark and one that ends the story, then the
        // story that no section uses; the page number is $02.
        byte[] header = [.. "Head\r\r"u8, .. "Page \x02\r\r"u8, .. "\r\r\r"u8];
        byte[] fork = WithLayout(plain, null, [(text, [0x80, 0x0A])], header, [0, 6, 13, 16]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Empty(warnings);
        Section section = document.Sections.Single();
        HeaderFooter head = section.HeadersFooters.Single(h => h.Kind == HeaderFooterKind.HeaderPrimary);
        HeaderFooter foot = section.HeadersFooters.Single(h => h.Kind == HeaderFooterKind.FooterPrimary);
        Assert.Equal(2, section.HeadersFooters.Count);
        Assert.Equal("Head", StoryText(head));
        Assert.Equal("Page PAGE1", StoryText(foot));
        Assert.Single(foot.Descendants<FieldStart>());
        Assert.Equal(FieldKind.Page, foot.Descendants<FieldStart>().Single().GetField()!.Kind);
        Assert.False(document.Settings.EvenAndOddHeaders);
    }

    [Fact]
    public void AllSixKindsOfHeaderAndFooterAreRead()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] header = [.. "a\r\rb\r\rc\r\rd\r\re\r\rf\r\r"u8, .. "\r\r\r"u8];
        byte[] fork = WithLayout(plain, null, [(text, [0x76, 0x01, 0x80, 0x3F])], header, [0, 3, 6, 9, 12, 15, 18, 21]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Empty(warnings);
        Section section = document.Sections.Single();
        Assert.Equal(
            "HeaderEven=a HeaderPrimary=b FooterEven=c FooterPrimary=d HeaderFirst=e FooterFirst=f",
            string.Join(' ', new[] { HeaderFooterKind.HeaderEven, HeaderFooterKind.HeaderPrimary, HeaderFooterKind.FooterEven, HeaderFooterKind.FooterPrimary, HeaderFooterKind.HeaderFirst, HeaderFooterKind.FooterFirst }
                .Select(k => $"{k}={StoryText(section.HeadersFooters.Single(h => h.Kind == k))}")));
        Assert.True(document.Settings.EvenAndOddHeaders);
        Assert.True(section.PageSetup.DifferentFirstPage);
    }

    [Fact]
    public void AutomaticPageNumbersGoWhereTheSectionPutsThem()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] fork = WithLayout(plain, null, [(text, [0x79, 0x01, 0x7B, 0x39, 0xA8, 0x7C, 0x18, 0xF6])]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Empty(warnings);
        HeaderFooter footer = document.Sections[0].HeadersFooters.Single();
        Assert.Equal(HeaderFooterKind.FooterPrimary, footer.Kind);
        Assert.Equal(FieldKind.Page, footer.Descendants<FieldStart>().Single().GetField()!.Kind);
        Paragraph number = footer.Descendants<Paragraph>().Single();
        Assert.Equal(ParagraphAlignment.Right, number.Format.Alignment);
        Assert.Equal((10440 - (12240 - 6390)) / 20.0, number.Format.RightIndent);
    }

    [Fact]
    public void AHeaderTableThatDoesNotFitTheSectionsLeavesTheHeadersOutWithAWarning()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] header = [.. "Head\r\r"u8, .. "\r\r\r"u8];
        byte[] fork = WithLayout(plain, null, [(text, [0x80, 0x0A])], header, [0, 6, 9]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Empty(document.Sections[0].HeadersFooters);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped && w.Message.Contains("headers and footers", StringComparison.Ordinal));
        Assert.Equal(Text(Load("w51-plain")), Text(document));
    }

    [Fact]
    public void ADamagedPageSetupGivesAWarningAndTheDefault()
    {
        byte[] fork = WithLayout(PlainFork(), [0, 0, 0, 0, 0, 0, 0, 0], null);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains(warnings, w => w.Message.Contains("page size", StringComparison.Ordinal));
        Assert.Equal(612, document.Sections[0].PageSetup.PageWidth);
    }

    [Fact]
    public void ASectionPropertyThatIsNotKnownKeepsTheOnesBeforeIt()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] fork = WithLayout(plain, null, [(text, [0x77, 0x00, 0x01, 0x6E, 0x00])]);

        Document document = ReadLayout(fork, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal(2, document.Sections[0].PageSetup.ColumnCount);
        Assert.Contains(warnings, w => w.Message.Contains("section", StringComparison.Ordinal));
    }

    [Fact]
    public void APageBreakInsideTheTextBreaksThePage()
    {
        byte[] fork = PlainFork();
        int fcMin = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        fork[Array.IndexOf(fork, (byte)'\r', fcMin)] = 0x0C;

        Document document = ReadLayout(fork, out _);

        Assert.Single(document.Sections);
        Assert.Single(document.Sections[0].Body.Descendants<Break>(), b => b.Kind == BreakKind.Page);
    }

    [Fact]
    public void ALayoutThatIsDamagedInAnyByteNeverThrowsAnythingButADocumentException()
    {
        byte[] plain = PlainFork();
        int text = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0x24));
        byte[] header = [.. "Head\r\r"u8, .. "Page \x02\r\r"u8, .. "\r\r\r"u8];
        byte[] good = WithLayout(plain, [15840, 12240, 1440, 1800, 1440, 1800, 0, 720], [(text / 2, [0x75, 0x00, 0x77, 0x00, 0x01]), (text, [0x80, 0x0A, 0x79, 0x01, 0x7B, 0x01, 0x02, 0x7C, 0x03, 0x04])], header, [0, 6, 13, 16]);

        Random random = new(7);
        for (int i = good.Length - 260; i < good.Length; i++)
        {
            byte[] damaged = [.. good];
            damaged[i] ^= (byte)random.Next(1, 256);
            try
            {
                ReadLayout(damaged, out _);
            }
            catch (DocumentException)
            {
            }
        }

        // And the zones' own places, which are the first bytes of each.
        for (int at = 0x40; at < 0xC0; at++)
        {
            byte[] damaged = [.. good];
            damaged[at] ^= 0xFF;
            try
            {
                ReadLayout(damaged, out _);
            }
            catch (DocumentException)
            {
            }
        }
    }

    [Fact]
    public void FootnoteTextsAreEachReadOnce()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-picture-footnote")), out _, out _, out _).ToArray();
        int note = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x28));

        // Twenty references, whose texts go back and forth between the start and the end of the footnotes' text.
        const int Count = 20;
        byte[] references = new byte[(4 * (Count + 1)) + (2 * Count)];
        byte[] texts = new byte[4 * (Count + 1)];
        for (int i = 0; i <= Count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(references.AsSpan(4 * i), i);
            BinaryPrimitives.WriteInt32BigEndian(texts.AsSpan(4 * i), i % 2 == 0 ? 0 : note);
        }

        byte[] bytes = [.. fork, .. references, .. texts];
        SetZone(bytes, 2, fork.Length, references.Length);
        SetZone(bytes, 3, fork.Length + references.Length, texts.Length);

        Document document = ReadLayout(bytes, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Single(document.Descendants<Footnote>());
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void EmptyStandardStyleSlotsAreNotStyles()
    {
        // Two standard slots before Normal, both empty, then Normal (Geneva 20) and a style of the user's, number 1.
        static byte[] Part(params byte[] content) => [(byte)((content.Length + 2) >> 8), (byte)(content.Length + 2), .. content];
        byte[] normal = [5, 0x00, 0x18, 0x00, 0x03, 0x28];
        byte[] sheet =
        [
            0, 2,
            .. Part([0, 0, 0, 4, .. "Mine"u8]),
            .. Part([0xFF, 0xFF, .. normal, 0]),
            .. Part(0xFF, 0xFF, 7, 0, 0, 0, 0, 0, 0, 0, 7, 1, 0, 0, 0, 0, 0, 0),
        ];
        byte[] fork = PlainFork();
        byte[] bytes = [.. fork, .. sheet];
        SetZone(bytes, 0, fork.Length, sheet.Length);

        Document document = ReadLayout(bytes, out _);

        Assert.Equal(["Normal", "Mine"], document.Styles.OfType<ParagraphStyle>().Select(s => s.Name));
        Assert.Equal(20, document.Sections[0].Body.Descendants<Paragraph>().First().Inlines.OfType<Run>().First().GetEffectiveFormat().Size);
    }

    [Fact]
    public void CharactersNamingOnePictureRecordShareItsBytes()
    {
        byte[] fork = MacWord.MacWordContainer.DataFork(File.ReadAllBytes(Bin("w51-picture-footnote")), out _, out _, out _).ToArray();
        int start = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x14));
        int text = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(0x24));
        int picture = Array.IndexOf(fork, (byte)1, start) - start;

        // A piece table over the main text that names the picture character's byte twice.
        int[] cps = [0, picture + 1, picture + 2, text + 1];
        int[] places = [start, start + picture, start + picture + 1];
        byte[] table = new byte[(4 * cps.Length) + (8 * places.Length)];
        for (int i = 0; i < cps.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(4 * i), cps[i]);
        }

        for (int i = 0; i < places.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan((4 * cps.Length) + (8 * i)), 2);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan((4 * cps.Length) + (8 * i) + 2), places[i]);
        }

        byte[] zone = [2, 0, (byte)table.Length, .. table];
        byte[] bytes = [.. fork, .. zone];
        SetZone(bytes, 18, fork.Length, zone.Length);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0x24), text + 1);

        List<Picture> pictures = [.. ReadLayout(bytes, out _).Sections[0].Body.Descendants<Picture>()];

        Assert.Equal(2, pictures.Count);
        Assert.Same(pictures[0].Image, pictures[1].Image);
    }

    [Fact]
    public void CharacterSpacingIsInSixteenthsOfAPoint()
    {
        // Flags, the byte that says which properties follow (spacing), the font, the size, the position and the spacing.
        byte[] grpprl = MacWord.MacWordProperties.Character([0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 48], _ => 0, picture: false);

        Assert.Equal(60, BinaryPrimitives.ReadInt16LittleEndian(grpprl.AsSpan(grpprl.Length - 2)));
        Assert.Equal(0x8840, BinaryPrimitives.ReadUInt16LittleEndian(grpprl.AsSpan(grpprl.Length - 4)));
    }
}
