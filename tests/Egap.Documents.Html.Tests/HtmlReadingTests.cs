using System.Text;

using Egap.Documents.Html;

namespace Egap.Documents.Html.Tests;

/// <summary>HTML read into the model: equations, spacing, lists, tables, ruby, form controls, style sheets and pictures.</summary>
public class HtmlReadingTests
{
    private static List<Paragraph> Paragraphs(Document document) => [.. document.Descendants<Paragraph>()];

    private static Paragraph At(Document document, string text) => document.Descendants<Paragraph>().First(p => p.GetText() == text);

    [Theory]
    [InlineData("<math><mtext>if <i>x</i> is <b>even</b></mtext></math>", "if x is even")]
    [InlineData("<math><mi><b>y</b></mi></math>", "y")]
    public void HtmlInsideAnEquationKeepsItsText(string html, string text)
    {
        Document document = HtmlFormat.Parse($"<p>{html}</p>", out IReadOnlyList<ConversionWarning> warnings);

        Island island = Assert.Single(document.Descendants<Island>());
        System.Xml.Linq.XElement math = System.Xml.Linq.XElement.Parse(island.Markup);
        Assert.Equal(text, math.Value);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void AnEquationDeeperThanItIsReadKeepsItsText()
    {
        string html = "<math>" + string.Concat(Enumerable.Repeat("<mrow>", 100)) + "<mi>deep</mi></math>";

        Document document = HtmlFormat.Parse(html, out IReadOnlyList<ConversionWarning> warnings);

        Island island = Assert.Single(document.Descendants<Island>());
        Assert.Contains("deep", island.Markup, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
    }

    [Theory]
    [InlineData("<div><p style=\"margin: 12pt 0\">a</p></div><div>b</div>", 12)]
    [InlineData("<section><h1 style=\"margin: 0 0 12pt 0\">a</h1></section><div>b</div>", 12)]
    [InlineData("<div style=\"padding-bottom: 3pt\"><p style=\"margin: 0 0 12pt 0\">a</p></div><div>b</div>", 15)]
    [InlineData("<div style=\"margin-bottom: 20pt\"><p style=\"margin: 0 0 12pt 0\">a</p></div><div>b</div>", 20)]
    [InlineData("<p style=\"margin: 0 0 12pt 0\">a</p><div></div><p style=\"margin: 0\">b</p>", 12)]
    public void ABottomMarginGoesThroughTheBoxAroundIt(string html, double space)
    {
        Document document = HtmlFormat.Parse(html);

        Paragraph b = At(document, "b");
        Assert.Equal(space, (b.Format.SpaceBefore ?? 0) + (At(document, "a").Format.SpaceAfter ?? 0), 3);
    }

    [Theory]
    [InlineData("<ruby><a href='x.html'>base</a><rt>over</rt></ruby>", false)]
    [InlineData("<ruby><span><a href='x.html'>base</a></span><rt>over</rt></ruby>", false)]
    [InlineData("<ruby><a href='x.html'>ba</a>se<rt>over</rt></ruby>", true)]
    public void ALinkInARubyBaseLinksTheRuby(string html, bool partly)
    {
        Document document = HtmlFormat.Parse(html, out IReadOnlyList<ConversionWarning> warnings);

        Ruby ruby = Assert.Single(document.Descendants<Ruby>());
        Assert.Equal("base", string.Concat(ruby.Inlines.OfType<Run>().Select(r => r.Text)));
        Assert.Equal("x.html", Assert.IsType<Hyperlink>(ruby.Parent).Address);
        Assert.Equal(partly, warnings.Any(w => w.Kind == ConversionWarningKind.FormattingDropped));
    }

    [Fact]
    public void ATextAreaOfManyLinesIsPaddedOnlyAtItsStart()
    {
        Document document = HtmlFormat.Parse("<textarea cols=200>x" + new string('\n', 2_000) + "</textarea>");

        InlineContentControl control = Assert.Single(document.Descendants<InlineContentControl>());
        Assert.True(control.Inlines.OfType<Run>().Sum(r => (long)r.Text.Length) <= 100 * 201);
        Assert.Equal(2_000, control.Inlines.OfType<Break>().Count());
    }

    [Theory]
    [InlineData("width:100%;height:100%", 2)]
    [InlineData("height:100%", 2)]
    public void APercentageHeightWithoutASetContainerHeightKeepsTheShape(string style, double ratio)
    {
        Document document = HtmlFormat.Parse($"<div><img src=\"{Picture(200, 100)}\" style=\"{style}\"></div>");

        Picture picture = Assert.Single(document.Descendants<Picture>());
        Assert.Equal(ratio, picture.Width / picture.Height, 3);
    }

    [Fact]
    public void APercentageHeightOfASetContainerHeightCounts()
    {
        Document document = HtmlFormat.Parse($"<div style=\"height: 100pt\"><img src=\"{Picture(200, 100)}\" style=\"width: 50pt; height: 50%\"></div>");

        Assert.Equal(50, Assert.Single(document.Descendants<Picture>()).Height, 3);
    }

    [Theory]
    [InlineData("<td width=50%><img style=\"width:100%\" src=\"P\"></td><td width=50%>x</td>")]
    [InlineData("<td><img style=\"width:100%\" src=\"P\"></td><td>x</td>")]
    [InlineData("<td width=50%><img style=\"max-width:100%\" width=2000 src=\"P\"></td><td width=50%>x</td>")]
    public void PercentagesInATableCellAreOfTheCell(string cells)
    {
        string html = "<body style=\"margin:0\"><table width=100% cellpadding=0 cellspacing=0><tr>" + cells.Replace("P", Picture(200, 100), StringComparison.Ordinal) + "</tr></table>";

        Document document = HtmlFormat.Parse(html);

        double page = document.Sections[0].PageSetup.PageWidth!.Value - document.Sections[0].PageSetup.MarginLeft!.Value - document.Sections[0].PageSetup.MarginRight!.Value;
        Assert.Equal(page / 2, Assert.Single(document.Descendants<Picture>()).Width, 1.0);
    }

    [Theory]
    [InlineData("<ol><li><div style='border-radius:4px'>one</div></li><li><div style='border-radius:4px'>two</div></li></ol>")]
    [InlineData("<ol><li><div><div style='box-shadow: 1px 1px black'><p>one</p><p>more</p></div></div></li><li><div style='border-radius:4px'>two</div></li></ol>")]
    public void AListItemOfABoxKeepsItsNumber(string html)
    {
        Document document = HtmlFormat.Parse(html);

        Assert.Equal(1, At(document, "one").ListLabel?.Value);
        Assert.Equal(2, At(document, "two").ListLabel?.Value);
        Assert.Equal(2, Paragraphs(document).Count(p => p.ListLabel is not null));
    }

    [Theory]
    [InlineData("flex")]
    [InlineData("grid")]
    public void EquationsAndDrawingsInAFlexOrGridContainerAreNotLost(string display)
    {
        Document document = HtmlFormat.Parse($"<div style='display:{display}'><math><mi>x</mi></math><svg></svg></div>", out IReadOnlyList<ConversionWarning> warnings);

        Assert.Single(document.Descendants<Island>());
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.DrawingDropped);
    }

    [Theory]
    [InlineData("alternate stylesheet")]
    [InlineData("Stylesheet Alternate")]
    public void AlternateStyleSheetsAreNotApplied(string rel)
    {
        HtmlLoadOptions options = new()
        {
            BaseUri = new Uri("https://example.com/"),
            ResourceResolver = uri => Encoding.UTF8.GetBytes(uri.AbsolutePath == "/dark.css" ? "p { font-size: 30pt }" : "p { font-size: 9pt }"),
        };

        Document document = HtmlFormat.Parse($"<link rel=stylesheet href=light.css><link rel=\"{rel}\" title=Dark href=dark.css><p>a</p>", options);

        Assert.Equal(9, document.Descendants<Run>().Single().Format.Size);
    }

    [Fact]
    public void AStyleSheetFileWithAByteOrderMarkKeepsItsFirstRule()
    {
        foreach (Encoding encoding in (Encoding[])[new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true)])
        {
            byte[] sheet = [.. encoding.GetPreamble(), .. encoding.GetBytes("p { font-size: 9pt }")];
            byte[] importing = [.. encoding.GetPreamble(), .. encoding.GetBytes("@import 'b.css';")];
            HtmlLoadOptions options = new()
            {
                BaseUri = new Uri("https://example.com/"),
                ResourceResolver = uri => uri.AbsolutePath == "/a.css" ? importing : sheet,
            };

            Document document = HtmlFormat.Parse("<link rel=stylesheet href=a.css><p>a</p>", options);

            Assert.Equal(9, document.Descendants<Run>().Single().Format.Size);
        }
    }

    [Theory]
    [InlineData("0px", null)]
    [InlineData(" 0", null)]
    [InlineData("3px", 2.25)]
    [InlineData("yes", 0.75)]
    [InlineData("", 0.75)]
    public void ATableBorderAttributeIsItsLeadingNumber(string border, double? width)
    {
        Document document = HtmlFormat.Parse($"<table border='{border}'><tr><td>a</td></tr></table>");

        Table table = Assert.Single(document.Descendants<Table>());
        Assert.Equal(width, table.Format.BorderTop?.Width);
        Assert.Equal(width is null, table.Rows[0].Cells[0].Format.BorderTop is null);
    }

    [Fact]
    public void RowSpansEndWithTheirRowGroup()
    {
        Document document = HtmlFormat.Parse("<table><tbody><tr><td rowspan=0>A</td><td>B</td></tr></tbody><tbody><tr><td>C</td></tr></tbody></table>");

        Row second = document.Descendants<Table>().Single().Rows[1];
        Assert.Equal("C", second.Cells[0].GetText().Trim());
        Assert.Single(second.Cells);
    }

    [Fact]
    public void RowSpansCoverTheirColumnInAShortRow()
    {
        Document document = HtmlFormat.Parse("<table><tr><td>a</td><td>b</td><td rowspan=2>c</td></tr><tr><td>d</td></tr><tr><td>e</td><td>f</td><td>g</td></tr></table>");

        Table table = document.Descendants<Table>().Single();
        Assert.Equal(3, table.Rows[1].Cells.Count);
        Assert.Equal(VerticalMerge.Continue, table.Rows[1].Cells[2].Format.VerticalMerge);
        Assert.Equal(["e", "f", "g"], table.Rows[2].Cells.Select(c => c.GetText().Trim()));
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("<div style='break-inside:avoid'>")]
    [InlineData("<div style='border-radius:4px'>")]
    public void ALargeBoxOfManyBlocksReadsInLinearTime(string open)
    {
        string html = open + string.Concat(Enumerable.Repeat("<p>a", 200_000)) + "</div>";
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        Document document = HtmlFormat.Parse(html);

        Assert.True(clock.Elapsed.TotalSeconds < 15, $"{clock.Elapsed}");
        Assert.Equal(200_000, Paragraphs(document).Count);
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("<b>a</b>", 200_000)]
    [InlineData("<td>a", 100_000)]
    public void ManyElementsInOneBlockReadInLinearTime(string element, int count)
    {
        string html = (element.StartsWith("<td", StringComparison.Ordinal) ? "<table><tr>" : "<p>") + string.Concat(Enumerable.Repeat(element, count));
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        Document document = HtmlFormat.Parse(html);

        Assert.True(clock.Elapsed.TotalSeconds < 30, $"{clock.Elapsed}");
        Assert.NotEmpty(document.GetText());
    }

    private static string Picture(int width, int height)
    {
        using Egami.Raster<Egami.Pixels.Rgba8> raster = Egami.Raster.Create(width, height, new Egami.Pixels.Rgba8(10, 20, 30, 255));
        using MemoryStream png = new();
        raster.Save(png, Egami.Formats.Png.PngFormat.Info);
        return "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
    }
}
