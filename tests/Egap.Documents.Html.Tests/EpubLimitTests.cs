using Egami;
using Egami.Pixels;

namespace Egap.Documents.Html.Tests;

/// <summary>Bounds on what a book or a saved page makes Egap do, and pictures written as browsers show them.</summary>
public sealed class EpubLimitTests
{
    private static byte[] Book(string metadata, string spine, string chapter, string navigation = "")
    {
        string opf = $"""
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">{metadata}</metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="c" href="c.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <spine>{spine}</spine>
            </package>
            """;
        string nav = $"""<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol>{navigation}</ol></nav></body></html>""";
        string body = $"""<html xmlns="http://www.w3.org/1999/xhtml"><body>{chapter}</body></html>""";
        return EpubTests.Book(("OEBPS/content.opf", opf), ("OEBPS/nav.xhtml", nav), ("OEBPS/c.xhtml", body));
    }

    [Fact]
    public void DeepXmlInWrappedMetadataIsNotCopied() => ChildProcess.Run(typeof(EpubLimitTests), nameof(DeepXmlInWrappedMetadataIsNotCopied), () =>
    {
        const int Depth = 100_000;
        string metadata = "<dc-metadata>" + string.Concat(Enumerable.Repeat("<x>", Depth)) + string.Concat(Enumerable.Repeat("</x>", Depth))
            + "<dc:title>Wrapped</dc:title></dc-metadata><dc:language>nb</dc:language>";
        Document document = EpubFormat.Load(new MemoryStream(Book(metadata, "<itemref idref=\"c\"/>", "<p>x</p>")));
        Assert.Equal("Wrapped", document.Properties.Title);
    });

    [Fact]
    public void DeepXmlInMetadataAndContentsLabelsIsRead() => ChildProcess.Run(typeof(EpubLimitTests), nameof(DeepXmlInMetadataAndContentsLabelsIsRead), () =>
    {
        const int Depth = 30_000;
        string open = string.Concat(Enumerable.Repeat("<x>", Depth)), close = string.Concat(Enumerable.Repeat("</x>", Depth));
        Document document = EpubFormat.Load(new MemoryStream(Book(
            $"<dc:title>{open}Deep title{close}</dc:title>", "<itemref idref=\"c\"/>", "<p id=\"a\">Target</p>",
            $"<li><a href=\"c.xhtml#a\">{open}A{close}</a></li>")));
        Assert.Equal("Deep title", document.Properties.Title);
        Assert.Equal(0, document.Descendants().OfType<Paragraph>().Single(p => p.GetText() == "Target").Format.OutlineLevel);
    });

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyElementsInWrappedMetadataAreMovedInLinearTime()
    {
        string metadata = "<dc-metadata>" + string.Concat(Enumerable.Repeat("<x/> ", 100_000)) + "<dc:title>Wrapped</dc:title></dc-metadata>";
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Document document = EpubFormat.Load(new MemoryStream(Book(metadata, "<itemref idref=\"c\"/>", "<p>x</p>")));

        Assert.Equal("Wrapped", document.Properties.Title);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Fact]
    public void ChapterTheSpineListsAgainIsReadOnce()
    {
        byte[] book = Book("", string.Concat(Enumerable.Repeat("<itemref idref=\"c\"/>", 50)), "<p>Only once.</p>");
        Document document = EpubFormat.Load(new MemoryStream(book), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Equal(2, document.GetText().Split("Only once.").Length);
        Assert.Equal(49, Assert.Single(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped).Count);
    }

    [Fact]
    public void ContentsEntriesDoNotWalkTheSameEmptyParagraphsAgain()
    {
        byte[] book = Book("", "<itemref idref=\"c\"/>",
            "<p id=\"a\">&#160;</p>" + string.Concat(Enumerable.Repeat("<p>&#160;</p>", 2000)) + "<p>Target</p>",
            string.Concat(Enumerable.Repeat("<li><a href=\"c.xhtml#a\">A</a></li>", 2000)));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Document document = EpubFormat.Load(new MemoryStream(book));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, document.Descendants().OfType<Paragraph>().Single(p => p.GetText() == "Target").Format.OutlineLevel);
        Assert.True(allocated < 40_000_000, allocated.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void SavedPagePicturesAreOnesBrowsersShow()
    {
        using Raster<Rgba8> raster = Raster.Create(4, 3, new Rgba8(10, 200, 30, 255));
        using MemoryStream tiff = new();
        raster.Save(tiff, "tiff");
        Document document = new();
        document.AddSection().Body.AddParagraph("").Inlines.Add(new Picture(document, ImageData.FromBytes(tiff.ToArray()), 40, 30));

        string text = document.ToMhtml();
        Assert.Contains("Content-Type: image/png", text, StringComparison.Ordinal);
        Assert.Contains("image1.png", text, StringComparison.Ordinal);
        Assert.DoesNotContain("image/tiff", text, StringComparison.Ordinal);
    }
}
