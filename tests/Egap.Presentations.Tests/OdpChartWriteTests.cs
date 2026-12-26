using System.IO.Compression;
using System.Xml.Linq;

using Egap.Documents.Charts;
using Egap.Presentations.Odp;

namespace Egap.Presentations.Tests;

/// <summary>Charts saved in OpenDocument presentations as ODF chart objects, read back.</summary>
public sealed class OdpChartWriteTests
{
    private static readonly XNamespace ChartNs = "urn:oasis:names:tc:opendocument:xmlns:chart:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";

    [Theory]
    [InlineData(PresentationFormat.Odp)]
    [InlineData(PresentationFormat.Fodp)]
    [InlineData(PresentationFormat.Otp)]
    public void AChartKeepsItsTypeValuesCategoriesAndTitle(PresentationFormat format)
    {
        Chart back = Single(Reload(Deck(Sample(ChartType.Column)), format));

        Assert.Equal(ChartType.Column, back.Type);
        Assert.True(back.HasTitle);
        Assert.Equal("Sales", back.Title.Text);
        Assert.Equal(["North", "South"], back.Series.Select(s => s.Name));
        Assert.Equal([1d, 2.5, 3], back.Series[0].Values.Numbers.Select(v => v!.Value));
        Assert.Equal([4d, 5, 6], back.Series[1].Values.Numbers.Select(v => v!.Value));
        Assert.Equal(["Jan", "Feb", "Mar"], back.Series[0].Categories.Text);
    }

    [Fact]
    public void APackageHoldsTheChartObjectAndAPictureOfIt()
    {
        byte[] bytes = Save(Deck(Sample(ChartType.Line)), PresentationFormat.Odp);

        using ZipArchive zip = new(new MemoryStream(bytes));
        XDocument content = XDocument.Load(zip.GetEntry("Object 1/content.xml")!.Open());
        Assert.Equal("chart:line", (string?)content.Descendants(ChartNs + "chart").Single().Attribute(ChartNs + "class"));
        Assert.NotNull(zip.GetEntry("Object 1/styles.xml"));
        Assert.NotNull(zip.GetEntry("ObjectReplacements/Object 1"));
        string manifest = new StreamReader(zip.GetEntry("META-INF/manifest.xml")!.Open()).ReadToEnd();
        Assert.Contains("application/vnd.oasis.opendocument.chart", manifest, StringComparison.Ordinal);

        XDocument slides = XDocument.Load(zip.GetEntry("content.xml")!.Open());
        XElement frame = slides.Descendants(Draw + "object").Single().Parent!;
        Assert.Equal(["object", "image"], frame.Elements().Take(2).Select(e => e.Name.LocalName));
    }

    [Fact]
    public void AFlatFileHoldsTheChartInline()
    {
        byte[] bytes = Save(Deck(Sample(ChartType.Pie)), PresentationFormat.Fodp);

        XDocument flat = XDocument.Load(new MemoryStream(bytes));
        XElement embedded = flat.Descendants(Draw + "object").Single();
        Assert.Null(embedded.Attributes().FirstOrDefault(a => a.Name.LocalName == "href"));
        Assert.Equal("application/vnd.oasis.opendocument.chart", (string?)embedded.Element(Office + "document")!.Attribute(Office + "mimetype"));
        Assert.Equal(ChartType.Pie, Single(Presentation.Load(new MemoryStream(bytes))).Type);
    }

    [Theory]
    [InlineData(ChartType.Bar, ChartGrouping.Clustered)]
    [InlineData(ChartType.Column, ChartGrouping.Stacked)]
    [InlineData(ChartType.Column, ChartGrouping.PercentStacked)]
    [InlineData(ChartType.Line, ChartGrouping.Standard)]
    [InlineData(ChartType.Area, ChartGrouping.Standard)]
    [InlineData(ChartType.Area, ChartGrouping.Stacked)]
    [InlineData(ChartType.Pie, null)]
    [InlineData(ChartType.Doughnut, null)]
    [InlineData(ChartType.Radar, null)]
    [InlineData(ChartType.Scatter, null)]
    public void EachChartTypeComesBackAsItself(ChartType type, ChartGrouping? grouping)
    {
        Chart chart = Sample(type);
        if (grouping is { } g)
        {
            chart.Plots[0].Grouping = g;
        }

        Chart back = Single(Reload(Deck(chart), PresentationFormat.Odp));

        Assert.Equal(type, back.Type);
        if (grouping is { } expected)
        {
            Assert.Equal(expected, back.Plots[0].Grouping ?? ChartGrouping.Standard);
        }

        // An area's series are written last first; the reader puts them back in order.
        Assert.Equal(["North", "South"], back.Series.Select(s => s.Name));
        Assert.Equal([4d, 5, 6], back.Series[1].Values.Numbers.Select(v => v!.Value));
    }

    [Fact]
    public void AFilledRadarComesBackFilled()
    {
        Chart chart = Sample(ChartType.Radar);
        chart.Plots[0].RadarStyle = ChartRadarStyle.Filled;

        Chart back = Single(Reload(Deck(chart), PresentationFormat.Odp));

        Assert.Equal(ChartRadarStyle.Filled, back.Plots[0].RadarStyle);
        Assert.NotEqual(ChartRadarStyle.Filled, Single(Reload(Deck(Sample(ChartType.Radar)), PresentationFormat.Odp)).Plots[0].RadarStyle);
    }

    [Fact]
    public void APerspectiveChartGetsPowerPointsCamera()
    {
        Chart chart = Chart.Create(ChartType.Column, true);
        chart.Plots[0].Series.Add([1, 2, 3], ["Jan", "Feb", "Mar"], "North");
        chart.View3D.RotationX = 15;
        chart.View3D.RotationY = 20;
        chart.View3D.RightAngleAxes = false;

        using ZipArchive zip = new(new MemoryStream(Save(Deck(chart), PresentationFormat.Odp)));
        XElement plotArea = XDocument.Load(zip.GetEntry("Object 1/content.xml")!.Open()).Descendants(ChartNs + "plot-area").Single();

        // As PowerPoint writes a perspective of 30 at these rotations.
        XNamespace dr3d = "urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0";
        Assert.Equal("(25200.9704 14678.5867 35147.5888)", (string?)plotArea.Attribute(dr3d + "vrp"));
        double[] matrix = [.. ((string)plotArea.Attribute(dr3d + "transform")!)["matrix (".Length..].Split(' ').Take(9).Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))];
        Assert.Equal(0.99564, matrix[0], 5);
        Assert.Equal(-0.0819, matrix[7], 3);
        Assert.Equal(ChartType.Column, Single(Presentation.Load(new MemoryStream(Save(Deck(chart), PresentationFormat.Odp)))).Type);
    }

    [Fact]
    public void AChartSurvivesTwoRoundTrips()
    {
        Presentation once = Reload(Deck(Sample(ChartType.Column)), PresentationFormat.Odp);
        Chart twice = Single(Reload(once, PresentationFormat.Odp));

        Assert.Equal(ChartType.Column, twice.Type);
        Assert.Equal([1d, 2.5, 3], twice.Series[0].Values.Numbers.Select(v => v!.Value));
        Assert.Equal(["Jan", "Feb", "Mar"], twice.Series[1].Categories.Text);
    }

    [Fact]
    public void AnEncryptedOdpKeepsItsChart()
    {
        using MemoryStream saved = new();
        Deck(Sample(ChartType.Column)).Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Odp, Password = "chart pässword" });

        Presentation back = Presentation.Load(new MemoryStream(saved.ToArray()), new PresentationLoadOptions { Password = "chart pässword" });

        Assert.Equal([4d, 5, 6], Single(back).Series[1].Values.Numbers.Select(v => v!.Value));
    }

    [Theory]
    [InlineData("0.0%", "percentage-style", "1")]
    [InlineData("#,##0.00", "number-style", "2")]
    [InlineData("dd.mm.yyyy", "date-style", null)]
    [InlineData("General;@", null, null)]
    public void NumberFormatsBecomeDataStyles(string code, string? kind, string? decimals)
    {
        XElement? style = OdpChartWriter.DataStyle(code);

        Assert.Equal(kind, style?.Name.LocalName);
        if (decimals is not null)
        {
            Assert.Equal(decimals, (string?)style!.Descendants().First(e => e.Name.LocalName == "number").Attributes().Single(a => a.Name.LocalName == "decimal-places"));
        }
    }

    [Fact]
    public void AFormatCodeLongerThanExcelTakesIsLeftOut()
    {
        Assert.NotNull(OdpChartWriter.DataStyle("0\"" + new string('a', 250) + "\""));
        Assert.Null(OdpChartWriter.DataStyle(string.Concat(Enumerable.Repeat("General ", 100))));
    }

    [Theory]
    [InlineData("0.00%E+00")]
    [InlineData("0.0\"x\"0")]
    public void ACodeNoStyleHoldsIsLeftOut(string code) => Assert.Null(OdpChartWriter.DataStyle(code));

    private static Chart Sample(ChartType type)
    {
        Chart chart = Chart.Create(type);
        chart.Plots[0].Series.Add([1, 2.5, 3], ["Jan", "Feb", "Mar"], "North");
        chart.Plots[0].Series.Add([4, 5, 6], ["Jan", "Feb", "Mar"], "South");
        chart.HasTitle = true;
        chart.Title.Text = "Sales";
        return chart;
    }

    private static Presentation Deck(Chart chart)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        slide.Shapes.AddChart(chart, new ShapeTransform(914400, 914400, 6400800, 4114800));
        return deck;
    }

    private static Chart Single(Presentation deck) =>
        Assert.Single(deck.Slides[0].Shapes.OfType<GraphicFrame>(), f => f.Kind == GraphicFrameKind.Chart).Chart!;

    private static byte[] Save(Presentation deck, PresentationFormat format)
    {
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = format });
        return saved.ToArray();
    }

    private static Presentation Reload(Presentation deck, PresentationFormat format) => Presentation.Load(new MemoryStream(Save(deck, format)));
}
