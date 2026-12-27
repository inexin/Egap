using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Charts;

namespace Egap.Presentations.Tests;

/// <summary>Charts copied between frames and decks, and the workbooks written for them.</summary>
public sealed class ChartCopyTests
{
    private const string Ss = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static readonly ShapeTransform Box = new(914400, 914400, 4572000, 1828800);

    [Fact]
    public void AChartThatReadsAnotherSheetGetsItInItsNewWorkbook()
    {
        byte[] package = Edit(Saved(Sample()), "ppt/charts/chart1.xml", x => x.Replace("Sheet1!", "Data!", StringComparison.Ordinal));
        Presentation deck = Load(package);
        Slide slide = Blank(deck);
        slide.Shapes.AddChart(((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!, Box);

        Presentation back = BuildingTests.Reload(deck);
        SlideShape frame = back.Slides[1].Shapes[0];
        Assert.Contains("name=\"Data\"", Part(back, frame, "xl/workbook.xml"), StringComparison.Ordinal);
        Assert.Equal("1", ContentEditingTests.Cells(back, frame)["B2"]);
    }

    [Fact]
    public void ACopiedChartKeepsItsPictureFill()
    {
        byte[] package = Saved(Sample());
        package = Edit(package, "ppt/charts/chart1.xml", x => x.Replace("</c:chartSpace>",
            "<c:spPr><a:blipFill xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:blip r:embed=\"rId7\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"/><a:stretch/></a:blipFill></c:spPr></c:chartSpace>", StringComparison.Ordinal));
        package = Edit(package, "ppt/charts/_rels/chart1.xml.rels", x => x.Replace("</Relationships>",
            $"<Relationship Id=\"rId7\" Type=\"{Rel}image\" Target=\"../media/red.bmp\"/></Relationships>", StringComparison.Ordinal));
        package = PptxBuilder.WithEntry(package, "ppt/media/red.bmp", ContentEditingTests.Bmp());
        package = Edit(package, "[Content_Types].xml", x => x.Replace("</Types>", "<Default Extension=\"bmp\" ContentType=\"image/bmp\"/></Types>", StringComparison.Ordinal));
        Presentation deck = Load(package);
        Chart chart = ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!;

        // Within the deck the picture comes along; into another deck the fill that names it is left out.
        Blank(deck).Shapes.AddChart(chart, Box);
        Presentation other = Presentation.Create();
        Blank(other).Shapes.AddChart(chart, Box);

        Presentation back = BuildingTests.Reload(deck);
        string part = ChartPart(back, back.Slides[1].Shapes[0]);
        Assert.Contains(back.Package.Relationships(part), r => r.Id == "rId7" && back.Package.GetPart(r.TargetName) is not null);
        Presentation elsewhere = BuildingTests.Reload(other);
        Assert.DoesNotContain("r:embed", Encoding.UTF8.GetString(elsewhere.Package.GetPart(ChartPart(elsewhere, elsewhere.Slides[0].Shapes[0]))!.Data), StringComparison.Ordinal);
    }

    [Fact]
    public void AChartWithAPictureBothEmbeddedAndLinkedIsAddedElsewhere()
    {
        byte[] package = Saved(Sample());
        package = Edit(package, "ppt/charts/chart1.xml", x => x.Replace("</c:chartSpace>",
            "<c:spPr><a:blipFill xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:blip r:embed=\"rId7\" r:link=\"rId8\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"/><a:stretch/></a:blipFill></c:spPr></c:chartSpace>", StringComparison.Ordinal));
        Chart chart = ((GraphicFrame)Load(package).Slides[0].Shapes[0]).Chart!;
        Presentation other = Presentation.Create();

        Blank(other).Shapes.AddChart(chart, Box);

        Presentation back = BuildingTests.Reload(other);
        Assert.DoesNotContain("blipFill", Encoding.UTF8.GetString(back.Package.GetPart(ChartPart(back, back.Slides[0].Shapes[0]))!.Data), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void LabelsInLevelsGivenToValuesThatHaveCellsLeaveThem(int series)
    {
        Presentation deck = Presentation.Create();
        Chart chart = Chart.Create(ChartType.Column);
        for (int s = 0; s < series; s++)
        {
            chart.Plots[0].Series.Add([(s * 10) + 1, (s * 10) + 2, (s * 10) + 3, (s * 10) + 4], name: "S" + s);
        }

        Blank(deck).Shapes.AddChart(chart, Box);
        deck = BuildingTests.Reload(deck);
        foreach (ChartSeries s in ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!.Series)
        {
            s.Categories.SetTextLevels([["a", "b", "c", "d"], ["x", null, "y", null], ["m", null, null, null], ["n", null, null, null]]);
        }

        Presentation back = BuildingTests.Reload(deck);
        Chart read = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;
        Dictionary<string, string> cells = ContentEditingTests.Cells(back, back.Slides[0].Shapes[0]);

        for (int s = 0; s < series; s++)
        {
            string column = read.Series[s].Values.Reference!.Split('$')[1];
            Assert.Equal((s * 10) + 1, double.Parse(cells[column + "2"], System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal((s * 10) + 4, double.Parse(cells[column + "5"], System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    public void LabelsInAsManyLevelsAsThereArePointsLeaveTheValues(int count, bool laidBefore)
    {
        Presentation deck = Presentation.Create();
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([.. Enumerable.Range(1, count).Select(i => (double)i)], [.. Enumerable.Range(1, count).Select(i => "Q" + i)], "One");
        chart.Plots[0].Series.Add([.. Enumerable.Range(11, count).Select(i => (double)i)], [.. Enumerable.Range(1, count).Select(i => "Q" + i)], "Two");
        Blank(deck).Shapes.AddChart(chart, Box);
        if (laidBefore)
        {
            deck = BuildingTests.Reload(deck);
        }

        chart = ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!;

        string?[][] levels = [.. Enumerable.Range(0, count).Select(level => Enumerable.Range(0, count)
            .Select(i => level == 0 ? "Q" + (i + 1) : i == 0 ? "L" + level : null).ToArray())];
        foreach (ChartSeries series in chart.Series)
        {
            series.Categories.SetTextLevels(levels);
        }

        Presentation back = BuildingTests.Reload(deck);
        Chart read = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;
        Dictionary<string, string> cells = ContentEditingTests.Cells(back, back.Slides[0].Shapes[0]);

        // The first series' values and every level's labels are all in the workbook.
        string column = read.Series[0].Values.Reference!.Split('$')[1];
        Assert.Equal("1", cells[column + "2"]);
        Assert.Equal("2", cells[column + "3"]);
        Assert.All(levels.SelectMany(l => l).OfType<string>(), label => Assert.Contains(label, cells.Values));
        Assert.Equal(read.Series[0].Categories.Reference, read.Series[1].Categories.Reference);
    }

    [Fact]
    public void ASlideDuplicatedBeforeASaveHasItsChartsWorkbook()
    {
        Presentation deck = Presentation.Create();
        Blank(deck).Shapes.AddChart(ContentEditingTests.SampleChart(), Box);
        deck.Slides.Duplicate(deck.Slides[0]);
        Presentation other = Presentation.Create();
        other.Slides.Import(deck.Slides[0]);

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal("3", ContentEditingTests.Cells(back, back.Slides[1].Shapes[0])["B4"]);
        Presentation imported = BuildingTests.Reload(other);
        Assert.Equal("3", ContentEditingTests.Cells(imported, imported.Slides[0].Shapes[0])["B4"]);
    }

    [Fact]
    public void BubbleSizesHaveAColumnOfTheirOwn()
    {
        Presentation deck = Presentation.Create();
        Chart chart = Chart.Create(ChartType.Bubble);
        ChartSeries first = chart.Plots[0].Series.Add([1, 2, 3], ["1", "2", "3"], "A");
        first.BubbleSizes!.SetNumbers([10, 20, 30]);
        Blank(deck).Shapes.AddChart(chart, Box);
        Presentation back = BuildingTests.Reload(deck);
        Chart read = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;
        read.Plots[0].Series.Add([4, 5, 6]);
        read.Series[0].BubbleSizes!.SetNumbers([11, 21, 31]);

        Presentation again = BuildingTests.Reload(back);
        Dictionary<string, string> cells = ContentEditingTests.Cells(again, again.Slides[0].Shapes[0]);
        Assert.Contains("21", cells.Values);
        Assert.Contains("5", cells.Values);
        ChartSeries written = ((GraphicFrame)again.Slides[0].Shapes[0]).Chart!.Series[0];
        Assert.NotEqual(written.BubbleSizes!.Reference, ((GraphicFrame)again.Slides[0].Shapes[0]).Chart!.Series[1].Values.Reference);
    }

    [Fact]
    public void LabelsInLevelsAcrossRowsStayInTheirRows()
    {
        static string Level(params string[] labels) => "<c:lvl>" + string.Concat(labels.Select((l, i) => $"<c:pt idx=\"{i}\"><c:v>{l}</c:v></c:pt>")) + "</c:lvl>";
        static string Numbers(int row) => $"<c:val><c:numRef><c:f>Sheet1!$B${row}:$E${row}</c:f><c:numCache><c:ptCount val=\"4\"/>"
            + string.Concat(Enumerable.Range(0, 4).Select(i => $"<c:pt idx=\"{i}\"><c:v>{(row * 10) + i}</c:v></c:pt>")) + "</c:numCache></c:numRef></c:val>";
        string series = string.Concat(Enumerable.Range(3, 2).Select(row => $"<c:ser><c:idx val=\"{row - 3}\"/><c:order val=\"{row - 3}\"/>"
            + $"<c:cat><c:multiLvlStrRef><c:f>Sheet1!$B$1:$E$2</c:f><c:multiLvlStrCache><c:ptCount val=\"4\"/>{Level("Q1", "Q2", "Q3", "Q4")}{Level("H1", "H1b", "H2", "H2b")}</c:multiLvlStrCache></c:multiLvlStrRef></c:cat>{Numbers(row)}</c:ser>"));
        byte[] package = Edit(Saved(Sample()), "ppt/charts/chart1.xml", x =>
        {
            XDocument xml = XDocument.Parse(x);
            XNamespace c = "http://schemas.openxmlformats.org/drawingml/2006/chart";
            XElement plot = xml.Descendants(c + "barChart").Single();
            plot.Elements(c + "ser").Remove();
            plot.Element(c + "grouping")!.Parent!.Element(c + "varyColors")!.AddAfterSelf(XElement.Parse($"<r xmlns:c=\"{c}\">{series}</r>").Elements());
            return xml.ToString(SaveOptions.DisableFormatting);
        });
        Presentation deck = Load(package);
        Chart chart = ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!;
        chart.Series[1].Values.SetNumbers([40, 41, 42, 43]);

        Presentation back = BuildingTests.Reload(deck);
        Dictionary<string, string> cells = ContentEditingTests.Cells(back, back.Slides[0].Shapes[0]);
        Assert.Equal("31", cells["C3"]);
        Assert.Equal("40", cells["B4"]);
        Assert.Equal("Q2", cells["C2"]);
        Assert.Equal("H2", cells["D1"]);
    }

    [Fact]
    public void ATableThatHoldsNoneOfTheChartsCellsKeepsItsSize()
    {
        byte[] package = Saved(Sample());
        string name = PptxBuilder.Entries(package).Single(e => e.Name.EndsWith(".xlsx", StringComparison.Ordinal)).Name;
        byte[] book = PptxBuilder.Entries(package).Single(e => e.Name == name).Data;
        book = PptxBuilder.WithEntry(book, "xl/tables/table9.xml", Encoding.UTF8.GetBytes(
            $"<table xmlns=\"{Ss}\" id=\"9\" name=\"Other\" displayName=\"Other\" ref=\"H1:J9\"><tableColumns count=\"3\"><tableColumn id=\"1\" name=\"x\"/><tableColumn id=\"2\" name=\"y\"/><tableColumn id=\"3\" name=\"z\"/></tableColumns></table>"));
        const string Sheet = "xl/worksheets/_rels/sheet1.xml.rels";
        string table = $"<Relationship Id=\"rId9\" Type=\"{Rel}table\" Target=\"../tables/table9.xml\"/></Relationships>";
        book = PptxBuilder.Entries(book).Any(e => e.Name == Sheet)
            ? Edit(book, Sheet, x => x.Replace("</Relationships>", table, StringComparison.Ordinal))
            : PptxBuilder.WithEntry(book, Sheet, Encoding.UTF8.GetBytes("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + table));
        Presentation deck = Load(PptxBuilder.WithEntry(package, name, book));
        ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!.Series[0].Values.SetNumbers([7, 8, 9]);

        Presentation back = BuildingTests.Reload(deck);
        Assert.Contains("ref=\"H1:J9\"", Part(back, back.Slides[0].Shapes[0], "xl/tables/table9.xml"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AWorkbookForManyPointsIsWrittenQuickly()
    {
        Presentation deck = Presentation.Create();
        Chart chart = Chart.Create(ChartType.Line);
        chart.Plots[0].Series.Add([.. Enumerable.Range(0, 50_000).Select(i => (double)i)], [.. Enumerable.Range(0, 50_000).Select(i => "p" + i)], "Many");
        Blank(deck).Shapes.AddChart(chart, Box);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Saved(deck);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
    }

    private static Presentation Sample()
    {
        Presentation deck = Presentation.Create();
        Blank(deck).Shapes.AddChart(ContentEditingTests.SampleChart(), Box);
        return deck;
    }

    private static Slide Blank(Presentation deck) => deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);

    private static Presentation Load(byte[] package) => Presentation.Load(new MemoryStream(package));

    private static byte[] Saved(Presentation deck) => PresentationTests.Saved(deck);

    private static byte[] Edit(byte[] package, string name, Func<string, string> change) =>
        PptxBuilder.WithEntry(package, name, Encoding.UTF8.GetBytes(change(PptxBuilder.Entry(package, name).TrimStart('\uFEFF'))));

    private static string ChartPart(Presentation deck, SlideShape frame) =>
        deck.Package.Relationships(frame.Owner.PartName).Single(r => r.Type.EndsWith("/chart", StringComparison.Ordinal)).TargetName;

    private static string Part(Presentation deck, SlideShape frame, string name)
    {
        string book = deck.Package.Relationships(ChartPart(deck, frame)).Single(r => r.Type.EndsWith("/package", StringComparison.Ordinal)).TargetName;
        using ZipArchive zip = new(new MemoryStream(deck.Package.GetPart(book)!.Data));
        using StreamReader reader = new(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
