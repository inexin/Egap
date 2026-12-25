using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Odf;

namespace Egap.Documents.Tests;

/// <summary>What the ODT reader and writer hold to on files that name content many times over, and what they keep of it.</summary>
public sealed class OdtLimitTests
{
    private const string Namespaces =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\"";

    private const string TextType = "application/vnd.oasis.opendocument.text";

    private static readonly XNamespace TextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace TableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    // A limit small enough to reach with little content: repeated content may be a sixteenth of it, 1 MiB.
    private static readonly DocumentLimits Tight = new() { MaxTotalSize = 16 * 1024 * 1024 };

    private static byte[] Flat(string body, string styles = "", string automatic = "", string masters = "")
    {
        return Encoding.UTF8.GetBytes($"<office:document {Namespaces} office:version=\"1.3\" office:mimetype=\"{TextType}\">"
            + $"<office:styles>{styles}</office:styles><office:automatic-styles>{automatic}</office:automatic-styles>"
            + $"<office:master-styles>{masters}</office:master-styles><office:body><office:text>{body}</office:text></office:body></office:document>");
    }

    private static Document Load(byte[] bytes, DocumentLimits? limits = null)
    {
        return OdtFormat.Load(new MemoryStream(bytes), new OdtLoadOptions { Limits = limits ?? new DocumentLimits() });
    }

    private static byte[] Save(Document document)
    {
        using MemoryStream stream = new();
        OdtFormat.Save(document, stream);
        return stream.ToArray();
    }

    private static XElement ContentOf(byte[] package)
    {
        using ZipArchive zip = new(new MemoryStream(package), ZipArchiveMode.Read);
        using Stream stream = zip.GetEntry("content.xml")!.Open();
        return XElement.Load(stream);
    }

    private static string Repeated(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    // ---- Repeated content ----

    [Theory]
    [InlineData(100, 1)]
    [InlineData(1, 100)]
    [InlineData(10, 10)]
    public void RepeatedCellsAndRowsOfMuchContentAreLimited(int rows, int columns)
    {
        byte[] file = Flat($"<table:table><table:table-column/><table:table-row table:number-rows-repeated=\"{rows}\">"
            + $"<table:table-cell table:number-columns-repeated=\"{columns}\"><text:p>{new string('x', 20_000)}</text:p></table:table-cell></table:table-row></table:table>");

        Assert.Throws<DocumentLimitException>(() => Load(file, Tight));
    }

    [Fact]
    public void RepeatedEmptyCellsLoad()
    {
        byte[] file = Flat("<table:table><table:table-column/><table:table-row table:number-rows-repeated=\"200\">"
            + "<table:table-cell table:number-columns-repeated=\"20\"><text:p/></table:table-cell></table:table-row></table:table>");

        Table table = Load(file).Descendants<Table>().Single();

        Assert.Equal(200, table.Rows.Count);
        Assert.Equal(20, table.Rows[0].Cells.Count);
    }

    [Fact]
    public void RowsWithoutCellsAreLimited()
    {
        byte[] file = Flat("<table:table>" + Repeated("<table:table-row table:number-rows-repeated=\"1024\"/>", 100) + "</table:table>");

        Assert.Throws<DocumentLimitException>(() => Load(file));
    }

    [Fact]
    public void AHeaderThatManySectionsTakeIsLimited()
    {
        byte[] file = Flat(Repeated("<text:p text:style-name=\"P\"/>", 40),
            automatic: "<style:style style:name=\"P\" style:family=\"paragraph\" style:master-page-name=\"Standard\"/>",
            masters: $"<style:master-page style:name=\"Standard\"><style:header><text:p>{new string('x', 40_000)}</text:p></style:header></style:master-page>");

        Assert.Throws<DocumentLimitException>(() => Load(file, Tight));
    }

    // ---- Tracked deletions ----

    private static string Region(string id, string content) =>
        $"<text:changed-region text:id=\"{id}\"><text:deletion>{content}</text:deletion></text:changed-region>";

    private static string Change(string id) => $"<text:change text:change-id=\"{id}\"/>";

    [Fact]
    public void DeletionsThatEachHoldTheNextTwiceAreLimited()
    {
        StringBuilder regions = new();
        for (int k = 0; k < 12; k++)
        {
            regions.Append(Region($"c{k}", $"<text:p>{new string('x', 500)}{Change($"c{k + 1}")}{Change($"c{k + 1}")}</text:p>"));
        }

        regions.Append(Region("c12", "<text:p>end</text:p>"));
        byte[] file = Flat($"<text:tracked-changes>{regions}</text:tracked-changes><text:p>{Change("c0")}</text:p>");

        Assert.Throws<DocumentLimitException>(() => Load(file, Tight));
    }

    [Fact]
    public void ADeletionThatHoldsItselfIsReadOnce()
    {
        byte[] file = Flat($"<text:tracked-changes>{Region("a", $"<text:p>gone{Change("a")}</text:p>")}</text:tracked-changes><text:p>kept{Change("a")}</text:p>");

        Assert.Equal("keptgone", Load(file).Descendants<Paragraph>().Single().GetText().Trim());
    }

    [Fact]
    public void ADeletionBetweenBlocksThatHoldsItselfIsReadOnce()
    {
        // The table makes a reader that does follow the deletion into itself stop at the cell limit.
        string table = "<table:table><table:table-column/><table:table-row table:number-rows-repeated=\"1000\"><table:table-cell table:number-columns-repeated=\"8\"/></table:table-row></table:table>";
        byte[] file = Flat($"<text:tracked-changes>{Region("a", table + Change("a"))}</text:tracked-changes>{Change("a")}<text:p>kept</text:p>");

        Assert.Single(Load(file).Descendants<Table>());
    }

    [Fact]
    public void DeletionsNestedInDeletionsAreHeldToTheDepthLimit()
    {
        string regions = string.Concat(Enumerable.Range(0, 400).Select(k => Region($"c{k}", Change($"c{k + 1}"))));
        byte[] file = Flat($"<text:tracked-changes>{regions}{Region("c400", "<text:p>end</text:p>")}</text:tracked-changes>{Change("c0")}");

        Assert.Throws<DocumentLimitException>(() => Load(file));
    }

    // ---- Styles ----

    [Fact]
    public void StyleParentsAreFollowedSoFar()
    {
        StringBuilder styles = new("<style:style style:name=\"s0\" style:family=\"paragraph\"><style:paragraph-properties fo:break-before=\"column\"/></style:style>");
        for (int i = 1; i <= 200; i++)
        {
            styles.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"s{i}\" style:family=\"paragraph\" style:parent-style-name=\"s{i - 1}\"/>");
        }

        Document document = Load(Flat("<text:p text:style-name=\"s10\">near</text:p><text:p text:style-name=\"s200\">far</text:p>", styles.ToString()));

        List<Paragraph> paragraphs = [.. document.Descendants<Paragraph>()];
        Assert.Single(paragraphs[0].Inlines.OfType<Break>());
        Assert.Empty(paragraphs[1].Inlines.OfType<Break>());
        Assert.InRange(document.Styles.OfType<ParagraphStyle>().Max(s => s.BasedOnChain().Count()), 2, 64);
    }

    // ---- Formulas ----

    [Fact]
    public void AFormulaManyFramesNameIsConvertedOnce()
    {
        const string Frame = "<draw:frame text:anchor-type=\"as-char\" svg:width=\"1cm\" svg:height=\"1cm\"><draw:object xlink:href=\"./Object 1\"/></draw:frame>";
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", TextType);
            Add("META-INF/manifest.xml", "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\">"
                + "<manifest:file-entry manifest:full-path=\"Object 1/\" manifest:media-type=\"application/vnd.oasis.opendocument.formula\"/></manifest:manifest>");
            Add("content.xml", $"<office:document-content {Namespaces}><office:body><office:text><text:p>{Frame}{Frame}</text:p></office:text></office:body></office:document-content>");
            Add("Object 1/content.xml", "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow></math>");
        }

        List<Island> islands = [.. Load(stream.ToArray()).Descendants<Island>()];

        Assert.Equal(2, islands.Count);
        Assert.NotEmpty(islands[0].Text);
        Assert.Same(islands[0].Text, islands[1].Text);
    }

    // ---- Frames and pictures ----

    [Fact]
    public void ATextFrameThatGrowsWithItsTextHasNoWidth()
    {
        byte[] file = Flat("<text:p><draw:frame text:anchor-type=\"paragraph\"><draw:text-box fo:min-width=\"2cm\" fo:min-height=\"1cm\"><text:p>Some words here</text:p></draw:text-box></draw:frame></text:p>");

        Document document = Load(file);
        Shape shape = document.Descendants<Shape>().Single();
        Shape again = Load(Save(document)).Descendants<Shape>().Single();

        foreach (Shape s in (Shape[])[shape, again])
        {
            Assert.Equal(0, s.Width);
            Assert.Equal(28.35, s.Height, 2);
            Assert.True(s.FitToText);
        }
    }

    [Fact]
    public void ACroppedPictureKeepsItsCrop()
    {
        // A 1 x 1 PNG.
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        Document document = new();
        Picture picture = new(document, new ImageData(png, "image/png"), 100, 100) { Crop = (0.25, 0, 0.25, 0) };
        document.AddSection().Body.AddParagraph("").Inlines.Add(picture);

        (double left, double top, double right, double bottom) = Load(Save(document)).Descendants<Picture>().Single().Crop;

        Assert.Equal(0.25, left, 2);
        Assert.Equal(0, top, 2);
        Assert.Equal(0.25, right, 2);
        Assert.Equal(0, bottom, 2);
    }

    // ---- Nesting ----

    [Theory]
    [InlineData("table:table-columns", "<table:table>", "</table:table>")]
    [InlineData("table:table-row-group", "<table:table>", "</table:table>")]
    [InlineData("x:a", "<x:a xmlns:x=\"urn:x\">", "</x:a>")]
    public void DeeplyNestedColumnsRowsAndUnknownMarkupAreRefused(string element, string open, string close)
    {
        byte[] file = Flat(open + Repeated($"<{element}>", 3000) + Repeated($"</{element}>", 3000) + close);

        Assert.Throws<DocumentLimitException>(() => Load(file));
    }

    // ---- Writing ----

    [Fact]
    public void ADatePictureWithCharactersXmlCannotHoldSaves()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("").AddField("DATE \\@ \"d'\u0001\ud800'M\"", "1");

        Assert.Contains(ContentOf(Save(document)).Descendants(TextNs + "date"), e => e.Value == "1");
    }

    [Fact]
    public void AHeadingWithoutNumberingStaysWithoutIt()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List list = document.Lists.AddNumbered();
        ParagraphStyle numbered = document.Styles.AddParagraphStyle("Numbered", "Numbered");
        numbered.ParagraphFormat.OutlineLevel = 0;
        numbered.ParagraphFormat.List = list;
        ParagraphStyle plain = document.Styles.AddParagraphStyle("Plain", "Plain");
        plain.ParagraphFormat.OutlineLevel = 0;
        plain.ParagraphFormat.List = List.None;
        ParagraphStyle without = document.Styles.AddParagraphStyle("Without", "Without");
        without.ParagraphFormat.OutlineLevel = 0;
        foreach (ParagraphStyle style in (ParagraphStyle[])[numbered, plain, without, numbered])
        {
            body.AddParagraph("Heading").Style = style;
        }

        List<XElement> headings = [.. ContentOf(Save(document)).Descendants(TextNs + "h")];

        Assert.Equal([null, "true", "true", null], headings.Select(h => h.Attribute(TextNs + "is-list-header")?.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFieldWhoseResultHasChangesKeepsThem(bool inHeader)
    {
        Document document = new();
        Section section = document.AddSection();
        Paragraph paragraph = inHeader
            ? section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).Blocks.Add(new Paragraph(document))
            : section.Body.AddParagraph("");
        Field field = paragraph.AddField("DOCPROPERTY Client", "3");
        Run old = (Run)field.ResultNodes.Single();
        old.Revision = new Revision(RevisionKind.Deletion, "Ann", null);
        Run value = new(document, "4") { Revision = new Revision(RevisionKind.Insertion, "Ann", null) };
        paragraph.Inlines.Insert(paragraph.Inlines.IndexOf(old) + 1, value);

        Document read = Load(Save(document));
        IEnumerable<Run> runs = read.Descendants<Run>();

        if (inHeader)
        {
            // Headers have no tracked changes: the field holds the value after them.
            Assert.Equal("4", read.Descendants<FieldStart>().Single().GetField()!.Result);
        }
        else
        {
            Assert.Equal(RevisionKind.Deletion, runs.Single(r => r.Text == "3").Revision?.Kind);
            Assert.Equal(RevisionKind.Insertion, runs.Single(r => r.Text == "4").Revision?.Kind);
        }
    }

    [Fact]
    public void WideSpansWriteRunsOfCoveredCells()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Table table = body.Blocks.Add(new Table(document));
        Row first = table.Rows.Add(new Row(document));
        for (int i = 0; i < 10; i++)
        {
            Cell cell = first.Cells.Add(new Cell(document));
            cell.Format.GridSpan = 1000;
            cell.Blocks.Add(new Paragraph(document));
        }

        for (int r = 0; r < 20; r++)
        {
            table.Rows.Add(new Row(document)).Cells.Add(new Cell(document)).Blocks.Add(new Paragraph(document));
        }

        XElement content = ContentOf(Save(document));

        Assert.Equal(1024, content.Descendants(TableNs + "table-column").Count());
        Assert.InRange(content.Descendants(TableNs + "covered-table-cell").Count(), 1, 100);
        Assert.Equal(10, content.Descendants(TableNs + "table-row").First().Elements(TableNs + "table-cell").Count());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void KeptMarkupNamingManyStylesSavesInTime()
    {
        string styles = string.Concat(Enumerable.Range(0, 30_000).Select(i => $"<style:style style:name=\"a{i}\" style:family=\"text\"/>"));
        byte[] file = Flat("<x:a xmlns:x=\"urn:x\">" + Repeated("<x:y x:style-name=\"q\"/>", 60_000) + "</x:a><text:p/>", automatic: styles);
        Document document = Load(file);
        Stopwatch watch = Stopwatch.StartNew();

        Save(document);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }
}
