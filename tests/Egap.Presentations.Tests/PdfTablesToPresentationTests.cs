using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

using DocumentCell = Egap.Documents.Cell;

namespace Egap.Presentations.Tests;

/// <summary>Tables in a PDF made into PowerPoint tables: grid, merged cells, text, borders and fills.</summary>
public sealed class PdfTablesToPresentationTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;

    /// <summary>A page with a ruled table of three columns: a shaded header row, two body rows, and a cell spanning two columns.</summary>
    private static PdfDocument Ruled()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Quarterly figures");
        Table table = body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        Row header = table.AddRow();
        foreach (string name in (string[])["Region", "Sales", "Growth"])
        {
            DocumentCell cell = Add(header, name);
            cell.Format.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("D9E2F3"));
        }

        foreach ((string a, string b, string c) in (List<(string, string, string)>)[("North", "1,200", "4 %"), ("South", "980", "-2 %")])
        {
            Row row = table.AddRow();
            Add(row, a);
            Add(row, b);
            Add(row, c);
        }

        Row total = table.AddRow();
        Add(total, "Total of both regions").Format.GridSpan = 2;
        Add(total, "1 %");

        using PdfDocument made = document.ToPdf(new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);

        static DocumentCell Add(Row row, string text)
        {
            DocumentCell cell = row.AddCell();
            cell.AddParagraph(text);
            return cell;
        }
    }

    [Fact]
    public void ARuledTableIsAPowerPointTableWithItsBordersFillsAndMergedCells()
    {
        using PdfDocument pdf = Ruled();

        Presentation deck = Presentation.FromPdf(pdf);

        Slide slide = deck.Slides[0];
        XElement tbl = Assert.Single(slide.ShapeTree.Descendants(A + "tbl"));
        Assert.Equal(3, tbl.Element(A + "tblGrid")!.Elements(A + "gridCol").Count());
        List<XElement> rows = [.. tbl.Elements(A + "tr")];
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal(3, r.Elements(A + "tc").Count()));
        Assert.Equal("Region", Text(rows[0].Elements(A + "tc").First()));
        Assert.Equal("1,200", Text(rows[1].Elements(A + "tc").ElementAt(1)));

        // The spanned cell, and the position it covers.
        XElement spanned = rows[3].Elements(A + "tc").First();
        Assert.Equal("2", (string?)spanned.Attribute("gridSpan"));
        Assert.Equal("Total of both regions", Text(spanned));
        Assert.Equal("1", (string?)rows[3].Elements(A + "tc").ElementAt(1).Attribute("hMerge"));

        // Borders from the grid's rules, and the header's shading.
        XElement first = rows[1].Elements(A + "tc").First().Element(A + "tcPr")!;
        Assert.NotNull(first.Element(A + "lnT")!.Element(A + "solidFill"));
        Assert.NotNull(first.Element(A + "lnL")!.Element(A + "solidFill"));
        Assert.Equal("D9E2F3", (string?)rows[0].Elements(A + "tc").First().Element(A + "tcPr")!.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val"));
        Assert.Null(rows[1].Elements(A + "tc").First().Element(A + "tcPr")!.Element(A + "solidFill"));

        // The rules and shading are the table's, not shapes of their own; the slide still draws.
        Assert.DoesNotContain(slide.ShapeTree.Elements(P + "sp"), s => s.Element(P + "txBody") is null);
        MemoryStream saved = new();
        deck.Save(saved);
        saved.Position = 0;
        using Raster<Rgba8> drawn = Presentation.Load(saved).Slides[0].Render(new SlideRenderOptions { Width = 200 });
        Assert.Equal(200, drawn.Width);
    }

    [Fact]
    public void WithoutTablesTheCellsAreTextBoxesOverDrawnRules()
    {
        using PdfDocument pdf = Ruled();

        Slide slide = Presentation.FromPdf(pdf, new PdfToPresentationOptions { Tables = false }).Slides[0];

        Assert.Empty(slide.ShapeTree.Descendants(A + "tbl"));
        Assert.Contains(slide.ShapeTree.Elements(P + "sp"), s => s.Element(P + "txBody") is null);
    }

    private static string Text(XElement cell) => string.Concat(cell.Descendants(A + "t").Select(t => t.Value)).Replace("\u200B", string.Empty, StringComparison.Ordinal).Trim();
}
