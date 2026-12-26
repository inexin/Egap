using System.Buffers.Binary;
using System.Text;

using Egap.Pdf.Filters;
using Egap.Pdf.IO;
using Egap.Pdf.Objects;
using Egap.Pdf.Parsing;

namespace Egap.Pdf.Tests.Parsing;

public sealed class ParsingLimitTests
{
    [Theory]
    [InlineData(65536 - 2)]
    [InlineData(131072 - 2)]
    [InlineData(131072 - 1)]
    public void TheScanFindsAHeaderAcrossAReadBoundary(int keywordAt)
    {
        byte[] file = new byte[200_000];
        file.AsSpan().Fill((byte)' ');
        "7 0 obj (x) endobj"u8.CopyTo(file.AsSpan(keywordAt - 4));

        ObjectScanner scanner = ObjectScanner.Scan(PdfSource.FromMemory(file), PdfReadOptions.Default);

        Assert.Equal((keywordAt - 4L, 0), Assert.Single(scanner.Objects, o => o.Key == 7).Value);
    }

    [Theory]
    [InlineData(65536 - 2)]
    [InlineData(131072 - 6)]
    public void TheScanFindsATrailerAcrossAReadBoundary(int at)
    {
        byte[] file = new byte[200_000];
        file.AsSpan().Fill((byte)' ');
        "trailer"u8.CopyTo(file.AsSpan(at));

        ObjectScanner scanner = ObjectScanner.Scan(PdfSource.FromMemory(file), PdfReadOptions.Default);

        Assert.Equal([at], scanner.Trailers);
    }

    [Fact]
    public void EntriesOfAnObjectStreamThatReadTheSameBytesAreCutOff()
    {
        const int Count = 200;
        string header = string.Concat(Enumerable.Range(1, Count).Select(i => $"{i} 0 "));
        byte[] data = Encoding.Latin1.GetBytes(header + "(" + new string('A', 100_000) + ")");
        PdfDictionary dictionary = new() { ["N"] = new PdfInteger(Count), ["First"] = new PdfInteger(header.Length) };
        WarningLog log = new(strict: false);

        StoredObject?[] objects = ObjectStreamReader.Read(new PdfStream(dictionary, new BytesData(data)), 9, PdfReadOptions.Default, log, new ForwardingResolver());

        Assert.NotNull(objects[0]);
        Assert.InRange(objects.Count(o => o is not null), 1, 10);
        Assert.Contains(log.ToArray(), w => w.Code == PdfWarningCode.MalformedObjectStream);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("0")]
    public void ASectionNamedByManyOffsetsIsReadOnce(string padding)
    {
        // One cross-reference stream, named by a different offset from each of a chain of classic sections: before white
        // space, or inside the zeros that lead its object number.
        const int Count = 20;
        FileBuilder file = new FileBuilder().Object(1, "<< /Type /Catalog /Pages 2 0 R >>").Object(2, "<< /Type /Pages /Kids [] /Count 0 >>");
        long pad = file.Position;
        file.Raw(string.Concat(Enumerable.Repeat(padding, Count)))
            .Raw("3 0 obj\n<< /Type /XRef /W [1 1 1] /Size 2 /Length 6 >>\nstream\n\0\0\0\0\0\0\nendstream\nendobj\n");
        long previous = -1;
        for (int i = 0; i < Count; i++)
        {
            long at = file.Position;
            string prev = previous < 0 ? "" : $"/Prev {previous}";
            file.Raw($"xref\n0 0\ntrailer\n<< /Size 3 /Root 1 0 R /XRefStm {pad + i} {prev} >>\n");
            previous = at;
        }

        file.StartXref(previous);
        WarningLog log = new(strict: false);

        XrefTable table = new XrefReader(PdfSource.FromMemory(file.ToArray()), PdfReadOptions.Default, log).Read();

        Assert.Single(table.Sections, s => s.IsStream);
        Assert.Contains(log.ToArray(), w => w.Code == PdfWarningCode.BrokenXrefChain);
    }

    [Fact]
    public void CrossReferenceStreamsShareOneDecodedLimit()
    {
        FileBuilder file = new FileBuilder().Object(1, "<< /Type /Catalog >>");
        long first = file.Position;
        file.Raw($"2 0 obj\n<< /Type /XRef /W [1 1 1] /Size 200 /Length 600 >>\nstream\n{new string('\0', 600)}\nendstream\nendobj\n");
        long second = file.Position;
        file.Raw($"3 0 obj\n<< /Type /XRef /W [1 1 1] /Size 200 /Prev {first} /Length 600 >>\nstream\n{new string('\0', 600)}\nendstream\nendobj\n");
        file.StartXref(second);
        PdfReadOptions options = new() { MaxDecodedStreamBytes = 1000 };

        PdfLimitException e = Assert.Throws<PdfLimitException>(
            () => new XrefReader(PdfSource.FromMemory(file.ToArray()), options, new WarningLog(strict: false)).Read());

        Assert.Equal(nameof(PdfReadOptions.MaxDecodedStreamBytes), e.Limit);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0)]
    public void ANegativeFieldOfACrossReferenceStreamIsRefused(int type)
    {
        FileBuilder file = new FileBuilder().Object(1, "<< /Type /Catalog /Pages 2 0 R >>").Object(2, "<< /Type /Pages /Kids [] /Count 0 >>");
        long at = file.Position;
        List<byte> rows = [];
        void Row(int rowType, long second, long third)
        {
            byte[] row = new byte[13];
            row[0] = (byte)rowType;
            BinaryPrimitives.WriteInt32BigEndian(row.AsSpan(1), (int)second);
            BinaryPrimitives.WriteInt64BigEndian(row.AsSpan(5), third);
            rows.AddRange(row);
        }

        Row(0, 0, 65535);
        Row(1, file.Offsets[1], 0);
        Row(1, file.Offsets[2], 0);
        Row(1, at, 0);
        Row(type, 3, -1);
        file.Raw($"3 0 obj\n<< /Type /XRef /W [1 4 8] /Size 5 /Root 1 0 R /Length {rows.Count} >>\nstream\n").Raw([.. rows])
            .Raw("\nendstream\nendobj\n").StartXref(at);

        using PdfDocument pdf = PdfDocument.Open(file.ToArray());

        Assert.Empty(pdf.Pages);
        XrefTable table = new XrefReader(PdfSource.FromMemory(file.ToArray()), PdfReadOptions.Default, new WarningLog(strict: false)).Read();
        Assert.True(!table.TryGet(4, out XrefEntry entry) || (entry.Kind == XrefEntryKind.Free && entry.Generation >= 0));
    }

    [Theory]
    [InlineData("obj(")]
    [InlineData("trailer(")]
    public void RebuildingDoesNotReadEveryUnterminatedObjectToTheEnd(string open)
    {
        StringBuilder text = new("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n");
        for (int i = 3; i < 6000; i++)
        {
            text.Append(open == "obj(" ? $"{i} 0 obj(\n" : "trailer(\n");
        }

        byte[] file = Encoding.Latin1.GetBytes(text.ToString());
        long before = GC.GetAllocatedBytesForCurrentThread();

        using PdfDocument pdf = PdfDocument.Open(file);

        Assert.Empty(pdf.Pages);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40L * 1024 * 1024);
    }

    [Fact]
    public void ARepeatedDictionaryKeyKeepsItsPlaceAndTheLastValue()
    {
        Lexer lexer = new(new SourceReader(PdfSource.FromMemory("<< /A 1 /B 2 /A 3 >>"u8.ToArray())), new WarningLog(strict: false));

        PdfObject parsed = new ObjectParser(lexer, PdfReadOptions.Default, null).ParseObject();

        Assert.Equal("<< /A 3 /B 2 >>", Encoding.Latin1.GetString(ObjectWriter.ToBytes(parsed)));
    }

    [Fact]
    public void AStreamWithTooManyFiltersIsRefused()
    {
        PdfArray filters = [];
        for (int i = 0; i < 40; i++)
        {
            filters.Add(PdfName.Get("RL"u8));
        }

        PdfDictionary dictionary = new() { ["Filter"] = filters };
        DecodeContext context = new(PdfReadOptions.Default, new WarningLog(strict: false), 0, null);

        Assert.Throws<PdfException>(() => FilterChain.Decode(dictionary, new byte[100], context));
    }

    [Fact]
    public void AFilterChainSharesOneDecodedLimit()
    {
        PdfName run = PdfName.Get("RL"u8);
        PdfDictionary dictionary = new() { ["Filter"] = new PdfArray { run, run, run } };
        byte[] data = new byte[900];
        data.AsSpan().Fill(0xFF);
        DecodeContext context = new(new PdfReadOptions { MaxDecodedStreamBytes = 1000 }, new WarningLog(strict: false), data.Length, null);

        PdfLimitException e = Assert.Throws<PdfLimitException>(() => FilterChain.Decode(dictionary, data, context));

        Assert.Equal(nameof(PdfReadOptions.MaxDecodedStreamBytes), e.Limit);
    }

    [Fact]
    public void PredictorColumnsThatWouldWrapAroundAreRefused()
    {
        PdfDictionary parameters = new() { ["Predictor"] = new PdfInteger(12), ["Columns"] = new PdfInteger(1L << 60) };
        WarningLog log = new(strict: false);
        byte[] data = [1, 2, 3];

        byte[] result = Predictor.Apply(data, parameters, new DecodeContext(PdfReadOptions.Default, log, data.Length, null));

        Assert.Equal(data, result);
        Assert.Contains(log.ToArray(), w => w.Code == PdfWarningCode.MalformedFilterParameters);
    }

    [Fact]
    public void ACrossReferenceWithMoreEntriesThanTheFileCanHoldIsNotUsed()
    {
        FileBuilder file = new FileBuilder().Object(1, "<< /Type /Catalog /Pages 2 0 R >>").Object(2, "<< /Type /Pages /Kids [] /Count 0 >>");
        byte[] rows = new byte[500_000];
        rows.AsSpan().Fill(1);
        long at = file.Position;
        file.Stream(3, "/Type /XRef /W [0 1 0] /Index [0 500000] /Size 500000 /Root 1 0 R /Filter /FlateDecode", FlateFilter.Encode(rows));

        using PdfDocument pdf = PdfDocument.Open(file.StartXref(at).ToArray());

        Assert.True(pdf.Rebuilt);
        Assert.InRange(pdf.Objects.Count, 2, 10);
    }

    [Fact]
    public void StreamsWithoutALengthDoNotReadTheRestOfTheFile()
    {
        FileBuilder file = new();
        for (int i = 1; i <= 200; i++)
        {
            file.Raw($"{i} 0 obj <<>>stream\nendstream endobj\n");
        }

        file.Raw(new string('%', 4 << 20) + "\n%%EOF\n");
        using PdfSource source = PdfSource.FromStream(new MemoryStream(file.ToArray()), leaveOpen: false);
        ObjectParser parser = new(new Lexer(new SourceReader(source), new WarningLog(strict: false)), PdfReadOptions.Default, null);
        long at = SourceSearch.IndexOf(source, "1 0 obj"u8, 0);
        for (int i = 1; i <= 200; i++)
        {
            at = SourceSearch.IndexOf(source, System.Text.Encoding.ASCII.GetBytes($"{i} 0 obj"), at);
            Assert.IsType<PdfStream>(parser.ParseIndirectObject(at).Value);
        }

        Assert.InRange(((BlockCache)source).BlockReads, 1, 20);
    }
}
