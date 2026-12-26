using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents.Charts;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Editing what slides hold: find and replace, placeholders, pictures, tables, charts and autofit.</summary>
public sealed class ContentEditingTests
{
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly ShapeTransform Box = new(914400, 914400, 4572000, 1828800);

    [Fact]
    public void ReplaceKeepsTheFirstRunsFormattingWhenAMatchSpansRuns()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(Box, "x");
        XElement paragraph = box.TextBody!.Element.Element(A + "p")!;
        paragraph.ReplaceNodes(Run("Hel", bold: true), Run("lo world", bold: false));
        box.TextBody.Refresh();

        Assert.Equal(1, deck.Replace("Hello", "Bye"));

        Assert.Equal("Bye world", box.TextBody.Text);
        XElement[] runs = [.. box.TextBody.Element.Descendants(A + "r")];
        Assert.Equal(["Bye", " world"], runs.Select(r => (string)r.Element(A + "t")!));
        Assert.Equal("1", (string?)runs[0].Element(A + "rPr")!.Attribute("b"));

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal("Bye world", ((AutoShape)back.Slides[0].Shapes[0]).TextBody!.Text);
    }

    [Theory]
    [InlineData(ChartType.Scatter)]
    [InlineData(ChartType.Column)]
    public void EachSeriesKeepsItsOwnCategoriesWhenAChartIsSaved(ChartType type)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        Chart chart = Chart.Create(type);
        ChartSeries one = chart.Plots[0].Series.Add([1.0, 2, 3], name: "One");
        ChartSeries two = chart.Plots[0].Series.Add([4.0, 5, 6], name: "Two");
        one.Values.SetNumbers([1, 2, 3]);
        one.Categories.SetNumbers([1, 2, 3]);
        two.Categories.SetNumbers([10, 20, 30]);
        slide.Shapes.AddChart(chart, Box);

        Presentation back = BuildingTests.Reload(deck);
        Chart read = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;

        Assert.Equal([1, 2, 3], read.Series[0].Categories.Numbers);
        Assert.Equal([10, 20, 30], read.Series[1].Categories.Numbers);
        Assert.NotEqual(read.Series[0].Categories.Reference, read.Series[1].Categories.Reference);
    }

    [Fact]
    public void SavingAChartClearsOnlyTheCellsItsWorkbookHas()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1.0, 2, 3], name: "One");
        slide.Shapes.AddChart(chart, Box);
        Presentation back = BuildingTests.Reload(deck);
        Chart read = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;

        // A reference far past the data, as a file may give: 26 columns of 100,000 rows.
        read.Series[0].Values.Reference = "Sheet1!$B$2:$AA$100001";
        using MemoryStream saved = new();
        long before = GC.GetAllocatedBytesForCurrentThread();
        back.Save(saved);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
        Presentation again = Presentation.Load(new MemoryStream(saved.ToArray()));
        Chart written = ((GraphicFrame)again.Slides[0].Shapes[0]).Chart!;
        Assert.Equal([1, 2, 3], written.Series[0].Values.Numbers);
    }

    [Theory]
    [InlineData("3000000000")]
    [InlineData("2147483647")]
    public void ASpanPastTheTableEndsAtItsEdge(string span)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        SlideTable table = slide.Shapes.AddTable(3, 2, Box).Table!;
        XElement first = slide.Xml.Root.Descendants(A + "tc").First();
        first.SetAttributeValue("rowSpan", span);
        first.SetAttributeValue("gridSpan", span);

        Assert.Equal((3, 2), (table.Cell(0, 0).RowSpan, table.Cell(0, 0).ColumnSpan));
        using Raster<Rgba8> drawn = slide.Render(new SlideRenderOptions { Width = 320 });
        using MemoryStream pdf = new();
        deck.SaveAsPdf(pdf);
        table.Split(table.Cell(0, 0));
        Assert.Equal((1, 1), (table.Cell(0, 0).RowSpan, table.Cell(0, 0).ColumnSpan));
    }

    [Fact]
    public void ReplacePutsManyMatchesAcrossRunsAndLineBreaksInPlace()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(Box, "x");
        XElement paragraph = box.TextBody!.Element.Element(A + "p")!;
        paragraph.ReplaceNodes(Run("one two o", bold: true), Run("ne", bold: false), new XElement(A + "br"), Run("one", bold: false));
        box.TextBody.Refresh();

        Assert.Equal(3, deck.Replace("one", "1"));
        Assert.Equal("1 two 1\v1", box.TextBody.Text);
        Assert.Equal(1, deck.Replace(new Regex("\\v1"), "!"));

        // A match that starts at the line break gets a run of its own.
        Assert.Equal(["1 two 1", "!"], box.TextBody.Element.Descendants(A + "t").Select(t => t.Value));
        Assert.Empty(box.TextBody.Element.Descendants(A + "br"));
    }

    [Fact]
    public void ReplacingManyMatchesInOneRunCopiesItOnce()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(Box, new string('a', 20_000));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(20_000, deck.Replace("a", "b"));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
        Assert.Equal(new string('b', 20_000), box.TextBody!.Text);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void FindAndReplaceTakeTimeInProportionToTheText()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape many = slide.Shapes.AddTextBox(Box, "x");
        many.TextBody!.Element.Element(A + "p")!.Remove();
        many.TextBody.Element.Add(Enumerable.Range(0, 60_000).Select(_ => new XElement(A + "p", Run("a", bold: false))));
        many.TextBody.Refresh();
        AutoShape longOne = slide.Shapes.AddTextBox(Box, "x");
        longOne.TextBody!.Element.Element(A + "p")!.ReplaceNodes(Enumerable.Range(0, 60_000).Select(_ => Run("q", bold: false)));
        longOne.TextBody.Refresh();

        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(deck.Find("zzz"));
        Assert.Equal(60_000, deck.Replace("q", ""));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
        Assert.Equal("", longOne.TextBody.Text);
    }

    [Fact]
    public void FindReachesNotesTablesAndGroupsAndHonoursItsOptions()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        slide.Shapes.AddTextBox(Box, "Cat and category");
        GroupShape group = slide.Shapes.AddGroup(Box);
        group.Shapes.AddTextBox(Box, "cat in a group");
        SlideTable table = slide.Shapes.AddTable(2, 2, Box).Table!;
        table.Cell(1, 1).Text = "a CAT cell";
        slide.NotesText = "the cat note";

        Assert.Equal(5, deck.Find("cat").Count);
        Assert.Equal(4, deck.Find("cat", new Documents.FindOptions { WholeWord = true }).Count);
        Assert.Single(deck.Find("cat", new Documents.FindOptions { MatchCase = true, WholeWord = true }), m => m.Shape is AutoShape && m.Page == slide.Notes);
        Assert.Equal(2, slide.Find(new Regex("c[a-z]+ory|CAT")).Count);

        Assert.Equal(4, deck.Replace(new Regex(@"\bcat\b", RegexOptions.IgnoreCase), m => m.Value.ToUpperInvariant() + "!"));
        Assert.Equal("a CAT! cell", table.Cell(1, 1).Text);
        Assert.Equal("the CAT! note", slide.NotesText);
        Assert.Equal("CAT! in a group", ((AutoShape)group.Shapes[0]).TextBody!.Text);
    }

    [Fact]
    public void AMatchOverAFieldIsLeftAlone()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(Box, "x");
        box.TextBody!.Element.Element(A + "p")!.ReplaceNodes(
            Run("Page ", bold: false),
            new XElement(A + "fld", new XAttribute("id", "{B6F15528-21DE-4FAA-801E-634DDDAF4B2B}"), new XAttribute("type", "slidenum"), new XElement(A + "t", "1")),
            Run(" of many", bold: false));
        box.TextBody.Refresh();

        Assert.Equal(0, deck.Replace(new Regex("Page . of"), "x"));
        Assert.Equal(1, deck.Replace("many", "ten"));
        Assert.Single(box.TextBody.Element.Descendants(A + "fld"));
        Assert.EndsWith(" of ten", box.TextBody.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaceholdersAreFoundByTypeAndRestoredFromTheLayout()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Title)!);
        int count = slide.Shapes.Count;
        slide.SetPlaceholderText(PlaceholderType.Title, "Hello");
        slide.SetPlaceholderText(PlaceholderType.Subtitle, "World");

        Assert.Equal("Hello", ((AutoShape)slide.FindPlaceholder(PlaceholderType.CenteredTitle)!).TextBody!.Text);
        Assert.Equal(count, slide.Shapes.Count);

        slide.Shapes.Remove(slide.FindPlaceholder(PlaceholderType.Subtitle)!);
        SlideShape restored = slide.FindPlaceholder(PlaceholderType.Subtitle)!;
        Assert.Equal(count, slide.Shapes.Count);
        Assert.Null(restored.Transform);
        Assert.NotNull(restored.EffectiveTransform);
        Assert.Null(slide.FindPlaceholder(PlaceholderType.Chart));
        Assert.Throws<InvalidOperationException>(() => slide.SetPlaceholderText(PlaceholderType.Chart, "x"));

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal("Hello", ((AutoShape)back.Slides[0].FindPlaceholder(PlaceholderType.Title)!).TextBody!.Text);
    }

    [Fact]
    public void APictureInAPicturePlaceholderIsCroppedToItsInheritedBox()
    {
        Presentation deck = Presentation.Create();
        SlideLayout layout = deck.SlideMasters[0].Layouts.First(l => l.Shapes.Any(s => s.Placeholder?.Type == PlaceholderType.Picture));
        Slide slide = deck.Slides.Add(layout);
        SlideShape placeholder = slide.FindPlaceholder(PlaceholderType.Picture)!;
        ShapeTransform box = placeholder.EffectiveTransform!.Value;

        PictureShape picture = slide.FillPlaceholder(placeholder, Png);

        Assert.Equal(placeholder.Id, picture.Id);
        Assert.Equal(PlaceholderType.Picture, picture.Placeholder?.Type);
        Assert.Null(picture.Transform);
        Assert.Equal(box, picture.EffectiveTransform);
        XElement crop = picture.Element.Descendants(A + "srcRect").Single();
        Assert.True(crop.Attribute("t") is not null || crop.Attribute("l") is not null);

        Presentation back = BuildingTests.Reload(deck);
        Assert.IsType<PictureShape>(back.Slides[0].FindPlaceholder(PlaceholderType.Picture));
    }

    [Fact]
    public void APictureInAContentPlaceholderFitsInsideItCentred()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleAndContent)!);
        SlideShape placeholder = slide.FindPlaceholder(PlaceholderType.Body)!;
        ShapeTransform box = placeholder.EffectiveTransform!.Value;

        PictureShape picture = slide.FillPlaceholder(placeholder, Png);

        ShapeTransform place = picture.Transform!.Value;
        Assert.Equal(Math.Min(box.Width, box.Height), place.Width);
        Assert.Equal(place.Width, place.Height);
        Assert.Equal(box.X + ((box.Width - place.Width) / 2), place.X);
        Assert.Empty(picture.Element.Descendants(A + "srcRect"));
    }

    [Fact]
    public void ATableOrChartTakesAPlaceholdersBox()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TwoObjects)!);
        SlideShape[] bodies = [.. slide.Shapes.Where(s => s.Placeholder?.Type is PlaceholderType.Body or PlaceholderType.Content)];
        ShapeTransform box = bodies[0].EffectiveTransform!.Value;

        GraphicFrame table = slide.FillPlaceholder(bodies[0], 3, 2);

        Assert.Equal(box, table.Transform);
        Assert.Equal(3, table.Table!.Rows.Count);
        Assert.Equal(box.Width, table.Table.Columns.Sum(c => c.Width));
        Assert.Equal(2, bodies.Length);
        ShapeTransform? right = bodies[1].EffectiveTransform;
        GraphicFrame chart = slide.FillPlaceholder(bodies[1], SampleChart());
        Assert.Equal(right, chart.Transform);
        Assert.NotNull(chart.Chart);
        Assert.NotNull(chart.Placeholder);

        BuildingTests.Reload(deck);
    }

    [Fact]
    public void ReplacingAnImageKeepsTheCropAndDropsTheOldPart()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        PictureShape picture = slide.Shapes.AddPicture(Png, Box);
        picture.Element.Element(P + "blipFill")!.Element(A + "blip")!.AddAfterSelf(new XElement(A + "srcRect", new XAttribute("l", "10000")));
        byte[] other = Bmp();

        picture.ReplaceImage(other);
        picture.Description = "A dot";
        picture.Decorative = true;

        Presentation back = BuildingTests.Reload(deck);
        PictureShape again = (PictureShape)back.Slides[0].Shapes[0];
        Assert.Equal(Box, again.Transform);
        Assert.Equal("10000", (string?)again.Element.Descendants(A + "srcRect").Single().Attribute("l"));
        Assert.Equal("A dot", again.Description);
        Assert.True(again.Decorative);
        string media = Assert.Single(BuildingTests.PartNames(back), p => p.StartsWith("ppt/media/", StringComparison.Ordinal));
        Assert.Equal(other, back.Package.GetPart("/" + media)!.Data);

        again.Decorative = false;
        Assert.False(again.Decorative);
        Assert.Empty(again.Element.Descendants(A + "extLst"));
    }

    [Fact]
    public void TableColumnsAndRowsKeepTheFrameInStep()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        GraphicFrame frame = slide.Shapes.AddTable(2, 2, Box);
        SlideTable table = frame.Table!;

        table.Columns[0].Width += 100_000;
        Assert.Equal(Box.Width + 100_000, frame.Transform!.Value.Width);
        table.AddColumn(200_000);
        Assert.Equal(Box.Width + 300_000, frame.Transform!.Value.Width);
        table.RemoveColumn(2);
        Assert.Equal(Box.Width + 100_000, frame.Transform!.Value.Width);

        long row = table.Rows[0].Height;
        table.AddRow();
        Assert.Equal(Box.Height + row, frame.Transform!.Value.Height);
        table.RemoveRow(2);
        Assert.Equal(Box.Height, frame.Transform!.Value.Height);

        table.Merge(0, 0, 1, 2);
        table.Cell(0, 0).Text = "Wide";
        Assert.Equal(2, table.Cell(0, 0).ColumnSpan);
        Assert.Equal(table.Columns.Sum(c => c.Width), frame.Transform!.Value.Width);
    }

    [Fact]
    public void ChangingAChartsTypeKeepsItsSeries()
    {
        Chart chart = SampleChart();
        ChartPlot line = chart.Plots[0].ChangeType(ChartType.Line);

        Assert.Equal(ChartType.Line, chart.Type);
        Assert.Equal(2, line.Series.Count);
        Assert.Equal([1.0, 2.0, 3.0], line.Series[0].Values.Numbers.Select(n => n!.Value));
        Assert.Equal(["Jan", "Feb", "Mar"], line.Series[0].Categories.Text);
        Assert.Throws<ArgumentException>(() => chart.Plots[0].ChangeType(ChartType.Pie));

        // Bars turned sideways take their axes with them: categories up the left, values along the bottom.
        line.ChangeType(ChartType.Bar);
        Assert.Equal([ChartAxisPosition.Left, ChartAxisPosition.Bottom], chart.Axes.Select(a => a.Position));
    }

    [Fact]
    public void ANewChartGetsAWorkbookThatHoldsItsValues()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        GraphicFrame frame = slide.Shapes.AddChart(SampleChart(), Box);

        Presentation back = BuildingTests.Reload(deck);
        Chart chart = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;
        Assert.Equal("Sheet1!$B$2:$B$4", chart.Series[0].Values.Reference);
        Assert.Equal("Sheet1!$A$2:$A$4", chart.Series[0].Categories.Reference);
        Assert.Equal("Sheet1!$C$1", chart.Series[1].NameReference);
        Dictionary<string, string> cells = Cells(back, back.Slides[0].Shapes[0]);
        Assert.Equal("North", cells["B1"]);
        Assert.Equal("Feb", cells["A3"]);
        Assert.Equal("6", cells["C4"]);
        Assert.Same(frame.Chart, frame.Chart);
    }

    [Fact]
    public void MoreValuesGrowTheReferencesAndTheWorkbook()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        slide.Shapes.AddChart(SampleChart(), Box);
        Presentation back = BuildingTests.Reload(deck);
        Chart chart = ((GraphicFrame)back.Slides[0].Shapes[0]).Chart!;

        chart.Series[0].Values.SetNumbers([7, 8, 9, 10]);
        chart.Series[0].Categories.SetText(["Jan", "Feb", "Mar", "Apr"]);
        chart.Series[1].Values.SetNumbers([1, 1]);
        chart.Series[1].Categories.SetText(["Jan", "Feb"]);
        chart.Series[1].Name = "West";

        Presentation again = BuildingTests.Reload(back);
        Chart read = ((GraphicFrame)again.Slides[0].Shapes[0]).Chart!;
        Assert.Equal("Sheet1!$B$2:$B$5", read.Series[0].Values.Reference);
        Assert.Equal("Sheet1!$C$2:$C$3", read.Series[1].Values.Reference);
        Dictionary<string, string> cells = Cells(again, again.Slides[0].Shapes[0]);
        Assert.Equal("10", cells["B5"]);
        Assert.Equal("Apr", cells["A5"]);
        Assert.False(cells.ContainsKey("C4"));

        // Categories shared by the series take the first series' labels; a renamed series' name goes above its values.
        Assert.Equal(["Jan", "Feb", "Mar", "Apr"], read.Series[1].Categories.Text);
        Assert.Equal("Sheet1!$C$1", read.Series[1].NameReference);
        Assert.Equal("West", cells["C1"]);
    }

    [Fact]
    public void ShrinkingTextGetsAFontScaleAndALineSpacingCut()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleAndContent)!);
        AutoShape body = (AutoShape)slide.FindPlaceholder(PlaceholderType.Body)!;
        Assert.Equal(TextAutofit.ShrinkOnOverflow, body.TextBody!.Autofit);

        body.TextBody.Text = "One line";
        body.TextBody.Fit();
        Assert.Equal(1, body.TextBody.FontScale);

        body.TextBody.Text = string.Join(Documents.ControlChar.ParagraphBreak, Enumerable.Range(1, 16).Select(i => "Line " + i));
        Presentation back = BuildingTests.Reload(deck);
        TextBody fitted = ((AutoShape)back.Slides[0].FindPlaceholder(PlaceholderType.Body)!).TextBody!;
        Assert.InRange(fitted.FontScale, 0.25, 0.9);
        Assert.Equal(0.2, fitted.LineSpacingReduction);
        Assert.Equal(0, (long)Math.Round(fitted.FontScale * 100_000) % 7500 % 2500);

        fitted.Text = "Short again";
        fitted.Fit();
        Assert.Equal(1, fitted.FontScale);
        Assert.Equal(0, fitted.LineSpacingReduction);
    }

    [Fact]
    public void AShapeThatResizesToItsTextGrows()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(Box with { Height = 100_000 }, "Hello");
        box.TextBody!.Autofit = TextAutofit.ResizeShape;
        long one = box.Transform!.Value.Height;
        Assert.True(one > 100_000);

        box.TextBody.Text = "Hello" + Documents.ControlChar.ParagraphBreak + "again";
        box.TextBody.Fit();
        Assert.True(box.Transform!.Value.Height > one * 1.5);
        Assert.Equal(TextAutofit.ResizeShape, BuildingTests.Reload(deck).Slides[0].Shapes[0] is AutoShape { TextBody: { } b } ? b.Autofit : TextAutofit.None);
    }

    internal static Chart SampleChart()
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1, 2, 3], ["Jan", "Feb", "Mar"], "North");
        chart.Plots[0].Series.Add([4, 5, 6], ["Jan", "Feb", "Mar"], "South");
        return chart;
    }

    private static XElement Run(string text, bool bold) =>
        new(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US"), new XAttribute("b", bold ? "1" : "0")), new XElement(A + "t", text));

    /// <summary>The cells of the first sheet of a chart frame's workbook, by reference, as their text.</summary>
    internal static Dictionary<string, string> Cells(Presentation deck, SlideShape frame)
    {
        string chart = deck.Package.Relationships(frame.Owner.PartName).Single(r => r.Type.EndsWith("/chart", StringComparison.Ordinal)).TargetName;
        string book = deck.Package.Relationships(chart).Single(r => r.Type.EndsWith("/package", StringComparison.Ordinal)).TargetName;
        using ZipArchive zip = new(new MemoryStream(deck.Package.GetPart(book)!.Data));
        XDocument sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        string[] shared = zip.GetEntry("xl/sharedStrings.xml") is { } entry
            ? [.. XDocument.Load(entry.Open()).Root!.Elements(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value)))]
            : [];
        Dictionary<string, string> cells = [];
        foreach (XElement c in sheet.Descendants(S + "c"))
        {
            string? value = (string?)c.Attribute("t") switch
            {
                "inlineStr" => string.Concat(c.Descendants(S + "t").Select(t => t.Value)),
                "s" => shared[int.Parse((string)c.Element(S + "v")!, System.Globalization.CultureInfo.InvariantCulture)],
                _ => (string?)c.Element(S + "v"),
            };
            if (value is not null)
            {
                cells[(string)c.Attribute("r")!] = value;
            }
        }

        return cells;
    }

    /// <summary>A 1 by 1 BMP of one red pixel.</summary>
    internal static byte[] Bmp()
    {
        byte[] bmp = new byte[58];
        "BM"u8.CopyTo(bmp);
        BitConverter.GetBytes(58).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(1).CopyTo(bmp, 18);
        BitConverter.GetBytes(1).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        BitConverter.GetBytes(4).CopyTo(bmp, 34);
        bmp[56] = 255;
        return bmp;
    }
}
