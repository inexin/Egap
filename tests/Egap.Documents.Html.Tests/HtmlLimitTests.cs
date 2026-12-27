using System.Text;

using Egap.Documents.Layout;

namespace Egap.Documents.Html.Tests;

/// <summary>Numbers, repetition and nesting in a page stay within what the model holds.</summary>
public class HtmlLimitTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static string Repeat(string part, int count) => new StringBuilder(part.Length * count).Insert(0, part, count).ToString();

    private static Table TableOf(Document document) => document.Descendants<Table>().First();

    [Fact]
    public void FontFeatureSettingsAreReadOnceEachAndUpToAPoint()
    {
        string settings = string.Join(",", Enumerable.Range(0, 1000).Select(i => $"\"a{i:D3}\"")) + ",\"a000\" 2";
        Document document = HtmlFormat.Parse($"<style>p {{ font-feature-settings: {settings} }}</style>" + Repeat("<p>x</p>", 200));

        FontFeatures features = document.Descendants<Run>().Last().Format.Features!;
        Assert.Equal(256, features.Count);
        Assert.Equal(2, features.ValueOf("a000"));
    }

    [Fact]
    public void FormattingLeftUnclosedIsOpenedAgainOnlySoOften()
    {
        string html = string.Concat(Enumerable.Range(0, 200).Select(i => $"<p><b id=n{i}></p>")) + "<p>end";

        HtmlDocument parsed = HtmlParsing.Parse(html);

        Assert.InRange(parsed.Descendants().Count(n => n is HtmlElement { LocalName: "b" }), 1, 200 * 16);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormattingLeftOutIsWarnedOf(bool bytes)
    {
        string html = string.Concat(Enumerable.Range(0, 40).Select(i => $"<p><b id=n{i}></p>")) + "<p>end";

        IReadOnlyList<ConversionWarning> warnings;
        Document document = bytes
            ? HtmlFormat.Load(new MemoryStream(Encoding.UTF8.GetBytes(html)), out warnings)
            : HtmlFormat.Parse(html, out warnings);

        Assert.Contains("end", document.GetText(), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Theory]
    [InlineData("<p><b><i><u><font color=red><a href=x><em>a</em></a></font></u></i></b></p>")]
    [InlineData("<p><b>a<p><b>b<p><b>c<p><b>d<p><b>e<p><b>f<p><b>g<p><b>h<p><b>i<p><b>j<p><b>k<p><b>l<p><b>m<p><b>n<p><b>o<p><b>p<p><b>q<p><b>r")]
    public void OrdinaryFormattingIsNotTouched(string html)
    {
        Assert.Same(html, HtmlNestingGuard.Limit(html));
    }

    [Fact]
    public void FormattingIsCountedPerCell()
    {
        string html = "<table>" + string.Concat(Enumerable.Range(0, 100).Select(i => $"<tr><td><b id=n{i}>x")) + "</table>";

        Assert.Same(html, HtmlNestingGuard.Limit(html));
    }

    [Fact]
    public void ALongTableWithoutEndTagsKeepsItsRows()
    {
        Table table = TableOf(HtmlFormat.Parse("<table>" + Repeat("<tr><td>a<td>b", 3000) + "</table>"));

        Assert.Equal(3000, table.Rows.Count);
        Assert.All(table.Rows, r => Assert.Equal(2, r.Cells.Count));
    }

    [Theory]
    [InlineData("<dl>", "<dt>a<dd>b")]
    [InlineData("<ul>", "<li><p>a")]
    [InlineData("<select>", "<optgroup><option>a")]
    public void LongListsWithoutEndTagsAreNotDeep(string open, string item)
    {
        string html = open + Repeat(item, 5000);

        Assert.Same(html, HtmlNestingGuard.Limit(html));
    }

    [Fact]
    public void ANegativeListStartCountsFromZero()
    {
        Document document = HtmlFormat.Parse("<ol start='-1'><li>a</li></ol>", out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal("0.", document.Sections[0].Body.Paragraphs.Single().ListLabel!.Text);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void NestedListsKeepTheirOwnKind()
    {
        Document document = HtmlFormat.Parse("<ul><li>A<ol><li>one</li></ol></li><li>B<ul><li>x</li></ul></li><li>C<ol><li>two</li></ol></li></ul>");

        Dictionary<string, ListLabel> labels = document.Sections[0].Body.Paragraphs.ToDictionary(p => p.GetText(), p => p.ListLabel!);
        Assert.Equal(NumberStyle.Decimal, labels["one"].Format.NumberStyle);
        Assert.Equal(NumberStyle.Bullet, labels["x"].Format.NumberStyle);
        Assert.Equal("1.", labels["two"].Text);
        Assert.Equal((1, 1, 1), (labels["one"].Level, labels["x"].Level, labels["two"].Level));
    }

    [Theory]
    [InlineData("<p style='margin-top:1e308in;margin-left:1e308in;text-indent:-1e308in'>x</p>")]
    [InlineData("<p style='padding-left:1e308in;line-height:1e308;font-size:1e308%'>x</p>")]
    [InlineData("<style>@page { margin: 1e308in; size: 1e308in 1e308in }</style><p>x</p>")]
    [InlineData("<div style='display:flex;gap:1e999px'><p style='flex:1e999 1e999 1e999px'>a</p></div>")]
    [InlineData("<div style='display:grid;gap:1e999px;grid-template-columns:1e999fr 1e999%'><p>a</p></div>")]
    [InlineData("<table style='width:1e999%;border-spacing:1e999px'><tr><td style='width:1e999%;padding:1e999px'>a</td></tr></table>")]
    public void HugeNumbersAreHeldToWhatTheModelTakes(string html)
    {
        Document document = HtmlFormat.Parse(html);

        _ = document.Layout(Isolated).Pages.Count;
        Assert.Contains(document.Descendants<Run>(), r => r.Text.Length > 0);
    }

    [Theory]
    [InlineData("width:1e308cm")]
    [InlineData("height:1e308cm")]
    [InlineData("float:left;margin:-1e308cm;width:10px")]
    public void APictureWithAHugeSizeIsRead(string style)
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

        Document document = HtmlFormat.Parse($"<img src='data:image/png;base64,{png}' style='{style}'>");

        Picture picture = document.Descendants<Picture>().Single();
        Assert.True(double.IsFinite(picture.Width) && double.IsFinite(picture.Height));
    }

    [Theory]
    [InlineData("<table><tr><td style='padding:calc(-5px);width:calc(-5px)'>a</td></tr></table>")]
    [InlineData("<div style='display:grid;grid-template-columns:calc(-10px) 1fr'><p>a</p><p>b</p></div>")]
    [InlineData("<p style='padding:calc(-5px);border:1px solid'>a</p>")]
    public void NegativeCalcResultsAreHeldToZero(string html)
    {
        Document document = HtmlFormat.Parse(html);

        _ = document.Layout(Isolated).Pages.Count;
        Assert.Contains("a", document.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void NestedRubiesCountAgainstTheDepthLimit()
    {
        HtmlLoadOptions options = new() { Limits = new DocumentLimits { MaxDepth = 20 } };

        Document document = HtmlFormat.Parse(Repeat("<ruby>", 200) + "deep", out IReadOnlyList<ConversionWarning> warnings, options);

        Assert.Contains("deep", document.GetText(), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
    }

    [Fact]
    public void AHiddenRubyAnnotationIsRead()
    {
        Document document = HtmlFormat.Parse("<ruby>漢<rt style='font-size:0%'>kan</rt></ruby>");

        Assert.Equal(1, document.Descendants<Ruby>().Single().FontSize);
    }

    [Fact]
    public void ARubyInARubyKeepsItsBaseAndTheOuterAnnotation()
    {
        Document document = HtmlFormat.Parse("<p><ruby><ruby>漢<rt>kan</rt></ruby><rt>Han</rt></ruby></p>", out IReadOnlyList<ConversionWarning> warnings);

        Ruby ruby = document.Descendants<Ruby>().Single();
        Assert.Equal("Han", ruby.Text);
        Assert.Contains("漢", ruby.Inlines.OfType<Run>().Select(r => r.Text));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void RowSpansAddOnlySoManyCells()
    {
        string html = "<table><tr>" + Repeat("<td rowspan=0>", 400) + Repeat("<tr>", 400) + "</table>";

        Document document = HtmlFormat.Parse(html, out IReadOnlyList<ConversionWarning> warnings);

        Assert.InRange(TableOf(document).Rows.Sum(r => r.Cells.Count), 1, 101_000);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void RowSpansAreLetGoWhenTheirCellsAreUsedUp()
    {
        // Each further row adds 1,000 cells, so the hundredth uses up the last of them exactly.
        string html = "<table><tr><td>" + Repeat("<td rowspan=0>", 999) + Repeat("<tr>", 110) + "</table>";

        Document document = HtmlFormat.Parse(html, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal(101_000 + 10, TableOf(document).Rows.Sum(r => r.Cells.Count));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped && w.Message.Contains("Row spans", StringComparison.Ordinal));
    }
}
