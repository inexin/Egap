using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// An e-mail message's attachments drawn as pages after its body: a ten-page PDF, a photograph, a Word letter of the sample's
/// size, a CSV table and a forwarded message, laid out as a document and written as PDF with the files embedded, against the
/// message with its attachments only listed.
/// </summary>
[MemoryDiagnoser]
public class AttachmentBenchmarks
{
    private static readonly EmailLoadOptions Listed = new();

    private static readonly EmailLoadOptions Drawn = new() { Attachments = EmailAttachmentOptions.List | EmailAttachmentOptions.Draw };

    private static readonly EmailLoadOptions All = new()
    {
        Attachments = EmailAttachmentOptions.List | EmailAttachmentOptions.Draw | EmailAttachmentOptions.Embed,
    };

    private byte[] message = [];

    [GlobalSetup]
    public void Setup()
    {
        Document pages = new();
        Body body = pages.AddSection().Body;
        for (int i = 0; i < 10; i++)
        {
            Paragraph paragraph = body.AddParagraph($"Report page {i + 1}. " + string.Concat(Enumerable.Repeat("Figures and their notes. ", 60)));
            paragraph.Format.PageBreakBefore = i > 0;
        }

        using MemoryStream pdf = new();
        pages.SaveAsPdf(pdf);

        using Raster<Rgb8> photo = Raster.Create<Rgb8>(800, 600);
        for (int y = 0; y < 600; y++)
        {
            Span<Rgb8> row = photo.Row(y);
            for (int x = 0; x < 800; x++)
            {
                row[x] = new Rgb8((byte)x, (byte)(y / 3), (byte)((x ^ y) & 0xFF));
            }
        }

        using MemoryStream jpeg = new();
        photo.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = 85 });

        using MemoryStream docx = new();
        HtmlFormat.Parse(Samples.Html(Samples.Sections("Small"))).SaveAsDocx(docx);

        StringBuilder csv = new("Item,Count,Price\r\n");
        for (int i = 0; i < 200; i++)
        {
            csv.Append(CultureInfo.InvariantCulture, $"Item {i},{i % 17},{i * 1.25:0.00}\r\n");
        }

        StringBuilder mime = new(
            "From: Ada <ada@example.com>\r\nTo: Bob <bob@example.com>\r\nSubject: Quarterly papers\r\nDate: Tue, 01 Dec 2026 11:15:00 +0000\r\n"
            + "MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=XX\r\n\r\n--XX\r\nContent-Type: text/plain\r\n\r\nThe papers are attached.\r\n");
        Part(mime, "application/pdf", "report.pdf", pdf.ToArray());
        Part(mime, "image/jpeg", "photo.jpg", jpeg.ToArray());
        Part(mime, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "letter.docx", docx.ToArray());
        Part(mime, "text/csv", "prices.csv", Encoding.ASCII.GetBytes(csv.ToString()));
        mime.Append("--XX\r\nContent-Type: message/rfc822\r\n\r\nFrom: Carol <carol@example.com>\r\nSubject: Earlier note\r\nContent-Type: text/plain\r\n\r\n");
        mime.Append(string.Concat(Enumerable.Repeat("An earlier note, forwarded with the papers.\r\n", 20)));
        mime.Append("--XX--\r\n");
        message = Encoding.ASCII.GetBytes(mime.ToString());
    }

    private static void Part(StringBuilder mime, string type, string name, byte[] data) =>
        mime.Append(CultureInfo.InvariantCulture, $"--XX\r\nContent-Type: {type}; name={name}\r\nContent-Disposition: attachment; filename={name}\r\n")
            .Append("Content-Transfer-Encoding: base64\r\n\r\n")
            .Append(Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");

    /// <summary>The message laid out with its attachments listed in the header only: the baseline.</summary>
    [Benchmark(Baseline = true)]
    public int LayoutListed() => EmailFormat.Load(message, out _, Listed).Layout().Pages.Count;

    /// <summary>The message laid out with its attachments drawn as pages.</summary>
    [Benchmark]
    public int LayoutDrawn() => EmailFormat.Load(message, out _, Drawn).Layout().Pages.Count;

    /// <summary>The message written as PDF with its attachments drawn and embedded.</summary>
    [Benchmark]
    public long PdfDrawnAndEmbedded()
    {
        using MemoryStream output = new();
        EmailFormat.Load(message, out _, All).SaveAsPdf(output);
        return output.Length;
    }
}
