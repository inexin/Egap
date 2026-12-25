using System.Text;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Tables;

/// <summary>Tables on unusual pages: text of mixed sizes in a cell, very fine grids, text beside a grid.</summary>
public sealed class TableLimitTests
{
    [Fact]
    public void ASubscriptStaysWhereItStandsInABorderlessCell()
    {
        string content = Show(72, 700, "Name") + Show(200, 700, "Formula") + Show(72, 680, "Water")
            + "BT /F1 10 Tf 200 680 Td (H) Tj /F1 6.5 Tf -2 Ts (2) Tj /F1 10 Tf 0 Ts (O) Tj ET "
            + Show(72, 660, "Salt") + Show(200, 660, "NaCl")
            // Running text, so that the page's usual word gap is that of words and not of columns.
            + string.Concat(Enumerable.Range(0, 6).Select(i => Show(72, 500 - (i * 12), "some ordinary words of running text on a line here")));
        using PdfDocument pdf = RawPdf.Page(content);
        PageContent page = PageReader.Read(pdf, 0);

        TableDraft table = Assert.Single(BorderlessTables.Find(page.Glyphs, [], [new PageBox(60, 80, 300, 140)], LayoutThresholds.Default, false));

        Assert.Contains(table.Cells, c => c.Text == "H2O");
    }

    [Fact]
    public void AGridOfMoreSquaresThanATableHasIsNoTable()
    {
        StringBuilder content = new();
        for (int i = 0; i <= 400; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"0 {i * 2} m 800 {i * 2} l S {i * 2} 0 m {i * 2} 800 l S ");
        }

        using PdfDocument pdf = RawPdf.Page(content.ToString(), 800, 800);
        List<RuledTables.Rule> rules = RuledTables.Merge(RuledTables.Rules(PageReader.Read(pdf, 0).Paths));

        Assert.Empty(RuledTables.Candidates(rules, [], empty: true));
    }

    [Fact]
    public void TextBesideTheRuledColumnsIsNotLeftOut()
    {
        // Two ruled columns, three rows, and a short note in an unruled third column.
        string content = string.Concat(Enumerable.Range(0, 4).Select(i => $"72 {700 - (i * 20)} m 372 {700 - (i * 20)} l S "))
            + string.Concat(Enumerable.Range(0, 3).Select(i => $"{72 + (i * 150)} 640 m {72 + (i * 150)} 700 l S "))
            + string.Concat(Enumerable.Range(0, 3).Select(i => Show(80, 686 - (i * 20), "A long enough cell text") + Show(230, 686 - (i * 20), "Another long cell text")))
            + Show(400, 686, "x");
        using PdfDocument pdf = RawPdf.Page(content);
        PageContent page = PageReader.Read(pdf, 0);
        List<CellDraft> cells = [];
        for (int r = 0; r < 3; r++)
        {
            double top = 92 + (r * 20);
            List<PageLine> row = PageReader.Lines(page.Glyphs.Where(g => g.Box.CenterY >= top && g.Box.CenterY < top + 20));
            List<PageLine> pieces = [.. row.SelectMany(l => BlockBuilder.Cut(l, 0.25, LayoutThresholds.Default))];
            for (int c = 0; c < 3; c++)
            {
                cells.Add(new CellDraft(r, c, 1, 1, false, c < pieces.Count ? [pieces[c]] : []));
            }
        }

        Assert.Equal("x", cells[2].Text);
        TableDraft? placed = TaggedGrids.OnRules(new TableDraft(cells, 3, 3), RuledTables.Merge(RuledTables.Rules(page.Paths)));

        Assert.True(placed is null || placed.Cells.Any(c => c.Text == "x"), "the note is in no cell");
    }

    private static string Show(double x, double y, string text)
    {
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 10 Tf {x} {y} Td ({text}) Tj ET ");
    }
}
