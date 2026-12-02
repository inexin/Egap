using System.Text;

using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Reading and writing MHTML web archives, at three sizes: the HTML sample's document with three photographs, so the archive
/// holds a quoted-printable page and base64 pictures.
/// </summary>
[MemoryDiagnoser]
public class MhtmlBenchmarks
{
    private Document document = new();
    private byte[] archive = [];

    [ParamsSource(nameof(Sizes))]
    public string Size { get; set; } = "Small";

    public static IEnumerable<string> Sizes => Samples.Sizes;

    [GlobalSetup]
    public void Setup()
    {
        document = HtmlFormat.Parse(Samples.Html(Samples.Sections(Size)));
        Body body = document.Sections[0].Body;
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
            body.AddParagraph().AddPicture(new ImageData(jpeg.ToArray(), "image/jpeg"), 200, 150);
        }

        archive = Encoding.ASCII.GetBytes(document.ToMhtml());
    }

    [Benchmark]
    public int Load() => HtmlFormat.LoadMhtml(archive, out _).Sections.Count;

    [Benchmark]
    public int Save() => document.ToMhtml().Length;
}
