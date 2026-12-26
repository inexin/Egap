using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

using Egami.Fonts;

namespace Egap.Documents.Html.Tests;

/// <summary>What saving as EPUB and MHTML keeps: ids, footnote links, hyphenation, embedded fonts and existing files.</summary>
public class EpubSaveTests
{
    private static string Package(string manifest, string spine) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="uid">urn:uuid:12345678-1234-5678-1234-567812345678</dc:identifier>
            <dc:title>Book</dc:title><dc:language>en</dc:language>
          </metadata>
          <manifest>{manifest}</manifest>
          <spine>{spine}</spine>
        </package>
        """;

    private static byte[] Xhtml(string body, string head = "") => Encoding.UTF8.GetBytes(
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>t</title>{head}</head><body>{body}</body></html>");

    private static string EntryText(byte[] book, string name)
    {
        using ZipArchive zip = new(new MemoryStream(book), ZipArchiveMode.Read);
        using StreamReader reader = new(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void FontFacesOfOneObfuscatedFontShareItsBytes()
    {
        const string uid = "urn:uuid:12345678-1234-5678-1234-567812345678";
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));
        const string encryption = """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
              <enc:EncryptedData><enc:EncryptionMethod Algorithm="http://www.idpf.org/2008/embedding"/>
              <enc:CipherData><enc:CipherReference URI="OEBPS/f.ttf"/></enc:CipherData></enc:EncryptedData>
            </encryption>
            """;
        byte[] book = EpubTests.BookBytes(
            ("OEBPS/content.opf", Encoding.UTF8.GetBytes(Package(
                "<item id=\"c1\" href=\"one.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"css\" href=\"a.css\" media-type=\"text/css\"/><item id=\"f\" href=\"f.ttf\" media-type=\"font/ttf\"/>",
                "<itemref idref=\"c1\"/>"))),
            ("OEBPS/a.css", "@font-face { font-family: One; src: url(f.ttf); } @font-face { font-family: Two; src: url(f.ttf); }"u8.ToArray()),
            ("OEBPS/f.ttf", EpubContainer.Deobfuscate(font, "idpf:" + uid)),
            ("OEBPS/one.xhtml", Xhtml("<p>a</p>")),
            ("META-INF/encryption.xml", Encoding.UTF8.GetBytes(encryption)));

        Document document = EpubFormat.Load(new MemoryStream(book));

        List<EmbeddedFont> fonts = [.. document.EmbeddedFonts];
        Assert.Equal(2, fonts.Count);
        Assert.Equal(font, fonts[1].Data.ToArray());
        Assert.True(MemoryMarshal.TryGetArray(fonts[0].Data, out ArraySegment<byte> first));
        Assert.True(MemoryMarshal.TryGetArray(fonts[1].Data, out ArraySegment<byte> second));
        Assert.Same(first.Array, second.Array);
    }

    [Theory]
    [InlineData("nav")]
    [InlineData("ncx")]
    [InlineData("pub-id")]
    [InlineData("img1")]
    [InlineData("c002")]
    public void ChapterIdsFromTheSourceBookStayUniqueInThePackage(string id)
    {
        byte[] book = EpubTests.BookBytes(
            ("OEBPS/content.opf", Encoding.UTF8.GetBytes(Package(
                $"<item id=\"{id}\" href=\"toc.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"2nd\" href=\"other.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"p\" href=\"p.png\" media-type=\"image/png\"/>",
                $"<itemref idref=\"{id}\"/><itemref idref=\"2nd\"/>"))),
            ("OEBPS/p.png", Convert.FromBase64String(MhtmlTests.Png)),
            ("OEBPS/toc.xhtml", Xhtml("<p>first chapter</p><img src=\"p.png\" alt=\"p\"/>")),
            ("OEBPS/other.xhtml", Xhtml("<p>second chapter</p>")));
        Document loaded = EpubFormat.Load(new MemoryStream(book));

        using MemoryStream saved = new();
        EpubFormat.Save(loaded, saved);

        XDocument package = XDocument.Parse(EntryText(saved.ToArray(), "OEBPS/content.opf"));
        List<string> ids = [.. package.Descendants().Select(e => (string?)e.Attribute("id")).OfType<string>()];
        Assert.Equal(ids.Distinct(StringComparer.Ordinal).Count(), ids.Count);
        Document again = EpubFormat.Load(new MemoryStream(saved.ToArray()));
        Assert.Contains("first chapter", again.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void FootnoteLinksWorkInChapters()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("Text").AddFootnote("The note.");

        using MemoryStream saved = new();
        EpubFormat.Save(document, saved);

        string chapter = EntryText(saved.ToArray(), "OEBPS/chapter001.xhtml");
        Assert.Contains("href=\"#fn1\"", chapter, StringComparison.Ordinal);
        Assert.Contains("href=\"#fnref1\"", chapter, StringComparison.Ordinal);
    }

    [Fact]
    public void LaterChaptersHyphenateOnlyWhereTheyAsk()
    {
        byte[] book = EpubTests.BookBytes(
            ("OEBPS/content.opf", Encoding.UTF8.GetBytes(Package(
                "<item id=\"a\" href=\"a.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"b\" href=\"b.xhtml\" media-type=\"application/xhtml+xml\"/>",
                "<itemref idref=\"a\"/><itemref idref=\"b\"/>"))),
            ("OEBPS/a.xhtml", Xhtml("<p style=\"hyphens: auto\">first</p>")),
            ("OEBPS/b.xhtml", Xhtml("<p>second</p>")));

        Document document = EpubFormat.Load(new MemoryStream(book));

        Paragraph second = document.Descendants<Paragraph>().Single(p => p.GetText() == "second");
        Assert.True(second.Format.SuppressAutoHyphens);
    }

    public static TheoryData<bool> Formats => [true, false];

    private static void Save(Document document, string path, HtmlSaveOptions? html, EpubSaveOptions? epub, bool asEpub)
    {
        if (asEpub)
        {
            EpubFormat.Save(document, path, epub);
        }
        else
        {
            HtmlFormat.SaveMhtml(document, path, html);
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void AFailedSaveLeavesTheFileAsItWas(bool asEpub)
    {
        string path = Path.Combine(Path.GetTempPath(), "egap-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "the old content");
        try
        {
            Assert.ThrowsAny<ArgumentException>(() => Save(null!, path, null, null, asEpub));
            Assert.Equal("the old content", File.ReadAllText(path));

            Document document = new();
            document.AddSection().Body.AddParagraph().AddPicture(new ImageData(Convert.FromBase64String(MhtmlTests.Png), "image/png"), 10, 10);
            HtmlSaveOptions failing = new() { ImageWriter = _ => throw new IOException("no") };
            EpubSaveOptions badDepth = new() { NavigationDepth = 0 };
            Assert.ThrowsAny<Exception>(() => Save(document, path, failing, badDepth, asEpub));
            Assert.Equal("the old content", File.ReadAllText(path));

            Save(document, path, null, null, asEpub);
            Assert.NotEqual("the old content", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true, false, "HEADING")]
    [InlineData(false, true, "HEADING")]
    public void EmbeddedFontSubsetsHoldTheCapitalsTheyShow(bool allCaps, bool smallCaps, string shown)
    {
        Document document = WithFont();
        Run run = document.Sections[0].Body.AddParagraph().AddRun("heading");
        run.Format.FontAscii = "Noto Sans";
        run.Format.AllCaps = allCaps;
        run.Format.SmallCaps = smallCaps;

        Typeface subset = Embedded(document);

        Assert.All(shown, c => Assert.NotEqual(0, subset.GetGlyph(c)));
    }

    [Theory]
    [InlineData(NumberStyle.Decimal, "0123456789.")]
    [InlineData(NumberStyle.LowerLetter, "abcxyz.")]
    [InlineData(NumberStyle.UpperRoman, "IVXLCDM.")]
    public void EmbeddedFontSubsetsHoldListMarkers(NumberStyle style, string shown)
    {
        Document document = WithFont();
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[0].NumberStyle = style;
        Paragraph item = document.Sections[0].Body.AddParagraph("QQ");
        item.SetList(list);

        Typeface subset = Embedded(document);

        Assert.All(shown, c => Assert.NotEqual(0, subset.GetGlyph(c)));
    }

    [Fact]
    public void EmbeddedFontSubsetsHoldRubyAnnotationsAndNoteMarks()
    {
        Document document = WithFont();
        Paragraph paragraph = document.Sections[0].Body.AddParagraph("QQ");
        paragraph.Inlines.Add(new Ruby(document, "zk"));
        Footnote note = new(document);
        note.AddParagraph("QQ");
        paragraph.Inlines.Add(note);

        Typeface subset = Embedded(document);

        Assert.All("zkZK()0123456789.", c => Assert.NotEqual(0, subset.GetGlyph(c)));
    }

    private static Document WithFont()
    {
        Document document = new();
        document.AddSection();
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));
        document.EmbeddedFonts.Add(new EmbeddedFont("Noto Sans", false, false, font));
        return document;
    }

    private static Typeface Embedded(Document document)
    {
        using MemoryStream saved = new();
        EpubFormat.Save(document, saved, new EpubSaveOptions { EmbedFonts = true });
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()), ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.Entries.Single(e => e.FullName.StartsWith("OEBPS/fonts/", StringComparison.Ordinal));
        using MemoryStream font = new();
        using (Stream s = entry.Open())
        {
            s.CopyTo(font);
        }

        string identifier = XDocument.Parse(EntryText(saved.ToArray(), "OEBPS/content.opf")).Descendants().First(e => e.Name.LocalName == "identifier").Value;
        return Typeface.FromMemory(EpubContainer.Deobfuscate(font.ToArray(), "idpf:" + identifier));
    }
}
