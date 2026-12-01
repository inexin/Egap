using System.Text;

using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Reading e-mail messages, at three sizes: the HTML sample's document with three photographs as a newsletter-like message, a
/// quoted-printable HTML body in a multipart/related part with base64 pictures, read as the message model and laid out as a
/// document with its header block.
/// </summary>
[MemoryDiagnoser]
public class EmailBenchmarks
{
    private byte[] message = [];

    [ParamsSource(nameof(Sizes))]
    public string Size { get; set; } = "Small";

    public static IEnumerable<string> Sizes => Samples.Sizes;

    [GlobalSetup]
    public void Setup()
    {
        Document document = HtmlFormat.Parse(Samples.Html(Samples.Sections(Size)));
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

        // A web archive is a multipart/related message; with a sender, recipients, a date and a subject it is a message.
        const string Head = "From: Example Shop <news@shop.example>\r\nTo: Bob Builder <bob@example.org>, carol@example.com\r\n"
            + "Date: Mon, 02 Nov 2026 08:30:00 +0100\r\nSubject: Weekly letter: offers and news\r\n";
        message = Encoding.ASCII.GetBytes(Head + document.ToMhtml());
    }

    [Benchmark]
    public int ReadMessage() => EmailFormat.ReadMessage(message).HtmlBody!.Length;

    [Benchmark]
    public int Load() => EmailFormat.Load(message, out _).Sections.Count;
}
