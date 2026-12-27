using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Reading a PDF page's text and tags: writing direction, word breaks, marked content in forms, notes and tables.</summary>
public sealed class PdfReadingFidelityTests
{
    [Fact]
    public void VerticalTextMakesOneLineAColumn()
    {
        using PdfDocument pdf = Vertical("BT /V 20 Tf 300 700 Td <00410042004300440045> Tj ET");

        PageContent content = PageReader.Read(pdf, 0);

        PageLine line = Assert.Single(content.Lines);
        Assert.Equal("ABCDE", line.Text);
        Assert.True(line.Direction.Dy > 0.99);
        Assert.InRange(line.Box.Height, 99, 101);
        Assert.InRange(line.Box.Width, 9, 11);
    }

    [Fact]
    public void VerticalColumnsReadFromTheRight()
    {
        using PdfDocument pdf = Vertical("BT /V 20 Tf 300 700 Td <00410042004300440045> Tj -40 0 Td <0046004700480049004A> Tj ET");

        string text = string.Join(" ", PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0].Blocks.Select(b => b.Text));

        Assert.True(text.IndexOf("ABCDE", StringComparison.Ordinal) < text.IndexOf("FGHIJ", StringComparison.Ordinal), text);
    }

    [Fact]
    public void RightToLeftWordsWithoutSpaceGlyphsAreSeparated()
    {
        // Visual order: two words of four letters, set apart by moving the text position.
        using PdfDocument pdf = Unicode("BT /U 12 Tf 100 700 Td <05DD05DC05D505E2> Tj 30 0 Td <05DD05D505DC05E9> Tj ET");

        PageLine line = Assert.Single(PageReader.Read(pdf, 0).Lines);

        Assert.Equal("\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD", line.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarkedContentInAFormIsNotThePagesOwn(bool formHasItsOwnElement)
    {
        TaggedRawPdf tagged = new("BT /F1 18 Tf 72 700 Td /H1 <</MCID 0>> BDC (Title) Tj EMC ET /P <</MCID 1>> BDC /Fm0 Do EMC");
        PdfReference form = tagged.Form("Fm0", "BT /F1 11 Tf 72 600 Td /P <</MCID 0>> BDC (Body) Tj EMC ET");
        PdfReference heading = tagged.Element("H1", 0);
        PdfReference around = tagged.Element("P", 1);
        using PdfDocument pdf = formHasItsOwnElement
            ? tagged.Tree(heading, tagged.Element("P", tagged.InForm(form, 0)))
            : tagged.Tree(heading, around);

        IReadOnlyList<LayoutBlock> blocks = [.. PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0].Blocks];

        Assert.Equal(["Title", "Body"], blocks.Select(b => b.Text));
        Assert.Equal([LayoutRole.Heading, LayoutRole.Text], blocks.Select(b => b.Role));
    }

    [Fact]
    public void TwoNotesWithOneMarkerAreBothKept()
    {
        using PdfDocument pdf = RawPdf.Page(
            "BT /F1 12 Tf 72 700 Td (A claim made in the body of the page) Tj /F1 8 Tf 5 Ts (1) Tj 0 Ts /F1 12 Tf ( and carried on.) Tj 0 -16 Td (The body goes on for some lines, so that it is the usual size of the page,) Tj 0 -16 Td (and the two small blocks at the foot are smaller print than the text above.) Tj ET "
            + "BT /F1 8 Tf 72 90 Td (1 The first note at the foot.) Tj 250 0 Td (1 A second line of small print.) Tj ET");

        Document document = PdfToDocument.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        string text = document.GetText() + string.Concat(document.Descendants<Footnote>().Select(n => n.GetText()));
        Assert.Contains("first note", text, StringComparison.Ordinal);
        Assert.Contains("second line of small print", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Table")]
    [InlineData("TR")]
    public void CellsOutsideTheUsualRowsKeepTheirText(string shape)
    {
        TaggedRawPdf tagged = new("BT /F1 12 Tf 72 700 Td /TD <</MCID 0>> BDC (First) Tj EMC 100 0 Td /TD <</MCID 1>> BDC (Second) Tj EMC ET");
        PdfReference first = tagged.Element("TD", 0), second = tagged.Element("TD", 1);
        PdfReference table = shape == "Table"
            ? tagged.Element("Table", first, second)
            : tagged.Element("Table", tagged.Element("TR", tagged.Element("Div", first, second)));
        using PdfDocument pdf = tagged.Tree(table);

        PdfPageLayout page = PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0];

        string text = string.Join(' ', page.Blocks.Select(b => b.Text).Concat(page.Tables.SelectMany(t => t.Cells.Select(c => c.Text))));
        Assert.Contains("First", text, StringComparison.Ordinal);
        Assert.Contains("Second", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ALayoutTableThatHoldsOnlyTablesKeepsThemBesideAnEmptyGrid()
    {
        TaggedRawPdf tagged = new("BT /F1 12 Tf 80 700 Td /TD <</MCID 0>> BDC (Alpha) Tj EMC 0 -40 Td /TD <</MCID 1>> BDC (Beta) Tj EMC /P <</MCID 2>> BDC ( ) Tj EMC /P <</MCID 3>> BDC ( ) Tj EMC ET "
            + "0.5 w 300 400 200 40 re 300 360 200 40 re S");
        PdfReference Inner(int mcid) => tagged.Element("Table", tagged.Element("TR", tagged.Element("TD", mcid)));
        PdfReference Row(int table, int space) => tagged.Element("TR", tagged.Element("TD", Inner(table), tagged.Element("P", space)));
        using PdfDocument pdf = tagged.Tree(tagged.Element("Table", Row(0, 2), Row(1, 3)));

        PdfPageLayout page = PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0];

        Assert.Equal(["Alpha", "Beta"], page.Tables.SelectMany(t => t.Cells).SelectMany(c => c.Tables).SelectMany(t => t.Cells).Select(c => c.Text));
    }

    [Fact]
    public void AnotherPageOfALongTableDoesNotWalkAllOfIt()
    {
        TaggedRawPdf tagged = new("BT /F1 12 Tf 72 700 Td /TD <</MCID 0>> BDC (Cell) Tj EMC ET");
        PdfReference Row(params object[] kids) => tagged.Element("TR", tagged.Element("TD", kids));
        using PdfDocument pdf = tagged.Tree(tagged.Element("Table", [Row(0), .. Enumerable.Range(0, 20_000).Select(_ => (object)Row())]));
        TagIndex index = TagIndex.Read(pdf)!;
        PageContent content = PageReader.Read(pdf, 0);
        TagReader.Read(index, pdf.Pages[0], content);

        long before = GC.GetAllocatedBytesForCurrentThread();
        TagResult result = TagReader.Read(index, pdf.Pages[0], content);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("Cell", Assert.Single(Assert.Single(result.Draft!.Tables).Cells).Text);
        Assert.InRange(allocated, 0, 200_000);
    }

    [Fact]
    public void BarsFilledInOnePathRuleATable()
    {
        using PdfDocument pdf = RawPdf.Page(
            "72 720 400 0.5 re 72 700 400 0.5 re 72 680 400 0.5 re 72 680 0.5 40.5 re 272 680 0.5 40.5 re 471.5 680 0.5 40.5 re f "
            + "BT /F1 11 Tf 80 706 Td (Item) Tj 200 0 Td (Price) Tj -200 -20 Td (Paper) Tj 200 0 Td (12) Tj ET");

        LayoutTable table = Assert.Single(PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0].Tables);

        Assert.True(table.IsRuled);
        Assert.Equal((2, 2), (table.RowCount, table.ColumnCount));
    }

    [Theory]
    [InlineData("Table 2: Sales", false)]
    [InlineData("Table 1 (continued)", true)]
    [InlineData("Table 1: Costs, the rest", true)]
    [InlineData("Table 2: Control group", false)]
    [InlineData("Table 2: Contract terms", false)]
    [InlineData("Table 2 (cont'd)", true)]
    public void ACaptionNamingAnotherTableKeepsItApart(string caption, bool continues)
    {
        const string Grid = "0.5 w 72 {0} 200 20 re 72 {1} 200 20 re S 172 {1} m 172 {2} l S BT /F1 11 Tf 80 {3} Td (Item) Tj 100 0 Td (Price) Tj -100 -20 Td (Paper) Tj 100 0 Td (12) Tj ET ";
        static string Table(double bottom) => string.Format(System.Globalization.CultureInfo.InvariantCulture, Grid, bottom + 20, bottom, bottom + 40, bottom + 26);
        using PdfDocument pdf = RawPdf.Page("BT /F1 11 Tf 72 130 Td (Table 1: Costs) Tj ET " + Table(60));
        PdfPage second = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
        second.Resources = pdf.Pages[0].Resources!.Clone();
        second.SetContent(PdfContent.Parse(System.Text.Encoding.Latin1.GetBytes($"BT /F1 11 Tf 72 750 Td ({caption.Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)}) Tj ET " + Table(690))));

        IReadOnlyList<PdfPageLayout> pages = PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(pages[0].Tables);
        Assert.Equal(continues, Assert.Single(pages[1].Tables).ContinuesPrevious);
    }

    [Fact]
    public void ExactModeKeepsVerticalWritingUpright()
    {
        using PdfDocument pdf = Vertical("BT /V 20 Tf 100 700 Td <004100420043> Tj ET");

        Document document = PdfToDocument.Convert(pdf, new PdfToDocumentOptions { Mode = PdfToDocumentMode.Exact }, TestContext.Current.CancellationToken);

        Shape[] frames = [.. document.Descendants().OfType<Shape>()];
        Assert.Equal(3, frames.Length);
        Assert.All(frames, f => Assert.Equal(0, f.Rotation));
        Assert.Equal(["A", "B", "C"], frames.Select(f => f.TextBox!.Descendants<Run>().First().Text));
    }

    [Theory]
    [InlineData("100 100 m 300 100 l 300 300 l h", true)]
    [InlineData("100 100 m 300 100 l 300 300 l", true)]
    [InlineData("100 100 m 300 100 l 300 300 l 100 300 l h", false)]
    [InlineData("100 100 200 200 re", false)]
    public void ATriangleIsNoRectangleClip(string outline, bool changed)
    {
        using PdfDocument pdf = RawPdf.Page($"q {outline} W n 200 0 0 200 100 100 cm /Im0 Do Q");
        PdfStream image = new();
        image.SetDecodedBytes([10, 120, 200], compress: false);
        image.Dictionary["Type"] = PdfName.Get("XObject");
        image.Dictionary["Subtype"] = PdfName.Get("Image");
        image.Dictionary["Width"] = new PdfInteger(1);
        image.Dictionary["Height"] = new PdfInteger(1);
        image.Dictionary["ColorSpace"] = PdfName.Get("DeviceRGB");
        image.Dictionary["BitsPerComponent"] = new PdfInteger(8);
        pdf.Pages[0].Resources!["XObject"] = new PdfDictionary { ["Im0"] = pdf.Objects.Add(image) };

        Assert.Equal(changed, Assert.Single(PageReader.Read(pdf, 0).Images).Changed);
    }

    /// <summary>A page with a two-byte vertical font as <c>/V</c>.</summary>
    private static PdfDocument Vertical(string content)
    {
        return Composite(content, "V", "Identity-V");
    }

    /// <summary>A page with a two-byte horizontal font as <c>/U</c> whose codes are Unicode.</summary>
    private static PdfDocument Unicode(string content)
    {
        return Composite(content, "U", "Identity-H");
    }

    private static PdfDocument Composite(string content, string name, string encoding)
    {
        PdfDocument pdf = RawPdf.Page(content);
        PdfStream map = new();
        map.SetEncodedBytes(System.Text.Encoding.Latin1.GetBytes(
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange "
            + "2 beginbfrange <0041> <005A> <0041> <05D0> <05EA> <05D0> endbfrange endcmap end end"));
        PdfDictionary descendant = new()
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("CIDFontType2"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["DW"] = new PdfInteger(500),
            ["DW2"] = new PdfArray([new PdfInteger(880), new PdfInteger(-1000)]),
        };
        PdfDictionary font = new()
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type0"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["Encoding"] = PdfName.Get(encoding),
            ["DescendantFonts"] = new PdfArray([pdf.Objects.Add(descendant)]),
            ["ToUnicode"] = pdf.Objects.Add(map),
        };
        pdf.Pages[0].Resources!.Get<PdfDictionary>("Font")![name] = pdf.Objects.Add(font);
        return pdf;
    }
}
