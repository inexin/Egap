using System.IO.Compression;
using System.Xml.Linq;

using Egami.Fonts.Layout;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Pdf.Content;

namespace Egap.Documents.Tests;

/// <summary>
/// Word's document grid (<c>w:docGrid</c>): its type, line pitch and character space through DOCX, lines that snap to the
/// pitch, table cells that snap only under adjustLineHeightInTable, and underlines that leave out a line's trailing spaces
/// unless ulTrailSpace is on.
/// </summary>
public class WordDocumentGridTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [Theory]
    [InlineData(DocumentGridType.None, "default")]
    [InlineData(DocumentGridType.Lines, "lines")]
    [InlineData(DocumentGridType.LinesAndCharacters, "linesAndChars")]
    [InlineData(DocumentGridType.SnapToCharacters, "snapToChars")]
    public void GridGoesThroughDocx(DocumentGridType type, string name)
    {
        Document document = new();
        Section section = document.AddSection();
        section.Body.AddParagraph("text");
        section.PageSetup.DocumentGrid = type;
        section.PageSetup.GridLinePitch = 15.6;
        section.PageSetup.GridCharacterSpace = -1638;

        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);

        XElement grid = Part(stream.ToArray(), "word/document.xml").Descendants(W + "docGrid").Single();
        Assert.Equal(name, (string?)grid.Attribute(W + "type"));
        Assert.Equal("312", (string?)grid.Attribute(W + "linePitch"));
        Assert.Equal("-1638", (string?)grid.Attribute(W + "charSpace"));
        PageSetup read = DocxFormat.Load(new MemoryStream(stream.ToArray())).Sections[0].PageSetup;
        Assert.Equal(type, read.DocumentGrid);
        Assert.Equal(15.6, read.GridLinePitch!.Value, 3);
        Assert.Equal(-1638, read.GridCharacterSpace);
    }

    [Theory]
    [InlineData(DocumentGridType.None)]
    [InlineData(DocumentGridType.Lines)]
    [InlineData(DocumentGridType.LinesAndCharacters)]
    [InlineData(DocumentGridType.SnapToCharacters)]
    public void GridGoesThroughRtf(DocumentGridType type)
    {
        Document document = GridDocument(type, 15.6);
        using MemoryStream stream = new();
        RtfFormat.Save(document, stream);

        PageSetup read = RtfFormat.Load(new MemoryStream(stream.ToArray())).Sections[0].PageSetup;
        Assert.Equal(type, read.DocumentGrid);
        Assert.Equal(15.6, read.GridLinePitch!.Value, 3);
    }

    [Fact]
    public void AGridWithoutATypeKeepsJustItsPitch()
    {
        Document document = new();
        Section section = document.AddSection();
        section.Body.AddParagraph("text");
        section.PageSetup.GridLinePitch = 18;

        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);

        XElement grid = Part(stream.ToArray(), "word/document.xml").Descendants(W + "docGrid").Single();
        Assert.Null(grid.Attribute(W + "type"));
        PageSetup read = DocxFormat.Load(new MemoryStream(stream.ToArray())).Sections[0].PageSetup;
        Assert.Null(read.DocumentGrid);
        Assert.Equal(18, read.GridLinePitch);
    }

    [Theory]
    [InlineData(LineSpacingRule.Multiple, 1.0, 18)]
    [InlineData(LineSpacingRule.Multiple, 1.5, 27)]
    [InlineData(LineSpacingRule.AtLeast, 15.0, 18)]
    [InlineData(LineSpacingRule.Exactly, 13.0, 13)]
    public void LinesTakeTheGridsPitch(LineSpacingRule rule, double spacing, double expected)
    {
        Document document = GridDocument(DocumentGridType.Lines, 18);
        foreach (Paragraph paragraph in document.Sections[0].Body.Paragraphs)
        {
            paragraph.Format.LineSpacingRule = rule;
            paragraph.Format.LineSpacing = spacing;
        }

        Assert.All(Gaps(document), gap => Assert.Equal(expected, gap, 2));
    }

    [Fact]
    public void WithoutALineGridLinesKeepTheirHeight()
    {
        double[] plain = Gaps(GridDocument(DocumentGridType.None, 18));

        Assert.All(plain, gap => Assert.True(gap < 17, $"{gap}"));
        Assert.Equal(plain, Gaps(GridDocument(null, 18)));
    }

    [Fact]
    public void AParagraphThatDoesNotSnapKeepsItsHeight()
    {
        Document document = GridDocument(DocumentGridType.Lines, 18);
        foreach (Paragraph paragraph in document.Sections[0].Body.Paragraphs)
        {
            paragraph.Format.SnapToGrid = false;
        }

        Assert.Equal(Gaps(GridDocument(DocumentGridType.None, 18)), Gaps(document));
    }

    [Fact]
    public void TallLinesTakeWholeRowsWithTheTextCentred()
    {
        Document grid = GridDocument(DocumentGridType.LinesAndCharacters, 18, size: 20);
        Document plain = GridDocument(DocumentGridType.None, 18, size: 20);

        double natural = Gaps(plain)[0];
        Assert.True(natural is > 18 and < 36, $"{natural}");
        Assert.All(Gaps(grid), gap => Assert.Equal(36, gap, 2));

        // The first baseline moves down by half the extra space.
        double first = Baselines(grid)[0] - Baselines(plain)[0];
        Assert.Equal((36 - natural) / 2, first, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CellsSnapOnlyUnderAdjustLineHeightInTable(bool flag)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.DocumentGrid = DocumentGridType.Lines;
        section.PageSetup.GridLinePitch = 18;
        Cell cell = section.Body.AddTable(1, 1).Rows[0].Cells[0];
        for (int i = 0; i < 3; i++)
        {
            Paragraph line = i == 0 && cell.Paragraphs.FirstOrDefault() is { } existing ? existing : cell.AddParagraph();
            line.AddRun("cell line " + i);
            line.Format.LineSpacing = 1;
            line.Format.SpaceAfter = 0;
            line.Format.SpaceBefore = 0;
        }

        document.Settings.WordCompatibility.AdjustLineHeightInTable = flag;

        double[] gaps = Gaps(document);
        Assert.NotEmpty(gaps);
        Assert.All(gaps, gap => Assert.Equal(flag ? 18 : gaps[0], gap, 2));
        Assert.Equal(flag, Math.Abs(gaps[0] - 18) < 0.01);
    }

    [Theory]
    [InlineData("adjustLineHeightInTable")]
    [InlineData("ulTrailSpace")]
    public void FlagsGoThroughDocx(string name)
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("text");
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        Assert.False(name == "ulTrailSpace" ? compatibility.UnderlineTrailingSpaces : compatibility.AdjustLineHeightInTable);
        if (name == "ulTrailSpace")
        {
            compatibility.UnderlineTrailingSpaces = true;
        }
        else
        {
            compatibility.AdjustLineHeightInTable = true;
        }

        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);

        Assert.NotNull(Part(stream.ToArray(), "word/settings.xml").Element(W + "compat")!.Element(W + name));
        WordCompatibility read = DocxFormat.Load(new MemoryStream(stream.ToArray())).Settings.WordCompatibility;
        Assert.True(name == "ulTrailSpace" ? read.UnderlineTrailingSpaces : read.AdjustLineHeightInTable);
        Assert.DoesNotContain(name, read.OtherSettings.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnderlinesLeaveOutTrailingSpacesUnlessUlTrailSpaceIsOn(bool flag)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.AddRun("Name:   ", new RunFormat { Underline = UnderlineStyle.Single });
        document.Settings.WordCompatibility.UnderlineTrailingSpaces = flag;

        (double text, double bar) = DecorationEnd(document);

        Assert.Equal(!flag, Math.Abs(bar - text) < 0.5);
        Assert.Equal(flag, bar > text + 3);
    }

    [Fact]
    public void StrikethroughAloneKeepsTrailingSpaces()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.AddRun("struck   ", new RunFormat { Strikethrough = true });

        (double text, double bar) = DecorationEnd(document);

        Assert.True(bar > text + 3, $"{text} {bar}");
    }

    [Fact]
    public void OdtDocumentsKeepTrailingSpacesUnderlined()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.AddRun("Name:   ", new RunFormat { Underline = UnderlineStyle.Single });
        using MemoryStream stream = new();
        OdtFormat.Save(document, stream);

        (double text, double bar) = DecorationEnd(OdtFormat.Load(new MemoryStream(stream.ToArray())));

        Assert.True(bar > text + 3, $"{text} {bar}");
    }

    [Fact]
    public void CloneKeepsTheGrid()
    {
        Document document = GridDocument(DocumentGridType.Lines, 15.6);
        document.Settings.WordCompatibility.AdjustLineHeightInTable = true;

        Document copy = document.Clone();

        Assert.Equal(DocumentGridType.Lines, copy.Sections[0].PageSetup.DocumentGrid);
        Assert.Equal(15.6, copy.Sections[0].PageSetup.GridLinePitch);
        Assert.True(copy.Settings.WordCompatibility.AdjustLineHeightInTable);
    }

    /// <summary>
    /// The right edge of the first line's last visible glyph and of the decoration bars drawn under or through it, from the
    /// page Egap draws: the line's glyphs from its layout, the bars from the page's PDF.
    /// </summary>
    private static (double Text, double Bar) DecorationEnd(Document document)
    {
        DocumentLayout layout = document.Layout(Isolated);
        LineBox line = layout.Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First();
        double text = double.MinValue;
        foreach (LayoutRun run in line.Line.Runs)
        {
            if (run.Glyphs is not { } glyphs)
            {
                continue;
            }

            for (int g = 0; g < glyphs.Count; g++)
            {
                int c = glyphs.Clusters[g] - line.Line.Start;
                if (c >= 0 && c < line.Text.Length && !char.IsWhiteSpace(line.Text[c]))
                {
                    text = Math.Max(text, line.Bounds.X + (g + 1 < glyphs.Count ? glyphs.Positions[g + 1].X : run.X + run.Advance));
                }
            }
        }

        using PdfDocument pdf = layout.ToPdf();
        Bars bars = new();
        bars.Walk(pdf.Pages[0]);
        return (text, bars.Right);
    }

    private sealed class Bars : PdfContentWalker
    {
        public double Right { get; private set; } = double.MinValue;

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint)
        {
            if (paint != PdfPathPaint.None && path.GetBounds(State.Matrix) is { Height: < 2.5, Width: > 2 } bounds)
            {
                Right = Math.Max(Right, bounds.Right);
            }
        }
    }

    private static Document GridDocument(DocumentGridType? type, double pitch, double size = 11)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.DocumentGrid = type;
        section.PageSetup.GridLinePitch = pitch;
        for (int i = 0; i < 4; i++)
        {
            Paragraph line = section.Body.AddParagraph();
            line.AddRun("Line " + i, new RunFormat { Size = size });
            line.Format.LineSpacing = 1;
            line.Format.SpaceAfter = 0;
            line.Format.SpaceBefore = 0;
        }

        return document;
    }

    private static double[] Baselines(Document document)
    {
        DocumentLayout layout = document.Layout(Isolated);
        return [.. document.Descendants<Paragraph>().SelectMany(p => layout.FindBoxes(p)).Select(b => b.Box).OfType<LineBox>().Select(l => l.Baseline)];
    }

    private static double[] Gaps(Document document)
    {
        double[] baselines = Baselines(document);
        return [.. baselines.Zip(baselines.Skip(1), (a, b) => b - a)];
    }

    private static XElement Part(byte[] docx, string name)
    {
        using ZipArchive zip = new(new MemoryStream(docx));
        using Stream part = zip.GetEntry(name)!.Open();
        return XElement.Load(part);
    }
}
