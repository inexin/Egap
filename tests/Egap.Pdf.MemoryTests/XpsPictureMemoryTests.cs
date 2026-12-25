using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Pixels;

namespace Egap.Pdf.MemoryTests;

/// <summary>
/// The pictures of an XPS document are not kept decoded. Pixel memory is outside the managed heap, so what is measured is what
/// Egami's pixel memory source has handed out and not had back, in this process of its own.
/// </summary>
public sealed class XpsPictureMemoryTests(ITestOutputHelper output)
{
    private const string Xps = "http://schemas.microsoft.com/xps/2005/06";

    /// <summary>Ten pictures of over a million bytes decoded each, each on a page of its own.</summary>
    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    public void ConvertsPicturesWithoutKeepingTheirPixels(string format)
    {
        byte[] package = Package(10, format);
        PixelMemoryUsage usage = PooledPixelMemorySource.Shared.Usage;
        long before = usage.LiveBytes;

        using PdfDocument pdf = PdfDocument.FromXps(package);
        long kept = usage.LiveBytes - before;

        output.WriteLine($"Pixel memory kept: {kept / 1e6:F1} MB.");
        Assert.Equal(10, pdf.Pages.Count);
        Assert.Empty(pdf.Warnings);
        Assert.True(kept < 5_000_000, $"Pixel memory kept: {kept / 1e6:F1} MB.");
    }

    private static byte[] Package(int pictures, string format)
    {
        using MemoryStream file = new();
        using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, byte[] data)
            {
                using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                entry.Write(data);
            }

            void Text(string name, string xml) => Entry(name, Encoding.UTF8.GetBytes(xml));

            string Relationship(string type, string target) =>
                $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"R1\" Type=\"{type}\" Target=\"{target}\"/></Relationships>";

            Text("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/></Types>");
            Text("_rels/.rels", Relationship(Xps + "/fixedrepresentation", "/s.fdseq"));
            Text("s.fdseq", $"<FixedDocumentSequence xmlns=\"{Xps}\"><DocumentReference Source=\"/d.fdoc\"/></FixedDocumentSequence>");
            Text("d.fdoc", $"<FixedDocument xmlns=\"{Xps}\">{string.Concat(Enumerable.Range(0, pictures).Select(i => $"<PageContent Source=\"/{i}.fpage\"/>"))}</FixedDocument>");
            for (int i = 0; i < pictures; i++)
            {
                Text($"{i}.fpage", $"<FixedPage xmlns=\"{Xps}\" Width=\"96\" Height=\"96\"><Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill>"
                    + $"<ImageBrush ImageSource=\"/{i}.{format}\" Viewbox=\"0,0,96,96\" Viewport=\"0,0,96,96\"/></Path.Fill></Path></FixedPage>");
                using Raster<Rgb8> raster = Raster.Create<Rgb8>(600, 600);
                for (int y = 0; y < raster.Height; y++)
                {
                    raster.Row(y).Fill(new Rgb8((byte)(i * 20), 100, 200));
                }

                using MemoryStream picture = new();
                raster.Save(picture, format);
                Entry($"{i}.{format}", picture.ToArray());
            }
        }

        return file.ToArray();
    }
}
