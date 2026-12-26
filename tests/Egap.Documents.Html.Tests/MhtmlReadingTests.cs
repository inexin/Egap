using System.Text;

using Egami.Pixels;

namespace Egap.Documents.Html.Tests;

/// <summary>Web archives as other programs write them: relative locations, byte order marks, folded headers and labels.</summary>
public class MhtmlReadingTests
{
    private static readonly string Png = Convert.ToBase64String(Image());

    private static byte[] Image()
    {
        using Egami.Raster<Rgba8> raster = Egami.Raster.Create(2, 2, new Rgba8(255, 0, 0, 255));
        using MemoryStream png = new();
        raster.Save(png, Egami.Formats.Png.PngFormat.Info);
        return png.ToArray();
    }

    private static string Picture(string location) =>
        $"Content-Type: image/png\r\nContent-Transfer-Encoding: base64\r\nContent-Location: {location}\r\n\r\n{Png}\r\n";

    private static byte[] Archive(string page, string pageHeaders, params string[] parts)
    {
        StringBuilder message = new("MIME-Version: 1.0\r\nContent-Type: multipart/related; type=\"text/html\"; boundary=\"b\"\r\n\r\n");
        message.Append("--b\r\n").Append(pageHeaders).Append("\r\n").Append(page).Append("\r\n");
        foreach (string part in parts)
        {
            message.Append("--b\r\n").Append(part);
        }

        message.Append("--b--\r\n");
        return Encoding.Latin1.GetBytes(message.ToString());
    }

    private static int Pictures(Document document) => document.Sections[0].Descendants<Picture>().Count(p => !p.Image.Bytes.IsEmpty);

    private const string Html = "Content-Type: text/html; charset=\"utf-8\"\r\n";

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.com/base/")]
    public void RelativeLocationsWithoutABaseAreFound(string? baseUri)
    {
        List<Uri> asked = [];
        byte[] archive = Archive("<p><img src=\"images/logo.png\"><img src=\"missing.png\"></p>", Html, Picture("images/logo.png"));
        HtmlLoadOptions options = new()
        {
            BaseUri = baseUri is null ? null : new Uri(baseUri),
            ResourceResolver = uri =>
            {
                asked.Add(uri);
                return null;
            },
        };

        Document document = HtmlFormat.LoadMhtml(archive, out _, options);

        Assert.Equal(1, Pictures(document));
        // Without a base of the caller's, what the archive lacks has no address to ask for.
        Assert.Equal(baseUri is null ? [] : [new Uri("https://example.com/base/missing.png")], asked);
    }

    [Theory]
    [InlineData("utf-8", new byte[] { 0xEF, 0xBB, 0xBF })]
    [InlineData("windows-1252", new byte[] { 0xEF, 0xBB, 0xBF })]
    public void AByteOrderMarkDecidesAndIsNotText(string charset, byte[] mark)
    {
        string page = Encoding.Latin1.GetString(mark) + Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("<!DOCTYPE html><p>blåbær</p>"));

        Document document = HtmlFormat.LoadMhtml(Archive(page, $"Content-Type: text/html; charset=\"{charset}\"\r\n"), out _);

        Assert.Equal("blåbær", Assert.Single(document.Sections[0].Body.Paragraphs).GetText());
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("us-ascii")]
    [InlineData("latin1")]
    public void LatinLabelsReadAsWindows1252(string charset)
    {
        byte[] archive = Archive("<p>\u0093A\u0094 \u0096 \u0080</p>", $"Content-Type: text/html; charset={charset}\r\n");

        Document document = HtmlFormat.LoadMhtml(archive, out _);

        Assert.Equal("“A” – €", document.Sections[0].Body.Paragraphs.First().GetText());
    }

    [Fact]
    public void AFoldedLocationIsOneAddress()
    {
        byte[] archive = Archive("<p><img src=\"https://example.com/a-long-path/images/dot.png\"></p>", Html,
            Picture("https://example.com/a-long-path/\r\n images/dot.png"));

        Assert.Equal(1, Pictures(HtmlFormat.LoadMhtml(archive, out _)));
    }

    [Fact]
    public void ALocationWithSpacesKeepsThem()
    {
        byte[] archive = Archive("<p><img src=\"file:///C:/My%20Pictures/dot.png\"></p>", Html, Picture("file:///C:/My Pictures/dot.png"));

        Assert.Equal(1, Pictures(HtmlFormat.LoadMhtml(archive, out _)));
    }

    [Fact]
    public void AMediaTypeWithLineBreaksDoesNotReachTheHeaders()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph().AddPicture(new ImageData(Image(), "image/png\r\nContent-Location: file:///page/index.html"), 10, 10);
        using MemoryStream archive = new();

        HtmlFormat.SaveMhtml(document, archive);

        Assert.DoesNotContain("image/png\r\nContent-Location", Encoding.ASCII.GetString(archive.ToArray()), StringComparison.Ordinal);
    }
}
