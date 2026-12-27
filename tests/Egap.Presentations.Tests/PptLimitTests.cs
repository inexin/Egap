using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Doc;

namespace Egap.Presentations.Tests;

/// <summary>What the PPT reader reads once, counts against a limit or leaves out.</summary>
public sealed class PptLimitTests
{
    private const string Namespaces = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    private static PptBuilder OneSlide()
    {
        PptBuilder builder = new();
        builder.Slides.Add(("Title", "Body"));
        return builder;
    }

    private static Presentation Load(PptBuilder builder, DocumentLimits? limits = null) =>
        Presentation.Load(new MemoryStream(builder.Build()), new PresentationLoadOptions { Limits = limits ?? new DocumentLimits() });

    private static string SlideXml(Presentation deck, string part = "ppt/slides/slide1.xml")
    {
        using MemoryStream saved = new();
        deck.Save(saved);
        return PptxBuilder.Entry(saved.ToArray(), part);
    }

    [Fact]
    public void TheRecordAPictureEntryHoldsIsAPictureOnly()
    {
        // Picture entries (OfficeArtFBSE) one inside the other: only the outer one is read as an entry.
        const int Levels = 100;
        byte[] pictures = new byte[Levels * 44];
        for (int i = 0; i < Levels; i++)
        {
            PptBuilder.Record(0xF007, new byte[36], 6, 2).CopyTo(pictures, i * 44);
            BinaryPrimitives.WriteInt32LittleEndian(pictures.AsSpan((i * 44) + 4), pictures.Length - (i * 44) - 8);
        }

        CountingDecryptor decryptor = new();
        Ppt.PptCrypt.DecryptPictures(pictures, decryptor);
        Assert.InRange(decryptor.Runs, 1, 20);
    }

    [Fact]
    public void PicturesInflatingBeyondTheRatioLimitAreRefused()
    {
        // A deflated EMF of 2 MB of zeros, in a file of a few KB.
        using MemoryStream deflated = new();
        using (ZLibStream deflater = new(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflater.Write(new byte[2 << 20]);
        }

        byte[] header = new byte[34];
        BinaryPrimitives.WriteInt32LittleEndian(header, 2 << 20);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), (int)deflated.Length);
        PptBuilder builder = OneSlide();
        builder.Picture = [0];
        builder.PictureRecord = PptBuilder.Record(0xF01A, [.. new byte[16], .. header, .. deflated.ToArray()], 0x3D4);

        Assert.Single(Load(builder).Slides);
        Assert.Throws<DocumentLimitException>(() => Load(builder, new DocumentLimits { MaxCompressionRatio = 10 }));
    }

    [Fact]
    public void ASlideOrMasterListedAgainIsReadOnce()
    {
        PptBuilder builder = OneSlide();
        builder.Entries = 3;
        Presentation deck = Load(builder);

        Assert.Single(deck.Slides);
        Assert.Single(deck.SlideMasters);
    }

    [Fact]
    public void RoundTripPartsShareTheTotalSizeLimit()
    {
        PptBuilder builder = OneSlide();
        byte[] filler = [.. Enumerable.Range(0, 600_000).Select(i => (byte)(i * 7 % 251))];
        byte[] package = Package(RoundShape("<a:prstGeom prst=\"rect\"/>"), "", ("drs/filler.bin", filler));
        builder.Shapes.Add(Shape(20, [], (0x3A9, package)));
        builder.Shapes.Add(Shape(21, [], (0x3A9, package)));

        Slide slide = Load(builder, new DocumentLimits { MaxTotalSize = 1_000_000 }).Slides[0];

        // The first fits and gives its shape; the second's binary records stand in.
        Assert.Single(slide.Shapes, s => s.Name == "Round");
        Assert.Equal(5, slide.Shapes.Count);
    }

    [Fact]
    public void ARoundTripPartsRelationshipsAreReadOnce()
    {
        const int Pictures = 300;
        PptBuilder builder = OneSlide();
        string blips = string.Concat(Enumerable.Range(0, Pictures).Select(i => $"<a:blip r:embed=\"r{i}\"/>"));
        string relationships = string.Concat(Enumerable.Range(0, Pictures).Select(i => Relationship("r" + i, "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", "../media/image.png")));
        builder.Shapes.Add(Shape(20, [], (0x3A9, Package(RoundShape(blips), relationships, ("media/image.png", Convert.FromBase64String(PptxBuilder.PngBase64))))));
        byte[] file = builder.Build();

        long before = GC.GetAllocatedBytesForCurrentThread();
        Presentation deck = Presentation.Load(new MemoryStream(file));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains(deck.Slides[0].Shapes, s => s.Name == "Round");
        Assert.InRange(allocated, 0, 40_000_000);
    }

    [Fact]
    public void RoundTripXmlNestedPastTheDepthLimitIsLeftToTheBinaryRecords()
    {
        string deep = string.Concat(Enumerable.Repeat("<a:x>", 1100)) + string.Concat(Enumerable.Repeat("</a:x>", 1100));
        PptBuilder builder = OneSlide();
        builder.Shapes.Add(Shape(20, [], (0x3A9, Package(RoundShape(deep)))));
        builder.MasterRecords = PptBuilder.Record(0x040E, Package($"<a:theme {Namespaces} name=\"Deep\">{deep}</a:theme>"));

        Presentation deck = Load(builder);

        Assert.DoesNotContain(deck.Slides[0].Shapes, s => s.Name == "Round");
        Assert.Equal(4, deck.Slides[0].Shapes.Count);
        Assert.DoesNotContain("name=\"Deep\"", SlideXml(deck, "ppt/theme/theme1.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public void TextManyShapesNameCountsForEachOfThem()
    {
        PptBuilder builder = OneSlide();
        builder.Outline = [.. PptBuilder.Record(0x0F9F, Ints(1)), .. Chars(new string('a', 10_000))];
        for (int i = 0; i < 40; i++)
        {
            builder.Shapes.Add(Shape(20 + i, PptBuilder.Container(0xF00D, PptBuilder.Record(0x0F9E, Ints(0)))));
        }

        // 640 elements in all.
        DocumentLimitException error = Assert.Throws<DocumentLimitException>(() => Load(builder, new DocumentLimits { MaxEntries = 10 }));
        Assert.Contains("elements", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The slides' settings (HeadersFootersContainer 3) showing <paramref name="footer"/>.</summary>
    private static byte[] Footer(string footer) => PptBuilder.Container(0x0FD9, 3,
        PptBuilder.Record(0x0FDA, [13, 0, 0x20, 0]), PptBuilder.Record(0x0FBA, Encoding.Unicode.GetBytes(footer), 2));

    [Fact]
    public void ALongFooterIsCutAndCountsWhereverItStands()
    {
        const int Places = 10_000;
        PptBuilder builder = OneSlide();
        byte[] fields = [.. Enumerable.Range(0, Places).SelectMany(i => PptBuilder.Record(0x0FFA, Ints(i)))];
        builder.Shapes.Add(Shape(20, PptBuilder.Container(0xF00D, PptBuilder.Record(0x0F9F, Ints(4)), Chars(new string('*', Places)), fields)));
        builder.Records = (Footer(new string('f', 100_000)), []);

        DocumentLimitException error = Assert.Throws<DocumentLimitException>(() => Load(builder, new DocumentLimits { MaxEntries = 250 }));
        Assert.Contains("elements", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFooterInSavedDrawingMlIsItsTextNotAField()
    {
        const string Body = "<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>stand-in</a:t></a:r></a:p></p:txBody></p:sp>";
        PptBuilder builder = OneSlide();
        builder.Shapes.Add(Shape(20, PptBuilder.Container(0xF00D, PptBuilder.Record(0x0F9F, Ints(4)), Chars("*"), PptBuilder.Record(0x0FFA, Ints(0))),
            (0x3A9, Package(RoundShape("").Replace("</p:sp>", Body, StringComparison.Ordinal)))));
        builder.Records = (Footer(new string('f', 300)), []);

        XElement shape = Load(builder).Slides[0].Shapes.Single(s => s.Name == "Round").Element;

        Assert.DoesNotContain(shape.Descendants(), e => e.Name.LocalName == "fld");
        Assert.Equal(new string('f', 255), string.Concat(shape.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
    }

    [Theory]
    [InlineData('\r')]
    [InlineData('\v')]
    public void ParagraphsAndLineBreaksCount(char separator)
    {
        PptBuilder builder = new();
        builder.Slides.Add(("Title", new string(separator, 1000)));

        Assert.Single(Load(builder).Slides);
        Assert.Throws<DocumentLimitException>(() => Load(builder, new DocumentLimits { MaxEntries = 10 }));
    }

    // Decoding the picture for each shape took seconds; its size is read once. The pixels are outside the managed heap,
    // so only the clock sees a decode.
    [Fact]
    [Trait("Category", "Timing")]
    public void APatternsPictureIsDecodedOnlyWhenItIs8By8()
    {
        PptBuilder builder = OneSlide();
        builder.Picture = GrayPng(5000, 5000);
        for (int i = 0; i < 100; i++)
        {
            // fillType pattern, fillBlip the deck's picture.
            builder.Shapes.Add(Shape(20 + i, [], options: [(0x180, 1), (0x4186, 1)]));
        }

        byte[] file = builder.Build();
        Stopwatch watch = Stopwatch.StartNew();
        Presentation.Load(new MemoryStream(file));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
    }

    [Fact]
    public void AGroupWhoseGridIsFarLargerThanItsCellsStaysAGroup()
    {
        PptBuilder builder = OneSlide();
        builder.Shapes.Add(DiagonalTable(40));

        Assert.IsType<GroupShape>(Load(builder).Slides[0].Shapes[^1]);
    }

    [Fact]
    public void ATablesGridPlacesCountAsElements()
    {
        PptBuilder builder = OneSlide();
        builder.Shapes.Add(DiagonalTable(10));

        Assert.IsNotType<GroupShape>(Load(builder).Slides[0].Shapes[^1]);
        Assert.Throws<DocumentLimitException>(() => Load(builder, new DocumentLimits { MaxEntries = 5 }));
    }

    [Theory]
    [InlineData("See example.com for more", 4, 15, "See |[example.com]| for more")]
    [InlineData("Home page of the team", 0, 4, "[Home]| page of the team")]
    [InlineData("one two", 4, 7, "one |[two]")]
    public void ALinkCoversJustItsCharacters(string text, int start, int end, string runs)
    {
        PptBuilder builder = OneSlide();
        builder.Records = (PptBuilder.Container(0x0409, PptBuilder.Record(0x040A, Ints(2)), PptBuilder.Container(
            0x0FD7, PptBuilder.Record(0x0FD3, Ints(1)), PptBuilder.Record(0x0FBA, Encoding.Unicode.GetBytes("http://example.com/"), 1))), []);
        byte[] interactive = PptBuilder.Container(0x0FF2, PptBuilder.Record(0x0FF3, [.. Ints(0, 1), 4, 0, 0, 0, 8, 0, 0, 0]));
        builder.Shapes.Add(Shape(20, PptBuilder.Container(0xF00D, PptBuilder.Record(0x0F9F, Ints(4)), Chars(text), interactive, PptBuilder.Record(0x0FDF, Ints(start, end)))));

        string shape = SlideXml(Load(builder)).Split("<p:sp>")[^1];

        Assert.Equal(runs, string.Join('|', Regex.Matches(shape, "<a:r>.*?</a:r>", RegexOptions.Singleline).Select(m =>
        {
            string content = Regex.Match(m.Value, "<a:t[^>]*>(.*?)</a:t>").Groups[1].Value;
            return m.Value.Contains("hlinkClick", StringComparison.Ordinal) ? $"[{content}]" : content;
        })));
    }

    [Fact]
    public void ASecondFormulaOfAnAnimationValueReplacesTheFirst()
    {
        byte[] values = PptBuilder.Container(0xF13F, PptBuilder.Record(0xF143, Ints(0)), PptBuilder.Variant(1, "first"), PptBuilder.Variant(1, "second"));
        byte[] animate = PptBuilder.Container(0xF12B, PptBuilder.Record(0xF134, Ints(1, 0x18, 0)), values, PptBuilder.Behavior(4, 0, "ppt_x"));
        byte[] behavior = PptBuilder.TimeNode(3, 500, [], [], animate);
        byte[] tree = PptBuilder.TimeNode(0, -1, [], [], PptBuilder.TimeNode(1, null, [], [], PptBuilder.TimeNode(0, null, [], [], behavior)));
        PptBuilder builder = OneSlide();
        builder.Records = ([], PptBuilder.Container(0x1388, PptBuilder.Container(0x138A, PptBuilder.Record(0x0FBA, Encoding.Unicode.GetBytes("___PPT10")), PptBuilder.Record(0x138B, tree))));

        string xml = SlideXml(Load(builder));

        Assert.Contains("fmla=\"second\"", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("fmla=\"first\"", xml, StringComparison.Ordinal);
    }

    /// <summary>A black 8-bit grayscale PNG.</summary>
    private static byte[] GrayPng(int width, int height)
    {
        using MemoryStream data = new();
        using (ZLibStream zlib = new(data, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[width + 1];
            for (int y = 0; y < height; y++)
            {
                zlib.Write(row);
            }
        }

        static byte[] Chunk(string type, byte[] body)
        {
            byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. body];
            uint crc = uint.MaxValue;
            foreach (byte b in typed)
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
                }
            }

            byte[] chunk = new byte[typed.Length + 8];
            BinaryPrimitives.WriteInt32BigEndian(chunk, body.Length);
            typed.CopyTo(chunk, 4);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(typed.Length + 4), ~crc);
            return chunk;
        }

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        return [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, .. Chunk("IHDR", header), .. Chunk("IDAT", data.ToArray()), .. Chunk("IEND", [])];
    }

    private static byte[] Ints(params int[] values) => [.. values.SelectMany(BitConverter.GetBytes)];

    private static byte[] Chars(string text) => PptBuilder.Record(0x0FA0, Encoding.Unicode.GetBytes(text));

    /// <summary>A rectangle with its text box and option table ([MS-ODRAW] 2.3.1); complex values follow the fixed entries.</summary>
    private static byte[] Shape(int spid, byte[] textbox, (int Id, byte[] Data)? complex = null, (int Id, int Value)[]? options = null)
    {
        using MemoryStream table = new();
        foreach ((int id, int value) in options ?? [])
        {
            table.Write([.. BitConverter.GetBytes((ushort)id), .. Ints(value)]);
        }

        if (complex is { } property)
        {
            table.Write([.. BitConverter.GetBytes((ushort)(property.Id | 0x8000)), .. Ints(property.Data.Length), .. property.Data]);
        }

        int count = (options?.Length ?? 0) + (complex is null ? 0 : 1);
        return PptBuilder.Container(
            0xF004,
            PptBuilder.Record(0xF00A, Ints(spid, 0xA00), 1, 2),
            PptBuilder.Record(0xF00B, table.ToArray(), count, 3),
            PptBuilder.Record(0xF010, [.. new short[] { 300, 300, 3000, 2000 }.SelectMany(BitConverter.GetBytes)]),
            textbox);
    }

    /// <summary>A table group whose cells lie along the diagonal, none touching.</summary>
    private static byte[] DiagonalTable(int cells)
    {
        byte[] self = PptBuilder.Container(
            0xF004,
            PptBuilder.Record(0xF009, Ints(0, 0, cells * 100, cells * 100), version: 1),
            PptBuilder.Record(0xF00A, Ints(100, 0x201), 0, 2),
            PptBuilder.Record(0xF00B, [.. BitConverter.GetBytes((ushort)0x039F), .. Ints(1)], 1, 3),
            PptBuilder.Record(0xF010, [.. new short[] { 100, 100, 5000, 4000 }.SelectMany(BitConverter.GetBytes)]));
        return PptBuilder.Container(0xF003, [self, .. Enumerable.Range(0, cells).Select(i => PptBuilder.Container(
            0xF004,
            PptBuilder.Record(0xF00A, Ints(101 + i, 0xA02), 1, 2),
            PptBuilder.Record(0xF00F, Ints(i * 100, i * 100, (i * 100) + 50, (i * 100) + 50))))]);
    }

    private static string RoundShape(string properties) =>
        $"<p:sp {Namespaces}><p:nvSpPr><p:cNvPr id=\"5\" name=\"Round\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"9\" cy=\"9\"/></a:xfrm>{properties}</p:spPr></p:sp>";

    private static string Relationship(string id, string type, string target) => $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{target}\"/>";

    /// <summary>A round-trip package whose main part is <paramref name="main"/>.</summary>
    private static byte[] Package(string main, string relationships = "", params (string Name, byte[] Data)[] others)
    {
        const string Open = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in (IEnumerable<(string, byte[])>)
            [
                ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>"u8.ToArray()),
                ("_rels/.rels", Encoding.UTF8.GetBytes(Open + Relationship("rId1", "main", "drs/main.xml") + "</Relationships>")),
                ("drs/main.xml", Encoding.UTF8.GetBytes(main)),
                ("drs/_rels/main.xml.rels", Encoding.UTF8.GetBytes(Open + relationships + "</Relationships>")),
                .. others,
            ])
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Counts the runs asked for and leaves the bytes as they are.</summary>
    private sealed class CountingDecryptor : DocEncryption.IDecryptor, DocEncryption.IBlockRun
    {
        public int Runs { get; private set; }

        public DocEncryption.IBlockRun? Run(uint block)
        {
            Runs++;
            return this;
        }

        public void Apply(Span<byte> bytes)
        {
        }

        public void Apply(byte[] stream, int start)
        {
        }
    }
}
