using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Office;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Reading Outlook MSG files, at three sizes: the HTML sample as a newsletter-like message's PidTagHtml body, with three
/// photographs attached as the cid: pictures it shows and two recipients, read as the message model and laid out as a
/// document with its header block.
/// </summary>
[MemoryDiagnoser]
public class MsgBenchmarks
{
    private byte[] message = [];

    [ParamsSource(nameof(Sizes))]
    public string Size { get; set; } = "Small";

    public static IEnumerable<string> Sizes => Samples.Sizes;

    [GlobalSetup]
    public void Setup()
    {
        string html = Samples.Html(Samples.Sections(Size));
        StringBuilder pictures = new();
        List<(string Path, byte[] Data)> streams = [];
        for (int i = 0; i < 3; i++)
        {
            using Raster<Rgb8> photo = Raster.Create<Rgb8>(800, 600);
            for (int y = 0; y < 600; y++)
            {
                Span<Rgb8> row = photo.Row(y);
                for (int x = 0; x < 800; x++)
                {
                    row[x] = new Rgb8((byte)(x + i * 40), (byte)(y / 3), (byte)((x ^ y) & 0xFF));
                }
            }

            using MemoryStream jpeg = new();
            photo.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = 85 });
            pictures.Append(CultureInfo.InvariantCulture, $"<p><img src=\"cid:photo{i}\" width=\"200\" height=\"150\"></p>");
            Storage(streams, $"__attach_version1.0_#{i:X8}/", 8,
                (0x3705, 0x0003, 1), (0x3701, 0x0102, jpeg.ToArray()), (0x3707, 0x001F, $"photo{i}.jpg"),
                (0x370E, 0x001F, "image/jpeg"), (0x3712, 0x001F, $"photo{i}"));
        }

        int end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        html = end < 0 ? html + pictures : html.Insert(end, pictures.ToString());
        Storage(streams, "__recip_version1.0_#00000000/", 8,
            (0x0C15, 0x0003, 1), (0x3001, 0x001F, "Bob Builder"), (0x39FE, 0x001F, "bob@example.org"));
        Storage(streams, "__recip_version1.0_#00000001/", 8,
            (0x0C15, 0x0003, 1), (0x3001, 0x001F, "carol@example.com"), (0x39FE, 0x001F, "carol@example.com"));
        Storage(streams, "", 32,
            (0x001A, 0x001F, "IPM.Note"), (0x0037, 0x001F, "Weekly letter: offers and news"),
            (0x0039, 0x0040, new DateTime(2026, 11, 2, 7, 30, 0, DateTimeKind.Utc)), (0x0042, 0x001F, "Example Shop"),
            (0x5D02, 0x001F, "news@shop.example"), (0x0E04, 0x001F, "Bob Builder; carol@example.com"),
            (0x3FDE, 0x0003, 65001), (0x1013, 0x0102, Encoding.UTF8.GetBytes(html)));
        using MemoryStream output = new();
        CompoundFileWriter.Write(output, streams);
        message = output.ToArray();
    }

    /// <summary>One object's property stream and value streams ([MS-OXMSG] 2.4); the header counts two recipients and three attachments.</summary>
    private static void Storage(List<(string Path, byte[] Data)> streams, string prefix, int headerSize, params (ushort Id, ushort Type, object Value)[] properties)
    {
        List<byte> table = [.. new byte[headerSize]];
        if (headerSize == 32)
        {
            byte[] counts = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(counts, 2);
            BinaryPrimitives.WriteInt32LittleEndian(counts.AsSpan(4), 3);
            BinaryPrimitives.WriteInt32LittleEndian(counts.AsSpan(8), 2);
            BinaryPrimitives.WriteInt32LittleEndian(counts.AsSpan(12), 3);
            table.RemoveRange(8, 16);
            table.InsertRange(8, counts);
        }

        foreach ((ushort id, ushort type, object value) in properties)
        {
            byte[] entry = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(entry, ((uint)id << 16) | type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), 6);
            byte[]? data = value switch
            {
                string text => [.. Encoding.Unicode.GetBytes(text), 0, 0],
                byte[] bytes => bytes,
                _ => null,
            };
            if (data is null)
            {
                ulong fixedValue = value is DateTime time ? (ulong)time.ToFileTimeUtc() : (uint)(int)value;
                BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(8), fixedValue);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)data.Length);
                streams.Add(($"{prefix}__substg1.0_{id:X4}{type:X4}", data));
            }

            table.AddRange(entry);
        }

        streams.Add((prefix + "__properties_version1.0", [.. table]));
    }

    [Benchmark]
    public int ReadMessage() => EmailFormat.ReadMessage(message).HtmlBody!.Length;

    [Benchmark]
    public int Load() => EmailFormat.Load(message, out _).Sections.Count;
}
