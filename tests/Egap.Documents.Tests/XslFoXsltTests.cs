using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>XML turned into XSL-FO by an XSLT 1.0 style sheet before it is read.</summary>
public sealed class XslFoXsltTests
{
    private const string Invoice = """
        <?xml version="1.0"?>
        <invoice number="2026-117">
          <customer>Fjord Paper AS</customer>
          <line><item>Paper, A4</item><qty>3</qty><price>49.50</price></line>
          <line><item>Toner</item><qty>1</qty><price>420.00</price></line>
        </invoice>
        """;

    private const string InvoiceStylesheet = """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <xsl:param name="currency" select="'NOK'"/>
          <xsl:template match="/invoice">
            <fo:root>
              <fo:layout-master-set><fo:simple-page-master master-name="a4" page-width="210mm" page-height="297mm" margin="20mm"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="a4"><fo:flow flow-name="xsl-region-body">
                <fo:block font-size="16pt">Invoice <xsl:value-of select="@number"/></fo:block>
                <fo:block>To <xsl:value-of select="customer"/></fo:block>
                <fo:table><fo:table-body>
                  <xsl:for-each select="line">
                    <fo:table-row>
                      <fo:table-cell><fo:block><xsl:value-of select="item"/></fo:block></fo:table-cell>
                      <fo:table-cell><fo:block><xsl:value-of select="format-number(qty * price, '0.00')"/><xsl:text> </xsl:text><xsl:value-of select="$currency"/></fo:block></fo:table-cell>
                    </fo:table-row>
                  </xsl:for-each>
                </fo:table-body></fo:table>
                <fo:block>Total <xsl:value-of select="format-number(sum(line/price) , '0.00')"/></fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
          </xsl:template>
        </xsl:stylesheet>
        """;

    private static string Text(Document document) =>
        string.Join("\n", document.Layout().Pages.SelectMany(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>()).Select(l => l.Text.Trim('\u200b').Trim()));

    private static Document Read(string xml, XslFoLoadOptions options) => XslFoFormat.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), options);

    [Fact]
    public void AStylesheetTurnsXmlIntoTheDocument()
    {
        Document document = Read(Invoice, new XslFoLoadOptions { Stylesheet = XslFoStylesheet.Parse(InvoiceStylesheet) });
        string text = Text(document);
        Assert.Contains("Invoice 2026-117", text, StringComparison.Ordinal);
        Assert.Contains("To Fjord Paper AS", text, StringComparison.Ordinal);
        Assert.Contains("148.50 NOK", text, StringComparison.Ordinal);
        Assert.Single(document.Sections[0].Body.Blocks.OfType<Table>());
    }

    [Fact]
    public void ParametersReachTheStylesheet()
    {
        Document document = Read(Invoice, new XslFoLoadOptions
        {
            Stylesheet = XslFoStylesheet.Parse(InvoiceStylesheet),
            StylesheetParameters = new Dictionary<string, string> { ["currency"] = "EUR" },
        });
        Assert.Contains("420.00 EUR", Text(document), StringComparison.Ordinal);
    }

    [Fact]
    public void TheStylesheetInstructionIsFollowedOnlyWhenAsked()
    {
        string xml = Invoice.Replace("<?xml version=\"1.0\"?>", "<?xml version=\"1.0\"?>\n<?xml-stylesheet type=\"text/xsl\" href=\"invoice.xsl\"?>", StringComparison.Ordinal);
        Uri asked = null!;
        XslFoLoadOptions options = new()
        {
            BaseUri = new Uri("file:///c:/docs/"),
            ResourceResolver = uri => (asked = uri).AbsolutePath.EndsWith("/invoice.xsl", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetBytes(InvoiceStylesheet) : null,
            ApplyStylesheetInstruction = true,
        };
        Assert.Contains("Invoice 2026-117", Text(Read(xml, options)), StringComparison.Ordinal);
        Assert.Equal("file:///c:/docs/invoice.xsl", asked.AbsoluteUri);

        DocumentException refused = Assert.Throws<DocumentException>(() => Read(xml, new XslFoLoadOptions()));
        Assert.Contains("fo:root", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invoice.xsl")]
    [InlineData("missing.xsl")]
    public void ConvertingAFileRunsItsNamedStyleSheetOnlyWhenAsked(string href)
    {
        string folder = Directory.CreateTempSubdirectory("egap-fo").FullName;
        try
        {
            string path = Path.Combine(folder, "invoice.xml");
            File.WriteAllText(path, Invoice.Replace("<?xml version=\"1.0\"?>", $"<?xml version=\"1.0\"?>\n<?xml-stylesheet type=\"text/xsl\" href=\"{href}\"?>", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(folder, "invoice.xsl"), InvoiceStylesheet);

            // The named style sheet is not looked for, so one that is missing is refused the same way.
            DocumentException e = Assert.Throws<DocumentException>(() => Documents.Pdf.PdfConvert.FromFile(path));
            Assert.Contains($"names a style sheet ({href})", e.Message, StringComparison.Ordinal);

            using Egap.Pdf.PdfDocument passed = Documents.Pdf.PdfConvert.FromFile(path, new Documents.Pdf.PdfConvertOptions { Stylesheet = XslFoStylesheet.Parse(InvoiceStylesheet) });
            Assert.Single(passed.Pages);

            if (href == "invoice.xsl")
            {
                using Egap.Pdf.PdfDocument applied = Documents.Pdf.PdfConvert.FromFile(path, new Documents.Pdf.PdfConvertOptions { ApplyStylesheetInstruction = true });
                Assert.Single(applied.Pages);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("3.0")]
    public void LaterXsltVersionsAreRefused(string version)
    {
        DocumentException e = Assert.Throws<DocumentException>(() => XslFoStylesheet.Parse(InvoiceStylesheet.Replace("version=\"1.0\"", $"version=\"{version}\"", StringComparison.Ordinal)));
        Assert.Contains("only XSLT 1.0", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptsAndTheDocumentFunctionAreOff()
    {
        string withDocument = InvoiceStylesheet.Replace("<xsl:value-of select=\"customer\"/>", "<xsl:value-of select=\"document('secret.xml')\"/>", StringComparison.Ordinal);
        Assert.Throws<DocumentException>(() => Read(Invoice, new XslFoLoadOptions { Stylesheet = XslFoStylesheet.Parse(withDocument) }));

        string withScript = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:msxsl="urn:schemas-microsoft-com:xslt" xmlns:u="urn:u">
              <msxsl:script language="C#" implements-prefix="u">public string F() { return "x"; }</msxsl:script>
              <xsl:template match="/"><xsl:value-of select="u:F()"/></xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Throws<DocumentException>(() => Read(Invoice, new XslFoLoadOptions { Stylesheet = XslFoStylesheet.Parse(withScript) }));
    }

    [Fact]
    public void DocumentTypeDeclarationsInTheInputAreRefused()
    {
        string xml = """<?xml version="1.0"?><!DOCTYPE invoice [<!ENTITY a "aaaaaaaa">]><invoice number="&a;"/>""";
        Assert.Throws<DocumentException>(() => Read(xml, new XslFoLoadOptions { Stylesheet = XslFoStylesheet.Parse(InvoiceStylesheet) }));
    }

    [Fact]
    public void IncludesNeedAResolverAndStayInItsFolder()
    {
        string folder = Directory.CreateTempSubdirectory("egap-xslt-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "main.xsl"), """
                <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:include href="part.xsl"/></xsl:stylesheet>
                """);
            File.WriteAllText(Path.Combine(folder, "part.xsl"), InvoiceStylesheet);
            Assert.Throws<DocumentException>(() => XslFoStylesheet.Load(Path.Combine(folder, "main.xsl")));

            XslFoStylesheet sheet = XslFoStylesheet.Load(Path.Combine(folder, "main.xsl"), XslFoStylesheet.FolderResolver(folder));
            Assert.Contains("Invoice 2026-117", Text(Read(Invoice, new XslFoLoadOptions { Stylesheet = sheet })), StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(folder, "outside.xsl"), """
                <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:include href="../escape.xsl"/></xsl:stylesheet>
                """);
            Assert.Throws<DocumentException>(() => XslFoStylesheet.Load(Path.Combine(folder, "outside.xsl"), XslFoStylesheet.FolderResolver(folder)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void OutputPastTheLimitStops()
    {
        // Nested loops over the input's nodes write far more than the limit, without deep recursion.
        string big = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:variable name="all" select="//node()"/>
              <xsl:template match="/"><r><xsl:for-each select="$all"><xsl:for-each select="$all"><xsl:for-each select="$all"><x>0123456789</x></xsl:for-each></xsl:for-each></xsl:for-each></r></xsl:template>
            </xsl:stylesheet>
            """;
        XslFoLoadOptions options = new() { Stylesheet = XslFoStylesheet.Parse(big), Limits = new DocumentLimits { MaxPartSize = 10_000 } };
        Assert.Throws<DocumentLimitException>(() => Read(Invoice, options));
    }
}
