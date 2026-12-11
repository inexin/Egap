using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>The FOP extensions the XSL-FO reader takes: fox:destination, fox:alt-text, fox:external-document and roles.</summary>
public sealed class XslFoExtensionTests
{
    private const string Masters = """
        <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="300pt" margin="20pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
        """;

    private static string Fo(string body, string beforeSequence = "") => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" xmlns:fox="http://xmlgraphics.apache.org/fop/extensions">
          {Masters}
          {beforeSequence}
          <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>
        </fo:root>
        """;

    private static PdfDocument Export(Document document)
    {
        MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Tagged = true });
        return PdfDocument.Open(stream.ToArray());
    }

    [Fact]
    public void DestinationsAreNamedAndUnknownOnesWarn()
    {
        Document document = XslFoFormat.Parse(Fo("""<fo:block id="intro">Intro</fo:block>""", """
            <fox:destination internal-destination="intro"/>
            <fox:destination internal-destination="missing"/>
            """), out IReadOnlyList<ConversionWarning> warnings);
        using PdfDocument pdf = Export(document);
        Assert.True(pdf.NamedDestinations.TryGet("intro", out _));
        Assert.Contains(warnings, w => w.Message.Contains("fox:destination naming an id", StringComparison.Ordinal));
    }

    [Fact]
    public void AltTextDescribesImagesInTaggedOutput()
    {
        Document document = XslFoFormat.Parse(Fo("""
            <fo:block><fo:instream-foreign-object fox:alt-text="A black square"><svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10"/></svg></fo:instream-foreign-object></fo:block>
            """), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Equal("A black square", Assert.Single(document.Descendants<Picture>()).Description);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("alt-text", StringComparison.Ordinal));
        using PdfDocument pdf = Export(document);
        Assert.Contains(pdf.Structure.Root!.DescendantsAndSelf(), e => e.Type == PdfStructureType.Figure && e.AlternateText == "A black square");
    }

    [Fact]
    public void RolesBecomeStructureTypes()
    {
        Document document = XslFoFormat.Parse(Fo("""
            <fo:block role="H1">Title</fo:block>
            <fo:block role="BlockQuote">Quoted</fo:block>
            <fo:block role="Fancy">Plain</fo:block>
            """), out IReadOnlyList<ConversionWarning> warnings);
        using PdfDocument pdf = Export(document);
        PdfStructureElement[] all = [.. pdf.Structure.Root!.DescendantsAndSelf()];
        Assert.Contains(all, e => e.Type == PdfStructureType.H1);
        Assert.Contains(all, e => e.Type.Name == "BlockQuote");
        Assert.DoesNotContain(all, e => e.Type.Name == "Fancy");
        Assert.Contains(warnings, w => w.Message.Contains("not standard PDF structure types", StringComparison.Ordinal));
    }

    [Fact]
    public void OtherExtensionsWarnAndAreLeftOut()
    {
        XslFoFormat.Parse(Fo("""<fo:block>Text</fo:block>""", """<fox:something/>"""), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Message == "FOP extension fox:something, left out");
    }

    [Fact]
    public void ExternalDocumentsAddTheirPages()
    {
        string folder = Directory.CreateTempSubdirectory("egap-fox-").FullName;
        try
        {
            Document source = new();
            Section section = source.AddSection();
            section.PageSetup.PageWidth = 300;
            section.PageSetup.PageHeight = 400;
            section.Body.AddParagraph().AddRun("External one");
            section.Body.AddParagraph().AddBreak(BreakKind.Page);
            section.Body.AddParagraph().AddRun("External two");
            section.Body.AddParagraph().AddBreak(BreakKind.Page);
            section.Body.AddParagraph().AddRun("External three");
            source.SaveAsPdf(Path.Combine(folder, "attached.pdf"));

            File.WriteAllText(Path.Combine(folder, "main.fo"), Fo("""<fo:block>Own page</fo:block>""").Replace("</fo:root>", """
                <fox:external-document src="attached.pdf" id="att" fox:alt-text="Attached page"/>
                <fox:external-document src="attached.pdf" pages="2-" page-width="200pt" page-height="200pt" text-align="center"/>
                </fo:root>
                """, StringComparison.Ordinal));
            Document document = XslFoFormat.Load(Path.Combine(folder, "main.fo"), out IReadOnlyList<ConversionWarning> warnings);
            Assert.True(warnings.Count == 0, string.Join("; ", warnings.Select(w => w.Message)));
            using PdfDocument pdf = Export(document);
            Assert.Equal(6, pdf.Pages.Count);
            Assert.Equal(300, pdf.Pages[1].MediaBox.Width, 1);
            Assert.Equal(400, pdf.Pages[1].MediaBox.Height, 1);
            Assert.Contains("External two", pdf.Pages[2].ExtractText(), StringComparison.Ordinal);
            Assert.Equal(200, pdf.Pages[5].MediaBox.Width, 1);
            Assert.Contains("External three", pdf.Pages[5].ExtractText(), StringComparison.Ordinal);
            Assert.True(pdf.NamedDestinations.TryGet("att", out PdfDestination att));
            Assert.Equal(1, att.GetPageIndex(pdf));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, 3, "1,2,3")]
    [InlineData("2-", 3, "2,3")]
    [InlineData("1-2, 3", 5, "1,2,3")]
    [InlineData("4-9", 5, "4,5")]
    [InlineData("x, 0-1", 2, "1")]
    public void PageRangesStayInTheFile(string? pages, int count, string expected)
    {
        Assert.Equal(expected, string.Join(",", XslFo.FoReader.PageNumbers(pages, count)));
    }
}
