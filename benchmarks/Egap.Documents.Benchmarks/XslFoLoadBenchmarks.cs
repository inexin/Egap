using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Reading XSL-FO into a document, and laying it out, at three sizes: a manual of chapters with a contents list of leaders and
/// page-number citations, running headers, lists, tables and footnotes. XmlToFo runs the same manual as XML through an XSLT
/// 1.0 style sheet first.
/// </summary>
[MemoryDiagnoser]
public class XslFoLoadBenchmarks
{
    private string fo = "";
    private string xml = "";
    private XslFoStylesheet stylesheet = null!;

    [ParamsSource(nameof(Sizes))]
    public string Size { get; set; } = "Small";

    public static IEnumerable<string> Sizes => ["Small", "Medium", "Large"];

    private int Chapters => Size switch
    {
        "Small" => 2,
        "Medium" => 20,
        "Large" => 100,
        _ => throw new ArgumentOutOfRangeException(nameof(Size), Size, null),
    };

    [GlobalSetup]
    public void Setup()
    {
        xml = ManualXml(Chapters);
        stylesheet = XslFoStylesheet.Parse(ManualStylesheet);
        fo = Encoding.UTF8.GetString(stylesheet.Transform(Encoding.UTF8.GetBytes(xml), null, new DocumentLimits()));
    }

    [Benchmark]
    public int Parse() => XslFoFormat.Parse(fo).Sections.Count;

    [Benchmark]
    public int XmlToFo() => XslFoFormat.Load(new MemoryStream(Encoding.UTF8.GetBytes(xml)), new XslFoLoadOptions { Stylesheet = stylesheet }).Sections.Count;

    [Benchmark]
    public int ParseAndLayout() => XslFoFormat.Parse(fo).Layout().Pages.Count;

    /// <summary>A manual in a small DocBook-like vocabulary of chapters, sections, paragraphs, lists, tables and notes.</summary>
    public static string ManualXml(int chapters)
    {
        StringBuilder s = new("<?xml version=\"1.0\"?>\n<book><title>Field manual</title>\n");
        for (int c = 1; c <= chapters; c++)
        {
            s.Append(CultureInfo.InvariantCulture, $"<chapter id=\"ch{c}\"><title>Chapter {c}: Operating the unit</title>\n");
            for (int n = 1; n <= 4; n++)
            {
                s.Append(CultureInfo.InvariantCulture, $"<section id=\"s{c}-{n}\"><title>Section {c}.{n}</title>\n");
                for (int p = 0; p < 3; p++)
                {
                    s.Append("<para>The unit is set up before the first run, and every setting is checked against the table in ")
                        .Append(CultureInfo.InvariantCulture, $"<xref linkend=\"s{c}-{(n % 4) + 1}\"/>. Keep the cover closed while it runs")
                        .Append(p == 1 ? "<footnote>Open it only when the light is off.</footnote>" : "")
                        .Append(", and write each reading in the log, with the time and the operator's initials, so the next shift can see what changed.</para>\n");
                }

                s.Append("<itemizedlist><listitem>Check the supply.</listitem><listitem>Check the seals.</listitem><listitem>Start the unit.</listitem></itemizedlist>\n");
                s.Append("<table><row><entry>Setting</entry><entry>Value</entry></row>");
                for (int r = 1; r <= 4; r++)
                {
                    s.Append(CultureInfo.InvariantCulture, $"<row><entry>Setting {r}</entry><entry>{r * 12.5:0.0}</entry></row>");
                }

                s.Append("</table></section>\n");
            }

            s.Append("</chapter>\n");
        }

        return s.Append("</book>").ToString();
    }

    /// <summary>The style sheet that turns <see cref="ManualXml"/> into XSL-FO.</summary>
    public const string ManualStylesheet = """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <xsl:template match="/book">
            <fo:root font-family="serif" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="page" page-width="210mm" page-height="297mm" margin="15mm 20mm">
                  <fo:region-body margin="15mm 0"/><fo:region-before extent="10mm"/><fo:region-after extent="10mm"/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="page">
                <fo:static-content flow-name="xsl-region-before"><fo:block text-align="end" font-size="8pt"><fo:retrieve-marker retrieve-class-name="chapter"/></fo:block></fo:static-content>
                <fo:static-content flow-name="xsl-region-after"><fo:block text-align="center" font-size="8pt">Page <fo:page-number/></fo:block></fo:static-content>
                <fo:static-content flow-name="xsl-footnote-separator"><fo:block><fo:leader leader-pattern="rule" leader-length="30%"/></fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body">
                  <fo:block font-size="20pt" font-weight="bold" space-after="12pt"><xsl:value-of select="title"/></fo:block>
                  <xsl:for-each select="chapter">
                    <fo:block text-align-last="justify"><fo:basic-link internal-destination="{@id}"><xsl:value-of select="title"/></fo:basic-link>
                      <fo:leader leader-pattern="dots"/><fo:page-number-citation ref-id="{@id}"/></fo:block>
                  </xsl:for-each>
                  <xsl:apply-templates select="chapter"/>
                </fo:flow>
              </fo:page-sequence>
            </fo:root>
          </xsl:template>
          <xsl:template match="chapter">
            <fo:block id="{@id}" break-before="page" font-size="16pt" font-weight="bold" space-after="10pt" role="H1">
              <fo:marker marker-class-name="chapter"><xsl:value-of select="title"/></fo:marker><xsl:value-of select="title"/></fo:block>
            <xsl:apply-templates select="section"/>
          </xsl:template>
          <xsl:template match="section">
            <fo:block id="{@id}" font-size="12pt" font-weight="bold" space-before="8pt" space-after="4pt" keep-with-next="always" role="H2"><xsl:value-of select="title"/></fo:block>
            <xsl:apply-templates select="para|itemizedlist|table"/>
          </xsl:template>
          <xsl:template match="para"><fo:block space-after="4pt" text-align="justify" hyphenate="true" language="en"><xsl:apply-templates/></fo:block></xsl:template>
          <xsl:template match="xref">see page <fo:page-number-citation ref-id="{@linkend}"/></xsl:template>
          <xsl:template match="footnote">
            <fo:footnote><fo:inline baseline-shift="super" font-size="7pt"><xsl:number level="any" count="footnote"/></fo:inline>
              <fo:footnote-body><fo:block font-size="8pt"><xsl:number level="any" count="footnote"/>. <xsl:apply-templates/></fo:block></fo:footnote-body></fo:footnote>
          </xsl:template>
          <xsl:template match="itemizedlist">
            <fo:list-block provisional-distance-between-starts="12pt" space-after="4pt">
              <xsl:for-each select="listitem">
                <fo:list-item><fo:list-item-label end-indent="label-end()"><fo:block>&#x2022;</fo:block></fo:list-item-label>
                  <fo:list-item-body start-indent="body-start()"><fo:block><xsl:apply-templates/></fo:block></fo:list-item-body></fo:list-item>
              </xsl:for-each>
            </fo:list-block>
          </xsl:template>
          <xsl:template match="table">
            <fo:table table-layout="fixed" width="100%" border="0.5pt solid black" space-after="6pt">
              <fo:table-column column-width="60%"/><fo:table-column column-width="40%"/>
              <fo:table-header font-weight="bold"><fo:table-row><xsl:for-each select="row[1]/entry"><fo:table-cell padding="2pt" border="0.5pt solid black"><fo:block><xsl:value-of select="."/></fo:block></fo:table-cell></xsl:for-each></fo:table-row></fo:table-header>
              <fo:table-body><xsl:for-each select="row[position() &gt; 1]"><fo:table-row><xsl:for-each select="entry"><fo:table-cell padding="2pt" border="0.5pt solid black"><fo:block><xsl:value-of select="."/></fo:block></fo:table-cell></xsl:for-each></fo:table-row></xsl:for-each></fo:table-body>
            </fo:table>
          </xsl:template>
        </xsl:stylesheet>
        """;
}
