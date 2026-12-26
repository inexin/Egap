using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Decks as documents keep numbering, crops and table shapes, and bound what a chart's table takes.</summary>
public sealed class BridgeContentTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;

    private static Slide Blank(Presentation deck) => deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);

    [Fact]
    public void ANumberedListGoesOnAfterASublistOfAnotherStyle()
    {
        Presentation deck = Presentation.Create();
        AutoShape box = Blank(deck).Shapes.AddTextBox(new ShapeTransform(0, 0, 914400, 914400), "One\rSub\rTwo\rSub\rThree");
        XElement[] paragraphs = [.. box.TextBody!.Paragraphs.Select(p => p.Element)];
        for (int i = 0; i < paragraphs.Length; i++)
        {
            bool sub = i % 2 == 1;
            XElement? properties = paragraphs[i].Element(A + "pPr");
            if (properties is null)
            {
                paragraphs[i].AddFirst(properties = new XElement(A + "pPr"));
            }

            properties.SetAttributeValue("lvl", sub ? "1" : "0");
            properties.Add(new XElement(A + "buAutoNum", new XAttribute("type", sub ? "alphaLcPeriod" : "arabicPeriod")));
        }

        Paragraph[] written = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(written[0].Format.List, written[2].Format.List);
        Assert.Equal(written[0].Format.List, written[4].Format.List);
        Assert.NotEqual(written[0].Format.List, written[1].Format.List);

        // A sublist starts again under each item.
        Assert.NotEqual(written[1].Format.List, written[3].Format.List);
    }

    [Fact]
    public void ACroppedPictureStaysCropped()
    {
        Presentation deck = Presentation.Create();
        PictureShape picture = Blank(deck).Shapes.AddPicture(Convert.FromBase64String(PptxBuilder.PngBase64), new ShapeTransform(0, 0, 914400, 914400));
        picture.Element.Element(P + "blipFill")!.Element(A + "blip")!.AddAfterSelf(new XElement(A + "srcRect", new XAttribute("l", "50000"), new XAttribute("b", "10000")));

        Picture written = deck.ToDocument().Sections[0].Body.Paragraphs.SelectMany(p => p.Inlines.OfType<Picture>()).Single();

        Assert.Equal((0.5, 0, 0, 0.1), written.Crop);
    }

    [Fact]
    public void ACellSpansNoMoreColumnsThanItsTableHas()
    {
        Presentation deck = Presentation.Create();
        SlideTable source = Blank(deck).Shapes.AddTable(2, 3, new ShapeTransform(0, 0, 5486400, 741680)).Table!;
        source.Cell(0, 1).Element.SetAttributeValue("gridSpan", "2000000000");
        source.Cell(0, 2).Element.SetAttributeValue("gridSpan", "2000000000");
        source.Cell(1, 0).Element.SetAttributeValue("gridSpan", "2000000000");
        source.Cell(1, 1).Element.SetAttributeValue("hMerge", "1");
        source.Cell(1, 2).Element.SetAttributeValue("hMerge", "1");

        Table table = (Table)deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);

        Assert.Equal([1, 2, 1], table.Rows[0].Cells.Select(c => Math.Max(1, c.Format.GridSpan ?? 1)));
        Assert.Equal(3, table.Rows[1].Cells.Single().Format.GridSpan);
    }

    private static Chart Columns(int series, IReadOnlyList<double?> values)
    {
        Chart chart = Chart.Create(ChartType.Column);
        for (int s = 0; s < series; s++)
        {
            chart.Plots[0].Series.Add(values, name: "S");
        }

        return chart;
    }

    [Fact]
    public void AChartThatOnlyClaimsPointsHasNoRows()
    {
        Presentation deck = Presentation.Create();
        Blank(deck).Shapes.AddChart(Columns(2, new double?[50_000]), new ShapeTransform(0, 0, 4572000, 2743200));

        Table table = (Table)deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);

        Assert.Single(table.Rows);
    }

    [Fact]
    public void ChartTablesShareOneBoundAcrossADeck()
    {
        Presentation deck = Presentation.Create();
        double?[] values = [.. Enumerable.Range(0, 10_000).Select(i => (double?)i)];
        Slide slide = Blank(deck);
        for (int i = 0; i < 12; i++)
        {
            slide.Shapes.AddChart(Columns(20, values), new ShapeTransform(0, 0, 4572000, 2743200));
        }

        Document document = deck.ToDocument();

        long cells = document.Sections[0].Body.Blocks.OfType<Table>().Sum(t => (long)t.Rows.Count * t.Rows[0].Cells.Count);
        Assert.InRange(cells, 1_000_000, 2_010_000);
    }
}
