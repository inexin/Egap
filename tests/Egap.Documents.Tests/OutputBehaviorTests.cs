using System.Reflection;

using Egap.Documents.Charts;
using Egap.Documents.Pdf;
using Egap.Documents.Reports;

namespace Egap.Documents.Tests;

/// <summary>Mail merge, reports, letterheads, preview, plain text and reading a document from several threads.</summary>
public sealed class OutputBehaviorTests
{
    [Fact]
    public void AnIfFieldThatReadsThePageStaysAField()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.InsertField("MERGEFIELD Name");
        builder.Writeln();
        builder.InsertField("IF 1 = 1 \"plain\" \"\"");
        builder.Writeln();
        builder.MoveToHeaderFooter(HeaderFooterKind.HeaderPrimary);
        Field header = builder.InsertField("IF ");
        builder.MoveTo((Node?)header.Separator ?? header.End);
        builder.InsertField("PAGE");
        builder.MoveTo((Node?)header.Separator ?? header.End);
        builder.Write(" > 1 \"Continued for ");
        builder.InsertField("MERGEFIELD Name");
        builder.MoveTo(document.Sections[0].Body.Paragraphs.Last());
        Field merged = builder.InsertField("IF ");
        builder.MoveTo((Node?)merged.Separator ?? merged.End);
        builder.InsertField("MERGEFIELD Name");
        builder.MoveTo((Node?)merged.Separator ?? merged.End);
        builder.Write(" = \"Ann\" \"Hello\" \"\"");

        document.FillMergeFields(MergeData.From(new Dictionary<string, object?> { ["Name"] = "Ann" }));

        // The header's IF and the one without a merge field are still fields; the one that tested a value is its text.
        Assert.Equal([FieldKind.If, FieldKind.If, FieldKind.Page], document.GetFields().Select(f => f.Kind));
        Assert.Contains("Hello", document.Sections[0].Body.Paragraphs.Last().GetText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("break")]
    [InlineData("footnote")]
    [InlineData("formula")]
    public void RemovingEmptyParagraphsKeepsOneThatStillHoldsSomething(string what)
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.Writeln("first");
        builder.InsertField("MERGEFIELD Note");
        Paragraph paragraph = builder.CurrentParagraph;
        paragraph.Inlines.Add(what switch
        {
            "break" => new Break(document, BreakKind.Page),
            "footnote" => new Footnote(document),
            _ => (Inline)new Island(document, IslandKind.Math, "docx", "<m:oMath/>"),
        });

        document.FillMergeFields(MergeData.From(new Dictionary<string, object?> { ["Note"] = "" }), new MailMergeOptions { RemoveEmptyParagraphs = true });

        Assert.Same(document, paragraph.Parent is null ? null : paragraph.Document);
    }

    [Fact]
    public void RegionsOfOneNameInsideEachOtherRepeatTheOuterRecordsOnce()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        for (int i = 0; i < 4; i++)
        {
            builder.InsertField("MERGEFIELD TableStart:Lines");
            builder.Writeln();
        }

        builder.InsertField("MERGEFIELD Name");
        builder.Writeln();
        for (int i = 0; i < 4; i++)
        {
            builder.InsertField("MERGEFIELD TableEnd:Lines");
            builder.Writeln();
        }

        List<Dictionary<string, object?>> lines = [.. Enumerable.Range(0, 5).Select(i => new Dictionary<string, object?> { ["Name"] = "line" })];

        document.FillMergeFields(MergeData.From(new Dictionary<string, object?> { ["Lines"] = lines }));

        Assert.True(document.Sections[0].Body.Blocks.Count < 100, $"{document.Sections[0].Body.Blocks.Count} blocks");
    }

    [Fact]
    public void LineBreaksAndTabsInAMergedValueAreKeptInAWordFile()
    {
        Document document = new();
        new DocumentBuilder(document).InsertField("MERGEFIELD Address");

        document.FillMergeFields(MergeData.From(new Dictionary<string, object?> { ["Address"] = "12 High Street\r\nLondon\tEC1" }));

        MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        Document read = DocxFormat.Load(docx);
        Assert.Single(read.Descendants<Break>());
        Assert.Single(read.Descendants<Tab>());
    }

    [Fact]
    public void RowsEndEachItemsRow()
    {
        Document document = Report.Create(r => r.Page(p => p.Content().Table(t =>
        {
            t.Columns(3);
            t.Cell().Text("begun");
            t.Rows([1, 2], i => i == 1 ? ["a", "b"] : ["c", "d", "e"]);
            t.Cell().Text("after");
        })));

        string[] rows = [.. Assert.Single(document.Descendants<Table>()).Rows.Select(row => string.Join('|', row.Cells.Select(c => c.GetText().Trim())))];

        Assert.Equal(["begun||", "a|b|", "c|d|e", "after||"], rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReportPageShowsOnlyTheHeaderAndFooterItDeclares(bool letterhead)
    {
        PdfLetterhead? paper = null;
        if (letterhead)
        {
            MemoryStream pdf = new();
            Document page = new();
            page.AddSection().Body.AddParagraph("x");
            page.SaveAsPdf(pdf);
            paper = PdfLetterhead.From(pdf.ToArray());
        }

        Document document = Report.Create(r =>
        {
            r.Page(p =>
            {
                p.Header().Text("Only here");
                p.Footer().Text("Foot");
                p.Content().Text("One");
            });
            r.Page(p =>
            {
                if (paper is not null)
                {
                    p.Letterhead(paper);
                }

                p.Content().Text("Two");
            });
        });

        Section second = document.Sections[1];
        foreach (HeaderFooterKind kind in (HeaderFooterKind[])[HeaderFooterKind.HeaderPrimary, HeaderFooterKind.FooterPrimary])
        {
            HeaderFooter? story = second.HeadersFooters[kind];
            Assert.NotNull(story);
            Assert.DoesNotContain("Only here", story.GetText(), StringComparison.Ordinal);
            Assert.DoesNotContain("Foot", story.GetText(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(12)]
    public void APictureInACellFitsBesideThePadding(int padding)
    {
        // A picture wider than the column; strict layout, the reports' default, refuses anything that runs out of its cell.
        using Egami.Raster<Egami.Pixels.Rgba8> raster = Egami.Raster.Create(2000, 100, new Egami.Pixels.Rgba8(128, 128, 128, 255));
        using MemoryStream stream = new();
        raster.Save(stream, Egami.Formats.Png.PngFormat.Info);
        byte[] png = stream.ToArray();
        Picture? picture = null;
        Document document = Report.Create(r => r.Page(p => p.Content().Table(t =>
        {
            t.Columns(2);
            picture = t.Cell().Image(new ImageData(png, "image/png"));
            t.Cell().Text("x");
            if (padding != 3)
            {
                t.CellPadding(padding);
                picture = t.Cell().Image(new ImageData(png, "image/png"));
            }
        })));

        double column = Assert.Single(document.Descendants<Table>()).Grid![0];
        Assert.Equal(column - (2 * padding), picture!.Width, 3);
    }

    [Fact]
    public void ACellWithABackgroundKeepsTheTablesPadding()
    {
        Document document = Report.Create(r => r.Page(p => p.Content().Table(t =>
        {
            t.Columns(2).CellPadding(5);
            t.Cell().Background("EEEEEE").Text("a");
            t.Cell().Padding(0, 0, 0, 9).Text("b");
        })));

        Cell[] cells = [.. document.Descendants<Cell>()];
        Assert.Null(cells[0].Format.MarginLeft);
        Assert.Null(cells[0].Format.MarginTop);
        Assert.Equal(9, cells[1].Format.MarginLeft);
        Assert.Equal(0, cells[1].Format.MarginRight);
    }

    [Fact]
    public void ACellPaddedWithNoneHasNone()
    {
        Document document = Report.Create(r => r.Page(p => p.Content().Table(t =>
        {
            t.Columns(2).CellPadding(5);
            t.Cell().Padding(0).Text("a");
            t.Cell().Padding(0, 10).Text("b");
        })));

        Cell[] cells = [.. document.Descendants<Cell>()];
        Assert.Equal([0, 0, 0, 0], [cells[0].Format.MarginTop, cells[0].Format.MarginLeft, cells[0].Format.MarginBottom, cells[0].Format.MarginRight]);
        Assert.Equal([0, 10, 0, 10], [cells[1].Format.MarginTop, cells[1].Format.MarginLeft, cells[1].Format.MarginBottom, cells[1].Format.MarginRight]);
    }

    [Fact]
    public void AReportsTextStyleCoversEveryScript()
    {
        Document document = Report.Create(r => r.Page(p => p.Content().Text("a").FontFamily("Noto Sans").FontSize(20).Bold().Italic()));

        RunFormat format = document.Descendants<Run>().First(run => run.Text == "a").Format;

        Assert.Equal("Noto Sans", format.FontEastAsia);
        Assert.Equal(20, format.SizeComplexScript);
        Assert.True(format.BoldComplexScript);
        Assert.True(format.ItalicComplexScript);
    }

    [Fact]
    public void ALetterheadForLaterPagesStartsTheFirstPageFromWhatItShows()
    {
        Document page = new();
        DocumentBuilder pages = new(page);
        pages.InsertBreak(BreakKind.Page);
        MemoryStream pdf = new();
        page.SaveAsPdf(pdf);

        Document document = new();
        Section section = document.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("ACME");
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("foot");
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderFirst).AddParagraph("stale");
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterFirst);

        section.SetLetterhead(PdfLetterhead.From(pdf.ToArray(), firstPage: 1, otherPages: 2));

        string header = section.HeadersFooters[HeaderFooterKind.HeaderFirst]!.GetText();
        Assert.Contains("ACME", header, StringComparison.Ordinal);
        Assert.DoesNotContain("stale", header, StringComparison.Ordinal);
        Assert.Contains("foot", section.HeadersFooters[HeaderFooterKind.FooterFirst]!.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ALetterheadLeavesTheFirstPageHeaderALaterSectionShows()
    {
        Document page = new();
        page.AddSection().Body.AddParagraph("LETTER PAPER");
        MemoryStream pdf = new();
        page.SaveAsPdf(pdf);

        Document document = new();
        Section section = document.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Running");
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderFirst).AddParagraph("Title page");
        Section later = document.AddSection();
        later.PageSetup.DifferentFirstPage = true;

        section.SetLetterhead(PdfLetterhead.From(pdf.ToArray(), firstPage: 1, otherPages: 1));

        Assert.Contains("Title page", later.HeadersFooters[HeaderFooterKind.HeaderFirst]!.GetText(), StringComparison.Ordinal);
        Assert.Contains("Running", section.HeadersFooters[HeaderFooterKind.HeaderFirst]!.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePreviewGoesStraightToTheToolOnThisMachine()
    {
        Assert.False(DocumentPreview.Handler.UseProxy);
        Assert.False(DocumentPreview.Handler.AllowAutoRedirect);
    }

    [Fact]
    public void TextBoxesInTableCellsAreInThePlainText()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 2);
        Paragraph paragraph = table.Rows[0].Cells[0].Paragraphs.First();
        paragraph.AddRun("Cell");
        Shape shape = new(document, ShapeKind.Rectangle, 50, 20);
        paragraph.Inlines.Add(shape);
        shape.AddTextBox().AddParagraph("Note");

        Assert.Contains("Cell Note", document.ToText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThreadsReadingAChartAllGetIt()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph().Inlines.Add(new Island(document, Chart.Create(ChartType.Column), 200, 100));
        MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        Document loaded = DocxFormat.Load(docx);

        using Barrier barrier = new(4);
        for (int i = 0; i < 50; i++)
        {
            Island island = loaded.Clone().Descendants<Island>().Single();
            Chart?[] read = new Chart?[4];
            Thread[] threads = [.. Enumerable.Range(0, 4).Select(t => new Thread(() =>
            {
                barrier.SignalAndWait();
                read[t] = island.Chart;
            }))];
            Array.ForEach(threads, t => t.Start());
            Array.ForEach(threads, t => t.Join());

            Assert.All(read, chart => Assert.Same(read[0], chart));
            Assert.NotNull(read[0]);
        }
    }

    [Fact]
    public void ThePictureContextIsNeverSeenHalfSet()
    {
        Type imaging = typeof(Document).Assembly.GetType("Egap.Documents.Imaging", throwOnError: true)!;
        FieldInfo cached = imaging.GetField("cached", BindingFlags.NonPublic | BindingFlags.Static)!;
        PropertyInfo context = imaging.GetProperty("Context")!;
        using CancellationTokenSource stop = new();
        Thread reset = new(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                cached.SetValue(null, null);
            }
        });
        reset.Start();
        try
        {
            for (int i = 0; i < 20_000; i++)
            {
                Assert.NotNull(context.GetValue(null));
            }
        }
        finally
        {
            stop.Cancel();
            reset.Join();
        }
    }
}
