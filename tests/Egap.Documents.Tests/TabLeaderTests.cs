using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>Tab leaders drawn by the layout, as Word draws them.</summary>
public sealed class TabLeaderTests
{
    private static List<PdfTextGlyph> Glyphs(Document document)
    {
        using MemoryStream pdf = new();
        document.SaveAsPdf(pdf, new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        using PdfDocument opened = PdfDocument.Open(pdf.ToArray());
        return [.. opened.Pages[0].GetText().Glyphs];
    }

    private static Document Toc(TabLeader leader, params string[] titles)
    {
        Document document = new();
        Section section = document.AddSection();
        foreach (string title in titles)
        {
            Paragraph paragraph = section.Body.AddParagraph();
            paragraph.Format.TabStops = [new TabStop(432, TabAlignment.Right, leader)];
            paragraph.AddRun(title + "\t12").Format.FontName = "Liberation Serif";
        }

        return document;
    }

    [Theory]
    [InlineData(TabLeader.Dot, ".")]
    [InlineData(TabLeader.Hyphen, "-")]
    [InlineData(TabLeader.Underscore, "_")]
    [InlineData(TabLeader.Heavy, "_")]
    [InlineData(TabLeader.MiddleDot, "\u00B7")]
    public void LeadersFillTheTabWithTheirCharacter(TabLeader leader, string character)
    {
        List<PdfTextGlyph> glyphs = Glyphs(Toc(leader, "Introduction"));
        List<PdfTextGlyph> fill = [.. glyphs.Where(g => g.Text == character)];
        Assert.True(fill.Count > 20);

        // The leader lies between the title and the page number, never over either.
        double titleEnd = glyphs.Where(g => g.Text == "n").Max(g => g.Box.Right);
        double numberStart = glyphs.Where(g => g.Text == "1").Min(g => g.Box.Left);
        Assert.All(fill, g => Assert.InRange(g.Origin.X, titleEnd - 0.01, numberStart));
    }

    [Fact]
    public void LeaderCharactersLineUpOnAPageGrid()
    {
        // Word puts each leader character in a cell of its advance (whole 1/600 inches) counted from the page's left edge, so
        // the dots of every line stand over each other whatever the text before them.
        List<PdfTextGlyph> dots = [.. Glyphs(Toc(TabLeader.Dot, "Introduction", "A much longer chapter title", "x")).Where(g => g.Text == ".")];
        double pitch = dots.Zip(dots.Skip(1)).Select(p => p.Second.Origin.X - p.First.Origin.X).Where(d => d > 0).Min();
        Assert.Equal(0, Math.Round(pitch * 600 / 72, 3) % 1, 3);
        Assert.All(dots, d => Assert.Equal(0, Math.Round(d.Origin.X / pitch, 2) % 1, 2));
        IEnumerable<double> ends = dots.GroupBy(d => Math.Round(d.Origin.Y)).Select(line => Math.Round(line.Max(d => d.Origin.X), 2));
        Assert.Single(ends.Distinct());
    }

    [Fact]
    public void ALeaderBeforeALeftStopEndsAtTheStop()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.TabStops = [new TabStop(288, TabAlignment.Left, TabLeader.Dot)];
        paragraph.AddRun("Name\tvalue");
        List<PdfTextGlyph> glyphs = Glyphs(document);
        double value = glyphs.Where(g => g.Text == "v").Min(g => g.Box.Left);
        Assert.True(glyphs.Where(g => g.Text == ".").Max(g => g.Box.Right) <= value + 0.01);
    }

    [Fact]
    public void ALineOfJustATabStillDrawsItsLeader()
    {
        // A fill-in line (or XSL-FO's rule leader alone in a block) has no text to take the leader's font from.
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.TabStops = [new TabStop(300, TabAlignment.Right, TabLeader.Underscore)];
        paragraph.MarkFormat.FontName = "Liberation Serif";
        paragraph.AddRun("\t");
        List<PdfTextGlyph> glyphs = Glyphs(document);
        Assert.True(glyphs.Count(g => g.Text == "_") > 30);
    }

    [Fact]
    public void TabsWithoutLeadersDrawNothing()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.TabStops = [new TabStop(288, TabAlignment.Left)];
        paragraph.AddRun("Name\tvalue");
        Assert.DoesNotContain(Glyphs(document), g => g.Text == ".");
    }

    [Fact]
    public void LeadersInTinyFontsStayBounded()
    {
        Document document = Toc(TabLeader.Dot, "Tiny");
        foreach (Run run in document.Sections[0].Body.Descendants<Run>())
        {
            run.Format.Size = 0.5;
        }

        Assert.InRange(Glyphs(document).Count(g => g.Text == "."), 1, 4096);
    }
}
