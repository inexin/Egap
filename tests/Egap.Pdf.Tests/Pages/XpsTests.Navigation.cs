using System.Text;

namespace Egap.Pdf.Tests.Pages;

public sealed partial class XpsTests
{
    private static string Box(int x, int y, string extra = "") =>
        $"<Path Data=\"M {x},{y} L {x + 40},{y} {x + 40},{y + 20} {x},{y + 20} Z\" Fill=\"#0000FF\" {extra}/>";

    // 16.2.1 NavigateUri on a path and a canvas, 16.2.3 addressing
    [Theory]
    [InlineData(Microsoft)]
    [InlineData(OpenXps)]
    public void HyperlinksBecomeLinkAnnotations(string ns)
    {
        XpsFile xps = new(ns);
        xps.Document(
            Page(
                Box(0, 0, "FixedPage.NavigateUri=\"https://example.org/a b\"")
                + $"<Canvas FixedPage.NavigateUri=\"../FixedDocument.fdoc#there\">{Box(0, 40)}</Canvas>"
                + Box(0, 80, "FixedPage.NavigateUri=\"/FixedDocumentSequence.fdseq#2\""), 192, 192),
            Page(Box(96, 96, "Name=\"there\""), 192, 192));
        xps.Targets["/Documents/1/Pages/2.fpage"] = ["there"];

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfLinkAnnotation[] links = [.. pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()];
        Assert.Equal(3, links.Length);
        Assert.Equal("https://example.org/a%20b", Assert.IsType<PdfUriAction>(links[0].Action).Uri);
        Assert.Equal((0, 144 - 15, 30, 144), (links[0].Rectangle.Left, links[0].Rectangle.Bottom, links[0].Rectangle.Right, links[0].Rectangle.Top));
        PdfDestination named = links[1].Destination!;
        Assert.Equal((1, 72.0, 72.0), (named.GetPageIndex(pdf), named.Left, named.Top));
        Assert.Equal(1, links[2].Destination!.GetPageIndex(pdf));
        Assert.True(pdf.NamedDestinations.TryGet("there", out PdfDestination there));
        Assert.Equal(1, there.GetPageIndex(pdf));
        Assert.Empty(pdf.Warnings);
    }

    // ECMA-388 16.2.3: a listed name that no element has goes to the top of its page; an unknown one is ignored
    [Fact]
    public void AMissingNameGoesToItsPageAndAnUnknownOneToTheStart()
    {
        XpsFile xps = new();
        xps.Document(
            Page(Box(0, 0, "FixedPage.NavigateUri=\"../FixedDocument.fdoc#gone\"") + Box(0, 40, "FixedPage.NavigateUri=\"../FixedDocument.fdoc#never\""), 96, 96),
            Page("", 96, 96));
        xps.Targets["/Documents/1/Pages/2.fpage"] = ["gone"];

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfDestination[] destinations = [.. pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>().Select(l => l.Destination!)];
        Assert.Equal((1, 72.0), (destinations[0].GetPageIndex(pdf), destinations[0].Top));
        Assert.Equal((0, 72.0), (destinations[1].GetPageIndex(pdf), destinations[1].Top));
    }

    // 16.2 a script address is not carried over, and the option leaves links out
    [Fact]
    public void ScriptLinksAreLeftOutAndSoAreAllWhenNotAskedFor()
    {
        XpsFile xps = new();
        xps.Document(Page(Box(0, 0, "FixedPage.NavigateUri=\"javascript:alert(1)\"") + Box(0, 40, "FixedPage.NavigateUri=\"https://example.org/\""), 96, 96));
        byte[] file = xps.Bytes();

        using PdfDocument pdf = PdfDocument.FromXps(file);
        using PdfDocument without = PdfDocument.FromXps(file, new PdfXpsOptions { Links = false });

        Assert.Single(pdf.Pages[0].Annotations);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.XpsFeatureIgnored);
        Assert.Empty(without.Pages[0].Annotations);
    }

    // 16.1.1 document outline
    [Fact]
    public void TheOutlineBecomesBookmarks()
    {
        XpsFile xps = new();
        xps.Document(Page(Box(0, 0, "Name=\"one\""), 96, 96), Page("", 96, 96));
        Structure(xps,
            "<DocumentStructure.Outline><DocumentOutline xml:lang=\"en-US\">"
            + "<OutlineEntry OutlineTarget=\"../FixedDocument.fdoc#one\" Description=\"One\"/>"
            + "<OutlineEntry OutlineLevel=\"2\" OutlineTarget=\"../FixedDocument.fdoc#two\" Description=\"Two\"/>"
            + "<OutlineEntry OutlineTarget=\"https://example.org/\" Description=\"Out\"/>"
            + "</DocumentOutline></DocumentStructure.Outline>");
        byte[] file = xps.Bytes();

        using PdfDocument pdf = PdfDocument.FromXps(file);
        using PdfDocument without = PdfDocument.FromXps(file, new PdfXpsOptions { Outline = false });

        Assert.Equal(["One", "Out"], pdf.Outline.Children.Select(i => i.Title));
        Assert.Equal("Two", Assert.Single(pdf.Outline.Children[0].Children).Title);
        Assert.Equal(0, pdf.Outline.Children[0].Destination!.GetPageIndex(pdf));
        Assert.IsType<PdfUriAction>(pdf.Outline.Children[1].Action);
        Assert.Empty(without.Outline.Children);
    }

    // 16.1.2 to 16.1.5: story fragments, a paragraph over two pages, a list, a table and a figure
    [Theory]
    [InlineData(Microsoft)]
    [InlineData(OpenXps)]
    public void StoryFragmentsBecomeTags(string ns)
    {
        XpsFile xps = new(ns);
        xps.Document(
            Page(
                Line("h", 20) + Line("p1", 40) + Line("m", 60) + Line("i", 80) + Line("c1", 100) + Line("c2", 120)
                + Box(0, 130, "Name=\"f\" AutomationProperties.Name=\"A blue box\"") + Line("loose", 180), 192, 192),
            Page(Line("p2", 20), 192, 192));
        Structure(xps, "<Story StoryName=\"body\"><StoryFragmentReference Page=\"1\"/><StoryFragmentReference Page=\"2\"/></Story>");
        Fragments(xps, 1,
            "<StoryFragment FragmentType=\"Header\"><ParagraphStructure><NamedElement NameReference=\"h\"/></ParagraphStructure></StoryFragment>"
            + "<StoryFragment StoryName=\"body\" FragmentType=\"Content\"><StoryBreak/>"
            + "<ListStructure><ListItemStructure Marker=\"m\"><ParagraphStructure><NamedElement NameReference=\"i\"/></ParagraphStructure></ListItemStructure></ListStructure>"
            + "<TableStructure><TableRowGroupStructure><TableRowStructure>"
            + "<TableCellStructure ColumnSpan=\"2\"><ParagraphStructure><NamedElement NameReference=\"c1\"/></ParagraphStructure></TableCellStructure>"
            + "<TableCellStructure><ParagraphStructure><NamedElement NameReference=\"c2\"/></ParagraphStructure></TableCellStructure>"
            + "</TableRowStructure></TableRowGroupStructure></TableStructure>"
            + "<FigureStructure><NamedElement NameReference=\"f\"/></FigureStructure>"
            + "<ParagraphStructure><NamedElement NameReference=\"p1\"/></ParagraphStructure></StoryFragment>");
        Fragments(xps, 2,
            "<StoryFragment StoryName=\"body\" FragmentType=\"Content\"><ParagraphStructure><NamedElement NameReference=\"p2\"/></ParagraphStructure><StoryBreak/></StoryFragment>");
        byte[] file = xps.Bytes();

        using PdfDocument pdf = PdfDocument.FromXps(file);
        using PdfDocument without = PdfDocument.FromXps(file, new PdfXpsOptions { Structure = false });

        Assert.True(pdf.Structure.IsMarked);
        Assert.Equal(
            "Document(Sect(L(LI(Lbl,LBody(P))),Table(TBody(TR(TD(P),TD(P)))),Figure,P),Div)",
            Tree(pdf.Structure.Root!));
        PdfStructureElement[] all = [.. pdf.Structure.Root!.DescendantsAndSelf()];
        Assert.Equal("A blue box", all.Single(e => e.Type == PdfStructureType.Figure).AlternateText);
        Assert.Equal(2, all.Single(e => e.Type == PdfStructureType.P && e.Parent!.Type == PdfStructureType.Sect).Children.Count);
        Assert.Contains("/Artifact BMC", Text(pdf.Pages[0]), StringComparison.Ordinal);
        Assert.False(without.Structure.Exists);
        Assert.Empty(pdf.Warnings);
    }

    // 16.1 a document with no story fragments is not tagged
    [Fact]
    public void WithoutStoryFragmentsThereAreNoTags()
    {
        XpsFile xps = new();
        xps.Document(Page(Line("a", 20), 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.False(pdf.Structure.Exists);
        Assert.DoesNotContain("BDC /P", Text(pdf.Pages[0]), StringComparison.Ordinal);
    }

    // 16.2.1 a link in tagged content has a Link element; 16.1 a canvas with a layer is one piece of content
    [Fact]
    public void LinksAndFadedCanvasesAreTaggedToo()
    {
        XpsFile xps = new();
        xps.Document(Page(
            $"<Canvas Opacity=\"0.5\">{Line("a", 20)}{Line("b", 40)}</Canvas>"
            + $"<Glyphs Name=\"l\" FontUri=\"{FontName}\" FontRenderingEmSize=\"12\" OriginX=\"4\" OriginY=\"60\" Fill=\"#000000\" UnicodeString=\"link\" FixedPage.NavigateUri=\"https://example.org/\"/>",
            96, 96));
        Fragments(xps, 1,
            "<StoryFragment><ParagraphStructure><NamedElement NameReference=\"a\"/></ParagraphStructure>"
            + "<ParagraphStructure><NamedElement NameReference=\"l\"/></ParagraphStructure></StoryFragment>");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("Document(P,P(Link))", Tree(pdf.Structure.Root!));
        Assert.Single(pdf.Pages[0].Annotations);
        Assert.Empty(pdf.Warnings);
    }

    // 17 core properties
    [Fact]
    public void CorePropertiesBecomeMetadata()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 96));
        xps.Add("/meta.xml", "application/vnd.openxmlformats-package.core-properties+xml", Encoding.UTF8.GetBytes(
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" "
            + "xmlns:dcterms=\"http://purl.org/dc/terms/\"><dc:title>A title</dc:title><dc:creator>A writer</dc:creator><dc:subject>A subject</dc:subject>"
            + "<cp:keywords>one, two</cp:keywords><dcterms:created>2020-03-04T05:06:07Z</dcterms:created></cp:coreProperties>"));
        xps.PackageRelationships.Add(("http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", "/meta.xml"));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(
            ("A title", "A writer", "A subject", "one, two", new DateTimeOffset(2020, 3, 4, 5, 6, 7, TimeSpan.Zero)),
            (pdf.Metadata.Title, pdf.Metadata.Author, pdf.Metadata.Subject, pdf.Metadata.Keywords, pdf.Metadata.CreationDate!.Value));
    }

    // 16: what a small file says over and over is not read or written without end
    [Fact]
    public void RepeatedOutlineAndStructureStayWithinTheirCost()
    {
        XpsFile xps = new();
        xps.Document(Page(Line("a", 20), 96, 96));
        Structure(xps, "<DocumentStructure.Outline><DocumentOutline>"
            + string.Concat(Enumerable.Repeat("<OutlineEntry OutlineTarget=\"../FixedDocument.fdoc#a\" Description=\"x\"/>", 20_000))
            + "</DocumentOutline></DocumentStructure.Outline>");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(10_000, pdf.Outline.Children.Count);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.XpsContentSkipped);
    }

    private static string Line(string name, int y) =>
        $"<Glyphs Name=\"{name}\" FontUri=\"{FontName}\" FontRenderingEmSize=\"12\" OriginX=\"4\" OriginY=\"{y}\" Fill=\"#000000\" UnicodeString=\"{name}\"/>";

    private static void Structure(XpsFile xps, string content)
    {
        xps.Add("/Documents/1/Structure/DocStructure.struct", "application/vnd.ms-package.xps-documentstructure+xml",
            $"<DocumentStructure xmlns=\"{Microsoft}/documentstructure\">{content}</DocumentStructure>");
        xps.Relate("/Documents/1/FixedDocument.fdoc", ("documentstructure", "Structure/DocStructure.struct"));
    }

    private static void Fragments(XpsFile xps, int page, string content)
    {
        xps.Add($"/Documents/1/Structure/{page}.frag", "application/vnd.ms-package.xps-storyfragments+xml",
            $"<StoryFragments xmlns=\"{Microsoft}/documentstructure\">{content}</StoryFragments>");
        xps.Relate($"/Documents/1/Pages/{page}.fpage", ("storyfragments", $"../Structure/{page}.frag"));
    }

    private static string Tree(PdfStructureElement element)
    {
        string kids = string.Join(',', element.Elements.Select(Tree));
        return kids.Length == 0 ? element.Type.Name : $"{element.Type.Name}({kids})";
    }
}
