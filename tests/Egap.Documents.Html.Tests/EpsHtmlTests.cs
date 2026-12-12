using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Pixels;

namespace Egap.Documents.Tests;

/// <summary>EPS pictures in HTML and EPUB, which hold none: a PNG of what their PostScript draws.</summary>
public sealed class EpsHtmlTests
{
    private const string Eps = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 40 20\n%%EndComments\n1 0 0 setrgbcolor 0 0 20 20 rectfill 0 0 1 setrgbcolor 20 0 20 20 rectfill\n";

    private static Document WithPicture()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(Encoding.ASCII.GetBytes(Eps)), 80, 40));
        return document;
    }

    private static void IsTheDrawing(byte[] bytes)
    {
        using Raster<Rgba8> png = Raster.Load<Rgba8>(bytes);
        Assert.Equal(new Rgba8(255, 0, 0, 255), png.Row(png.Height / 2)[png.Width / 4]);
        Assert.Equal(new Rgba8(0, 0, 255, 255), png.Row(png.Height / 2)[png.Width * 3 / 4]);
    }

    [Fact]
    public void HtmlHoldsAPng()
    {
        using MemoryStream stream = new();
        HtmlFormat.Save(WithPicture(), stream);
        string html = Encoding.UTF8.GetString(stream.ToArray());
        const string Start = "data:image/png;base64,";
        int at = html.IndexOf(Start, StringComparison.Ordinal) + Start.Length;
        Assert.True(at > Start.Length, html);
        IsTheDrawing(Convert.FromBase64String(html[at..html.IndexOf('"', at)]));
    }

    [Fact]
    public void EpubHoldsAPng()
    {
        using MemoryStream stream = new();
        EpubFormat.Save(WithPicture(), stream);
        using ZipArchive book = new(stream, ZipArchiveMode.Read);
        ZipArchiveEntry entry = Assert.Single(book.Entries, e => e.Name.EndsWith(".png", StringComparison.Ordinal));
        using Stream png = entry.Open();
        using MemoryStream bytes = new();
        png.CopyTo(bytes);
        IsTheDrawing(bytes.ToArray());
    }
}
