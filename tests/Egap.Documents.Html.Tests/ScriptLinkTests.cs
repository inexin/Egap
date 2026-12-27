using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Egap.Documents.Html.Tests;

/// <summary>Saved pages, books and web archives keep no link address that runs script.</summary>
public class ScriptLinkTests
{
    private const string Svg = "data:image/svg+xml;base64,PHN2Zy8+";

    private static Document WithLink(string? address, string? anchor = null)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Hyperlink link = new(document) { Address = address, Anchor = anchor, Tooltip = "tip" };
        Run run = new(document, "label");
        run.Format.Bold = true;
        link.Inlines.Add(run);
        paragraph.Inlines.Add(link);
        return document;
    }

    private static Document WithMarkup(string block, params string[] inline)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        if (block.Length > 0)
        {
            body.Blocks.Add(new BlockIsland(document, "html", block));
        }

        Paragraph paragraph = body.AddParagraph();
        foreach (string markup in inline)
        {
            paragraph.Inlines.Add(new Island(document, IslandKind.Other, "html", markup));
        }

        return document;
    }

    private static List<string> BookLinks(Document document)
    {
        using MemoryStream stream = new();
        EpubFormat.Save(document, stream);
        using ZipArchive zip = new(stream, ZipArchiveMode.Read);
        List<string> links = [];
        foreach (ZipArchiveEntry entry in zip.Entries.Where(e => e.Name.StartsWith("chapter", StringComparison.Ordinal)))
        {
            using Stream content = entry.Open();
            links.AddRange(XDocument.Load(content).Descendants().Attributes().Where(a => a.Name.LocalName == "href" && a.Parent!.Name.LocalName != "link").Select(a => a.Value));
        }

        return links;
    }

    private static IEnumerable<string?> ArchiveLinks(Document document)
    {
        using MemoryStream stream = new();
        HtmlFormat.SaveMhtml(document, stream);
        stream.Position = 0;
        return [.. HtmlFormat.LoadMhtml(stream).Descendants<Hyperlink>().Select(l => l.Address)];
    }

    [Theory]
    [InlineData("javascript:go()")]
    [InlineData("JavaScript:go()")]
    [InlineData("  \u0002javascript:go()")]
    [InlineData("java\tscr\r\nipt:go()")]
    [InlineData("java\u0001script:go()")]
    [InlineData("vbscript:go()")]
    [InlineData("data:text/html,x")]
    [InlineData("DATA: Text/HTML ;charset=utf-8,x")]
    [InlineData("data:application/xhtml+xml,x")]
    [InlineData(Svg)]
    [InlineData("data:text/xml,x")]
    [InlineData("data:application/xml;base64,eA==")]
    public void AScriptAddressIsLeftOut(string address)
    {
        string html = WithLink(address).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.DoesNotContain("href=", html, StringComparison.Ordinal);
        Assert.Contains("<a title=\"tip\">", html, StringComparison.Ordinal);
        Assert.Contains("label", html, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Run read = HtmlFormat.Parse(html).Descendants<Run>().Single();
        Assert.True(read.GetEffectiveFormat().Bold);
        Assert.Empty(BookLinks(WithLink(address)));
        Assert.Empty(ArchiveLinks(WithLink(address)));
    }

    [Theory]
    [InlineData("https://example.com/javascript:1")]
    [InlineData("mailto:a@example.com")]
    [InlineData("file:///c:/a.txt")]
    [InlineData("data:text/plain,x")]
    [InlineData("data:image/png;base64,eA==")]
    [InlineData("javascript")]
    [InlineData("page.html")]
    [InlineData("\u00a0javascript:go()")]
    public void OtherAddressesAreWritten(string address)
    {
        string html = WithLink(address).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains($"<a href=\"{address}\" title=\"tip\">", html, StringComparison.Ordinal);
        Assert.Empty(warnings);
    }

    // HTML only: none of these is XML, as an EPUB chapter has to be.
    [Theory]
    [InlineData("<style><!--</style><a href=\"javascript:go()\">label</a>")]
    [InlineData("<textarea><!--</textarea><a href=\"javascript:go()\">label</a>")]
    [InlineData("<title><!--</title><a href=\"javascript:go()\">label</a>")]
    [InlineData("<xmp><a title=\"</xmp><a href=javascript:go()>label</a>")]
    [InlineData("<script><!--</script><a href=\"javascript:go()\">label</a>")]
    [InlineData("<svg><style><a href=\"javascript:go()\">label</a></style></svg>")]
    [InlineData("<a href=\"&#31;javascript:go()\">label</a>")]
    [InlineData("<a href=\"&#30; &#1;javascript:go()\">label</a>")]
    public void RawMarkupIsReadAsHtmlReadsItWhenScriptAddressesAreTakenOff(string markup)
    {
        string html = WithMarkup(markup).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.DoesNotContain("go()", html, StringComparison.Ordinal);
        Assert.Contains("label", html, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Theory]
    [InlineData("<div><a href=\"javascript:go()\">label</a></div>")]
    [InlineData("<div><A HREF=jav&#x09;ascript&colon;go()>label</A></div>")]
    [InlineData("<map><area href='data:text&sol;html,x'>label</map>")]
    [InlineData("<svg><a xlink:href=\"javascript:go()\"><text>label</text></a></svg>")]
    [InlineData("<math><mi href=\"javascript:go()\">label</mi></math>")]
    [InlineData("<a href=\"javascript:go()\" href=\"javascript:go()\"/>label")]
    [InlineData("label<a href=\"javascript:go()")]
    [InlineData("<svg><style></svg><title><!--</title><a href=\"javascript:go()\">label</a>-->")]
    [InlineData("<math><style></math><textarea><!--</textarea><a href=\"javascript:go()\">label</a>-->")]
    public void RawMarkupKeepsNoScriptAddress(string markup)
    {
        string html = WithMarkup(markup).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains("label", html, StringComparison.Ordinal);
        Assert.DoesNotContain(HtmlParsing.Parse(html).Descendants().OfType<HtmlElement>(), e => e.LocalName != "link"
            && e.AttributeList.Any(a => a.LocalName == "href"));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.DoesNotContain(BookLinks(WithMarkup(markup)), ScriptLinks.IsScript);
    }

    [Theory]
    [InlineData("<title>", "<!--</title><a href=\"javascript:go()\">label</a>-->")]
    [InlineData("<title>", "<b title='</title><a href=\"javascript:go()\">label</a>'>")]
    [InlineData("<textarea>", "<!--</textarea><a href=javascript:go()>label</a>-->")]
    [InlineData("<style>", "<?x </style><a href=\"javascript:go()\">label</a>?>")]
    [InlineData("<xmp>", "</p title=\"</xmp><a href='javascript:go()'>label</a>\">")]
    [InlineData("<iframe>", "<![CDATA[</iframe><a href=\"javascript:go()\">label</a>]]>")]
    [InlineData("<noembed>", "<!DOCTYPE x PUBLIC \"</noembed><a href=javascript:go()>label</a>\">")]
    [InlineData("<script>", "<!--</script><a href=\"&#106;avascript&colon;go()\">label</a>-->")]
    [InlineData("<title>", "<!--</title><a x=\"--> <b\" href=\"javascript:go()\">label</a>")]
    [InlineData("<title>", "<b x=\"</title><a href=javascript:go()\">label</b>")]
    [InlineData("<div title='", "<!--'><a href=\"javascript:go()\">label</a>-->")]
    [InlineData("<a ", "<!-- href=\"javascript:go()\" -->label")]
    [InlineData("<a x='1' ", "<p href=\"javascript:go()\">label")]
    [InlineData("<a ", "<!--\nhref=\"javascript:go()\" -->label")]
    [InlineData("<math><mi ", "<!--\nhref=\"javascript:go()\" -->label")]
    public void RawMarkupInPiecesKeepsNoScriptAddress(string first, string second)
    {
        foreach (Document document in new[] { WithMarkup("", first, second), WithBlocks(first, second) })
        {
            string html = document.ToHtml(out _);

            Assert.Contains("label", html, StringComparison.Ordinal);
            using AngleSharp.Html.Dom.IHtmlDocument page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
            Assert.DoesNotContain(
                page.All.SelectMany(e => e.Attributes).Where(a => a.LocalName == "href"),
                a => ScriptLinks.IsScript(a.Value.TrimStart()));
        }
    }

    [Theory]
    [InlineData("<!-- <a href=\"https://example.com/\">x</a> -->")]
    [InlineData("<p title=\"a <b> c\"><a href=\"https://example.com/\">label</a></p>")]
    [InlineData("<code>href=\"javascript:go()\"</code> <a href=\"#x\">label</a>")]
    [InlineData("<script>if (a <b) x = 'href';</script>")]
    public void MarkupWithoutAHiddenScriptLinkIsWrittenAsItIs(string markup)
    {
        string html = WithMarkup(markup).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains(markup, html, StringComparison.Ordinal);
        Assert.Empty(warnings);
    }

    private static Document WithBlocks(params string[] blocks)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        foreach (string markup in blocks)
        {
            body.Blocks.Add(new BlockIsland(document, "html", markup));
        }

        return document;
    }

    [Fact]
    public void InlineMarkupKeepsTheTagWithoutItsAddress()
    {
        string html = WithMarkup("", "<a class=\"x\" href=\"javascript:go()\" title=\"t\">", "</a>").ToHtml();

        Assert.Contains("<a class=\"x\" title=\"t\"></a>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<p><a href=\"https://example.com\">javascript:</a></p>")]
    [InlineData("<!-- <a href=\"https://example.com/\"> --><p title=\"href=javascript:\">x</p>")]
    [InlineData("<svg><image href=\"data:image/svg+xml;base64,PHN2Zy8+\"/></svg>")]
    public void OtherMarkupIsWrittenAsItIs(string markup)
    {
        string html = WithMarkup(markup).ToHtml(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains(markup, html, StringComparison.Ordinal);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("<a href=\"data:text/html,x\"><text>label</text></a>")]
    [InlineData("<a xmlns:x=\"http://www.w3.org/1999/xlink\" href=\"#here\" x:href=\"javascript:go()\"><text>label</text></a>")]
    [InlineData("<a href=\"#here\"><set attributeName=\"href\" to=\"javascript:go()\"/><text>label</text></a>")]
    public void ABooksSvgPictureKeepsNoScriptAddress(string inner)
    {
        Document document = new();
        ImageData image = new(Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\">{inner}</svg>"), "image/svg+xml");
        document.AddSection().Body.AddParagraph().Inlines.Add(new Picture(document, image, 10, 10));
        using MemoryStream stream = new();

        EpubFormat.Save(document, stream);

        using ZipArchive zip = new(stream, ZipArchiveMode.Read);
        using StreamReader reader = new(Assert.Single(zip.Entries, e => e.Name.EndsWith(".svg", StringComparison.Ordinal)).Open());
        string svg = reader.ReadToEnd();
        Assert.Contains("label", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("data:text/html", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEquationLinkRunsNoScript()
    {
        Document document = HtmlFormat.Parse("<p><math><mi href=\"javascript:go()\">x</mi></math></p>");

        Assert.DoesNotContain("javascript:", document.ToHtml(), StringComparison.Ordinal);
        Assert.DoesNotContain(BookLinks(document), ScriptLinks.IsScript);
    }
}
