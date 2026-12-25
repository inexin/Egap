using System.Text;

namespace Egap.Documents.Tests;

/// <summary>What XSL-FO input is held to, and values at the edges of what it may say.</summary>
public sealed class XslFoLimitTests
{
    private const string Masters = """<fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt" margin="10pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>""";

    private static string Root(string content) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" xmlns:fox="http://xmlgraphics.apache.org/fop/extensions">{Masters}{content}</fo:root>
        """;

    private static string Page(string flow) => Root($"""<fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>""");

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static string Nested(string open, string close, int count, string inside) => Repeat(open, count) + inside + Repeat(close, count);

    [Fact]
    public void ExpressionsThatAskTheirAncestorsForOtherPropertiesMayNotNestWithoutEnd()
    {
        // Properties the reader has no use of, so no ancestor computes one before something below asks for it.
        string[] names = ["color", "azimuth", "elevation", "pitch", "pitch-range", "richness", "stress", "speak", "volume"];

        // Each block's property asks its parent for the next one, so none can be computed before the one it asks for.
        string flow = "x";
        for (int i = 0; i < 9; i++)
        {
            string value = i < 8 ? $"from-parent({names[i + 1]})" : "black";
            flow = $"""<fo:block {names[i]}="{new string('(', 20)}{value}{new string(')', 20)}">{flow}</fo:block>""";
        }

        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Page(flow)));
    }

    [Fact]
    public void ABlockMayTakeAValueFromItsParentThroughManyLevels()
    {
        const string value = "((from-parent()))";
        Document document = XslFoFormat.Parse(Page($"""<fo:block color="red">{Nested($"""<fo:block color="{value}">""", "</fo:block>", 40, "x")}</fo:block>"""));
        Run run = Assert.Single(document.Descendants<Run>());
        Assert.Equal(DocumentColor.FromRgb(new Egami.Pixels.Rgba8(255, 0, 0, 255)), run.Format.Color);
    }

    [Theory]
    [InlineData("start-indent")]
    [InlineData("end-indent")]
    [InlineData("text-indent")]
    [InlineData("space-before")]
    [InlineData("margin-left")]
    public void NumbersTooLargeToHoldAreHeldToALimit(string property)
    {
        string huge = new('9', 400);
        string product = new string('9', 200) + "pt * " + new string('9', 200);
        foreach (string value in (string[])[huge + "pt", product, huge + "%", "-" + huge + "pt"])
        {
            Document document = XslFoFormat.Parse(Page($"""<fo:block {property}="{value}">x</fo:block>"""));
            Assert.NotEmpty(document.Descendants<Paragraph>());
        }
    }

    [Fact]
    public void HugeNumbersOnAContainerATableAndAPageMasterLoad()
    {
        string huge = new('9', 400);
        XslFoFormat.Parse(Page($"""<fo:block-container width="{huge}pt" margin-left="{huge}pt" background-color="red"><fo:block>x</fo:block></fo:block-container>"""));
        XslFoFormat.Parse(Page($"""<fo:table width="{huge}pt" start-indent="{huge}pt"><fo:table-body><fo:table-row><fo:table-cell><fo:block>x</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>"""));
        XslFoFormat.Parse(Page("<fo:block>x</fo:block>").Replace("""margin="10pt" """.TrimEnd(), $"""margin="{huge}pt" """, StringComparison.Ordinal));
    }

    [Fact]
    public void AnExternalPdfPastAReadLimitIsLeftOutWithAWarning()
    {
        string deep = new string('[', 200) + new string(']', 200);
        // A sound cross-reference table, so the file opens and the page is only read when the pages are counted.
        StringBuilder pdf = new("%PDF-1.7\n");
        List<int> offsets = [];
        foreach (string body in (string[])["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", deep])
        {
            offsets.Add(pdf.Length);
            pdf.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }

        int xref = pdf.Length;
        pdf.Append("xref\n0 4\n0000000000 65535 f \n");
        offsets.ForEach(o => pdf.Append(o.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n"));
        pdf.Append("trailer\n<</Size 4/Root 1 0 R>>\nstartxref\n").Append(xref).Append("\n%%EOF");
        string source = "data:application/pdf;base64," + Convert.ToBase64String(Encoding.ASCII.GetBytes(pdf.ToString()));
        XslFoFormat.Parse(Root($"""<fox:external-document src="{source}"/>"""), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PictureDropped);
    }

    [Theory]
    [InlineData("""margin-left="-60pt" """)]
    [InlineData("""start-indent="-80pt" """)]
    public void ASideFloatPulledIntoTheMarginLoads(string indent)
    {
        Document document = XslFoFormat.Parse(Page($"""<fo:block>text<fo:float float="start"><fo:block-container width="50pt" {indent}><fo:block>Note</fo:block></fo:block-container></fo:float></fo:block>"""));
        Shape box = Assert.Single(document.Descendants<Shape>());
        Assert.True(box.Width > 0);
    }

    [Fact]
    public void MarkersShownAgainAndAgainAreHeldToATotalSize()
    {
        string marker = $"""<fo:marker marker-class-name="m">{new string('a', 1_000_000)}</fo:marker>""";
        string retrieve = Repeat("""<fo:retrieve-marker retrieve-class-name="m"/>""", 20);
        string fo = Root($"""
            <fo:page-sequence master-reference="p"><fo:static-content flow-name="xsl-region-before"><fo:block>{retrieve}</fo:block></fo:static-content>
            <fo:flow flow-name="xsl-region-body"><fo:block>{marker}x</fo:block></fo:flow></fo:page-sequence>
            """).Replace("<fo:region-body/>", """<fo:region-body/><fo:region-before extent="20pt"/>""", StringComparison.Ordinal);
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Message.Contains("retrieved markers", StringComparison.Ordinal));
        Assert.InRange(document.Descendants<Run>().Sum(r => (long)r.Text.Length), 1_000_000, 8_100_000);
    }

    [Fact]
    public void ATableWhoseFirstRowSpansTooManyColumnsIsRefused()
    {
        string cells = Repeat("""<fo:table-cell number-columns-spanned="1000"><fo:block/></fo:table-cell>""", 3);
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Page($"<fo:table><fo:table-body><fo:table-row>{cells}</fo:table-row></fo:table-body></fo:table>")));
    }

    [Fact]
    public void ALaterRowMayNotSpanPastTheColumnLimit()
    {
        string cells = Repeat("""<fo:table-cell number-columns-spanned="1000"><fo:block/></fo:table-cell>""", 3);
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Page($"<fo:table><fo:table-body><fo:table-row><fo:table-cell><fo:block/></fo:table-cell></fo:table-row><fo:table-row>{cells}</fo:table-row></fo:table-body></fo:table>")));
    }

    [Fact]
    public void ColumnsRepeatedOverManyTablesAreHeldToATotal()
    {
        string table = """<fo:table><fo:table-column number-columns-repeated="1000"/><fo:table-body><fo:table-row><fo:table-cell><fo:block/></fo:table-cell></fo:table-row></fo:table-body></fo:table>""";
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Page(Repeat(table, 300))));
    }

    [Fact]
    public void CellsSpanningManyRowsAreHeldToATotal()
    {
        string spanning = Repeat("""<fo:table-cell number-rows-spanned="10000"><fo:block/></fo:table-cell>""", 100);
        string rows = Repeat("<fo:table-row/>", 2600);
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Page($"<fo:table><fo:table-body><fo:table-row>{spanning}</fo:table-row>{rows}</fo:table-body></fo:table>")));
    }

    [Fact]
    public void ACellSpanningThousandsOfRowsLoads()
    {
        string first = """<fo:table-row><fo:table-cell number-rows-spanned="3000"><fo:block>side</fo:block></fo:table-cell><fo:table-cell><fo:block>a</fo:block></fo:table-cell></fo:table-row>""";
        string rows = Repeat("<fo:table-row><fo:table-cell><fo:block>b</fo:block></fo:table-cell></fo:table-row>", 2999);
        Document document = XslFoFormat.Parse(Page($"<fo:table><fo:table-body>{first}{rows}</fo:table-body></fo:table>"));
        Table table = Assert.Single(document.Descendants<Table>());
        Assert.Equal(3000, table.Rows.Count);
        Assert.All(table.Rows, r => Assert.Equal(2, r.Cells.Count));
    }

    private const string Copy = """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <xsl:template match="/">
            <fo:root><fo:layout-master-set><fo:simple-page-master master-name="p"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body"><fo:block><xsl:apply-templates/></fo:block></fo:flow></fo:page-sequence></fo:root>
          </xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public void XmlForAStyleSheetMayNestNoDeeperThanTheLimit()
    {
        XslFoLoadOptions options = new() { Stylesheet = XslFoStylesheet.Parse(Copy) };
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Nested("<a>", "</a>", 300, "x"), options));
        Assert.Contains("x", XslFoFormat.Parse(Nested("<a>", "</a>", 256, "x"), options).ToText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AFileNamedAsItsOwnStyleSheetIsNotRun()
    {
        string folder = Directory.CreateTempSubdirectory("egap-fo").FullName;
        try
        {
            string path = Path.Combine(folder, "self.xml");
            File.WriteAllText(path, """<?xml-stylesheet type="text/xsl" href="self.xml"?>""" + Copy);
            DocumentException e = Assert.Throws<DocumentException>(() => Egap.Documents.Pdf.PdfConvert.FromFile(path, new Egap.Documents.Pdf.PdfConvertOptions { ApplyStylesheetInstruction = true }));
            Assert.Contains("itself", e.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
